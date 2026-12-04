using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace EAgentX.Core
{
	/// <summary>
	/// 从模型回复里提取要执行的命令。
	/// 规则：
	///   1. 每条回复最多一个可执行块；发现多个就拒绝整轮，不猜执行顺序；
	///   2. tf_write 必须有明确绝对路径和显式 mode=overwrite/append；
	///   3. [TASK_DONE]/[NEED_INPUT] 只在代码块外独立成行时生效；
	///   4. 命令会剥掉 "$ "、"PS> " 之类的提示符前缀。
	/// </summary>
	public static class CommandParser
	{
		// info = 语言行整串（例如 "tf_write path=D:\a.txt mode=append"），
		// 语言名是它的第一个 token，其余 key=value 供 tf_write 使用。
		private static readonly Regex Fence = new Regex("```[ \\t]*(?<info>[^\\r\\n]*)\\r?\\n(?<code>[\\s\\S]*?)```", RegexOptions.Compiled);

		private static readonly HashSet<string> ShellLangs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			"powershell", "powershell_tool", "ps1", "pwsh", "ps", "cmd", "bat", "batch", "shell", "sh", "bash",
			"console"
		};

		/// <summary>代码块围栏是不是没闭合（长回复被截断的典型特征）。</summary>
		public static bool HasUnclosedFence(string reply)
		{
			if (string.IsNullOrEmpty(reply))
			{
				return false;
			}
			int fenceCount = 0;
			int index = 0;
			while (true)
			{
				int found = reply.IndexOf("```", index, StringComparison.Ordinal);
				if (found < 0)
				{
					break;
				}
				fenceCount++;
				index = found + 3;
			}
			return fenceCount % 2 != 0;
		}

		/// <summary>移除代码围栏内的内容，避免代码注释中的完成标记触发任务结束。</summary>
		private static string OutsideCodeBlocks(string text)
		{
			if (string.IsNullOrEmpty(text)) return "";
			StringBuilder sb = new StringBuilder();
			bool inside = false;
			int position = 0;
			while (position < text.Length)
			{
				int next = text.IndexOf("```", position, StringComparison.Ordinal);
				if (next < 0)
				{
					if (!inside) sb.Append(text.Substring(position));
					break;
				}
				if (!inside) sb.Append(text.Substring(position, next - position));
				inside = !inside;
				position = next + 3;
			}
			return sb.ToString();
		}

		/// <summary>测试版：截图 / 上传 / 鼠标 / 键盘的工具代码块语言。</summary>
		private static ToolKind ToolFromLang(string lang)
		{
			switch (lang)
			{
			case "screenshot":
			case "shot":
			case "screen":
			case "capture":
			case "agent_getjpg":
				return ToolKind.Screenshot;
			case "upload":
			case "file":
			case "attach":
			case "agent_getfile":
				return ToolKind.Upload;
			case "mouse":
			case "click":
			case "agent_mouse_simulate":
				return ToolKind.Mouse;
			case "keyboard":
			case "key":
			case "keys":
			case "agent_keyboard_simulate":
				return ToolKind.Keyboard;
			case "tf_write":
			case "tfwrite":
				// 代码块原文就是文件内容：不做 here-string、不做转义、不占 4000 字符配额
				return ToolKind.FileWrite;
			default:
				return ToolKind.None;
			}
		}

		private const string FileWriteHeadMarker = "tf_write_调用工具_识别头_本行注释一定要完全保留";
		private const string FileWriteTailMarker = "tf_write_调用工具_识别尾_本行注释一定要完全保留";
		private const string PowerShellHeadMarker = "powershell_tool_调用工具_识别头_本行注释一定要完全保留";
		private const string PowerShellTailMarker = "powershell_tool_调用工具_识别尾_本行注释一定要完全保留";

		/// <summary>
		/// ChatGPT 新版代码块 DOM 有时会丢失 Markdown 围栏，只保留语言标签和正文。
		/// 只有头尾标记同时存在时才重建围栏；没有可靠结束边界的文件内容绝不猜测执行。
		/// </summary>
		private static string RehydrateMarkedToolBlocks(string text)
		{
			string value = text ?? "";
			value = RehydrateOneMarkedTool(value, "tf_write", FileWriteHeadMarker, FileWriteTailMarker);
			value = RehydrateOneMarkedTool(value, "powershell_tool", PowerShellHeadMarker, PowerShellTailMarker);
			return value;
		}

		private static string RehydrateOneMarkedTool(string text, string language, string headMarker, string tailMarker)
		{
			if (string.IsNullOrEmpty(text)) return text;
			StringBuilder output = new StringBuilder();
			int cursor = 0;
			while (cursor < text.Length)
			{
				int head = text.IndexOf(headMarker, cursor, StringComparison.Ordinal);
				if (head < 0) { output.Append(text.Substring(cursor)); break; }
				int tail = text.IndexOf(tailMarker, head + headMarker.Length, StringComparison.Ordinal);
				int nestedHead = text.IndexOf(headMarker, head + headMarker.Length, StringComparison.Ordinal);
				// 第二个头标记先于尾标记：不能把两个工具块拼成一个大块，交给下方拒绝逻辑报告。
				if (tail < 0 || (nestedHead >= 0 && nestedHead < tail))
				{
					output.Append(text.Substring(cursor));
					return output.ToString();
				}

				int headLineStart = text.LastIndexOf('\n', Math.Max(0, head - 1));
				headLineStart = headLineStart < 0 ? 0 : headLineStart + 1;
				int headCommentStart = head;
				while (headCommentStart > headLineStart && (text[headCommentStart - 1] == ' ' || text[headCommentStart - 1] == '\t')) headCommentStart--;
				if (headCommentStart > headLineStart && text[headCommentStart - 1] == '#')
				{
					headCommentStart--;
					if (headCommentStart > headLineStart && text[headCommentStart - 1] == ' ') headCommentStart--;
				}
				int headLineEnd = text.IndexOf('\n', head);
				if (headLineEnd < 0) headLineEnd = text.Length;

				int tailLineStart = text.LastIndexOf('\n', Math.Max(0, tail - 1));
				tailLineStart = tailLineStart < 0 ? 0 : tailLineStart + 1;
				int tailCommentStart = tail;
				while (tailCommentStart > tailLineStart && (text[tailCommentStart - 1] == ' ' || text[tailCommentStart - 1] == '\t')) tailCommentStart--;
				if (tailCommentStart > tailLineStart && text[tailCommentStart - 1] == '#')
				{
					tailCommentStart--;
					if (tailCommentStart > tailLineStart && text[tailCommentStart - 1] == ' ') tailCommentStart--;
				}
				int tailLineEnd = text.IndexOf('\n', tail);
				if (tailLineEnd < 0) tailLineEnd = text.Length;

				int fenceCount = 0;
				int fencePos = 0;
				while (true)
				{
					int fenceAt = text.IndexOf("```", fencePos, StringComparison.Ordinal);
					if (fenceAt < 0 || fenceAt >= head) break;
					fenceCount++;
					fencePos = fenceAt + 3;
				}
				if ((fenceCount & 1) != 0)
				{
					int copyEnd = tailLineEnd < text.Length ? tailLineEnd + 1 : tailLineEnd;
					output.Append(text.Substring(cursor, copyEnd - cursor));
					cursor = copyEnd;
					continue;
				}

				string prefix = text.Substring(cursor, headCommentStart - cursor);
				if (prefix.EndsWith(language, StringComparison.OrdinalIgnoreCase))
					prefix = prefix.Substring(0, prefix.Length - language.Length);
				output.Append(prefix);
				if (output.Length > 0 && output[output.Length - 1] != '\n') output.AppendLine();
				output.Append("```").Append(language).AppendLine();
				string headLine = text.Substring(headCommentStart, headLineEnd - headCommentStart).TrimEnd('\r');
				output.Append(headLine).AppendLine();
				int bodyStart = headLineEnd < text.Length ? headLineEnd + 1 : headLineEnd;
				output.Append(text.Substring(bodyStart, tailCommentStart - bodyStart));
				if (output.Length > 0 && output[output.Length - 1] != '\n') output.AppendLine();
				string tailLine = text.Substring(tailCommentStart, tailLineEnd - tailCommentStart).TrimEnd('\r');
				output.Append(tailLine).AppendLine();
				output.AppendLine("```");
				cursor = tailLineEnd < text.Length ? tailLineEnd + 1 : tailLineEnd;
			}
			return output.ToString();
		}

		private static string DetectFlattenedToolOutput(string text)
		{
			if (string.IsNullOrEmpty(text)) return null;
			if (Regex.IsMatch(text, "(?i)tf_writepath\\s*=") ||
				Regex.IsMatch(text, "(?im)^\\s*tf_write\\s*\\r?\\n\\s*path\\s*=") ||
				Regex.IsMatch(text, "(?i)tf_write\\s+path\\s*=") ||
				Regex.IsMatch(text, "(?i)tf_write\\s*#\\s*tf_write_调用工具_识别头"))
				return "检测到 tf_write 工具标签与 path 参数被网页提取器扁平化，但没有可恢复的完整工具边界。本轮未执行，防止把说明或残缺内容写入文件。请完整重发带头尾识别标记的 ```tf_write 块。";
			bool hasAnyMarker = text.IndexOf(PowerShellHeadMarker, StringComparison.Ordinal) >= 0 ||
				text.IndexOf(PowerShellTailMarker, StringComparison.Ordinal) >= 0 ||
				text.IndexOf(FileWriteHeadMarker, StringComparison.Ordinal) >= 0 ||
				text.IndexOf(FileWriteTailMarker, StringComparison.Ordinal) >= 0;
			if (hasAnyMarker)
				return "检测到 SAgentTF 工具识别标记不完整或顺序错误。本轮未执行，请重发头尾标记成对、边界完整的工具块。";
			if (Regex.IsMatch(text, "(?i)powershell_tool\\s*#\\s*powershell_tool_调用工具_识别头"))
				return "检测到 powershell_tool 与识别头注释粘连，工具围栏未完整保留。本轮未执行，请按标准 ```powershell_tool 块重新输出。";
			return null;
		}

		public static ParsedCommand Parse(string reply)
		{
			ParsedCommand parsed = new ParsedCommand();
			parsed.Reply = RehydrateMarkedToolBlocks((reply == null) ? "" : reply.Trim());
			string outsideCode = OutsideCodeBlocks(parsed.Reply);
			string flattenedToolError = DetectFlattenedToolOutput(outsideCode);
			if (!string.IsNullOrEmpty(flattenedToolError))
			{
				parsed.ParseError = flattenedToolError;
				return parsed;
			}
			parsed.Done = Regex.IsMatch(outsideCode, "(?im)^\\s*\\[TASK_DONE\\]\\s*$");
			parsed.NeedInput = Regex.IsMatch(outsideCode, "(?im)^\\s*\\[NEED_INPUT\\]\\s*$");
			if (string.IsNullOrEmpty(parsed.Reply))
			{
				return parsed;
			}
			string shellCode = null;
			string untaggedCode = null;
			string toolPayload = null;
			ToolKind tool = ToolKind.None;
			int blockCount = 0;
			int actionableBlocks = 0;
			string fileWritePath = null;
			string fileWriteMode = null;
			foreach (Match block in Fence.Matches(parsed.Reply))
			{
				string info = (block.Groups["info"].Value ?? "").Trim();
				string lang = NormalizeLang(info);
				string code = Clean(block.Groups["code"].Value);
				if (string.Equals(lang, "powershell_tool", StringComparison.OrdinalIgnoreCase))
				{
					if (HasMalformedToolMarkers(block.Groups["code"].Value, PowerShellHeadMarker, PowerShellTailMarker))
					{
						parsed.ParseError = "powershell_tool 识别头尾标记不成对或顺序错误，本轮未执行。请完整重发工具块。";
						return parsed;
					}
					code = StripPowerShellToolMarkers(code);
				}
				bool isFileWrite = string.Equals(lang, "tf_write", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(lang, "tfwrite", StringComparison.OrdinalIgnoreCase);
				if (isFileWrite)
				{
					if (HasMalformedToolMarkers(block.Groups["code"].Value, FileWriteHeadMarker, FileWriteTailMarker))
					{
						parsed.ParseError = "tf_write 识别头尾标记不成对或顺序错误，本轮未执行写入。请完整重发文件块。";
						return parsed;
					}
					code = StripFileWriteMarkers(block.Groups["code"].Value ?? "");
					ParseFileWriteInfo(info, out fileWritePath, out fileWriteMode);
					if (string.IsNullOrEmpty(fileWritePath))
					{
						string fallback = ExtractLeadingPath(ref code, ref fileWriteMode);
						if (!string.IsNullOrEmpty(fallback)) fileWritePath = fallback;
					}
				}
				// tf_write 支持创建真正的空文件；即使 path 位于语言行、块体为空，也不能丢掉这个动作。
				if (string.IsNullOrEmpty(code) && !isFileWrite) continue;
				blockCount++;
				ToolKind candidate = ToolFromLang(lang);
				if (candidate != ToolKind.None)
				{
					actionableBlocks++;
					if (tool == ToolKind.None) { tool = candidate; toolPayload = code; }
				}
				else if (ShellLangs.Contains(lang))
				{
					actionableBlocks++;
					if (shellCode == null) shellCode = code;
				}
				else if (lang.Length == 0 && untaggedCode == null)
				{
					untaggedCode = code;
				}
			}
			if (actionableBlocks > 1)
			{
				parsed.ParseError = "【工具调用歧义】检测到 " + actionableBlocks + " 个可执行代码块。每轮只允许一个工具调用，客户端没有执行其中任何一个。";
				return parsed;
			}
			if (tool == ToolKind.FileWrite)
			{
				if (string.IsNullOrWhiteSpace(fileWritePath))
				{
					parsed.ParseError = "tf_write 缺少明确路径。请在代码块正文第一行写 path=\"绝对路径\" mode=overwrite 或 mode=append；本轮未执行写入。";
					return parsed;
				}
				if (!IsAbsoluteFilePath(fileWritePath))
				{
					parsed.ParseError = "tf_write path 必须是盘符绝对路径（如 C:\\project\\file.cs）或 UNC 绝对路径；不接受相对路径，本轮未执行写入。";
					return parsed;
				}
				if (!string.Equals(fileWriteMode, "overwrite", StringComparison.OrdinalIgnoreCase) &&
					!string.Equals(fileWriteMode, "append", StringComparison.OrdinalIgnoreCase))
				{
					parsed.ParseError = "tf_write 必须显式指定 mode=overwrite 或 mode=append；未指定/不支持的 mode 不会按默认追加执行。";
					return parsed;
				}
			}
			if (shellCode != null)
			{
				parsed.Command = shellCode;
				parsed.Tool = ToolKind.Command;
			}
			else if (tool == ToolKind.FileWrite)
			{
				parsed.Tool = ToolKind.FileWrite;
				parsed.ToolPayload = toolPayload;
				parsed.FileWritePath = fileWritePath;
				parsed.FileWriteMode = fileWriteMode;
			}
			else if (tool != ToolKind.None)
			{
				parsed.Tool = tool;
				parsed.ToolPayload = toolPayload;
			}
			else if (blockCount == 1 && untaggedCode != null)
			{
				// 只有一个没有语言标记的代码块：当命令用
				parsed.Command = untaggedCode;
				parsed.Tool = ToolKind.Command;
			}
			return parsed;
		}

		private static int CountOccurrences(string text, string value)
		{
			if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(value)) return 0;
			int count = 0;
			int index = 0;
			while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
			{
				count++;
				index += value.Length;
			}
			return count;
		}

		/// <summary>旧版 fenced block 可不带标记；一旦出现任一标记，就必须恰好一对且顺序正确。</summary>
		private static bool HasMalformedToolMarkers(string code, string headMarker, string tailMarker)
		{
			int heads = CountOccurrences(code, headMarker);
			int tails = CountOccurrences(code, tailMarker);
			if (heads == 0 && tails == 0) return false;
			if (heads != 1 || tails != 1) return true;
			return code.IndexOf(headMarker, StringComparison.Ordinal) > code.IndexOf(tailMarker, StringComparison.Ordinal);
		}

		/// <summary>
		/// EAgent 的 powershell_tool 代码块头尾各有一行识别注释，网页版还可能把
		/// “powershell_tool复制下载” 工具栏文字一起抓进来。执行前只去掉这些标记，
		/// 用户自己的注释和代码原样保留。
		/// </summary>
		private static string StripPowerShellToolMarkers(string code)
		{
			if (string.IsNullOrEmpty(code))
			{
				return null;
			}
			string[] lines = code.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
			StringBuilder sb = new StringBuilder();
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i];
				string trimmed = line.Trim();
				if (trimmed.IndexOf("powershell_tool_调用工具_识别", StringComparison.Ordinal) >= 0)
				{
					continue;
				}
				if (trimmed.Equals("powershell_tool复制下载", StringComparison.OrdinalIgnoreCase) ||
					trimmed.Equals("powershell_tool复制", StringComparison.OrdinalIgnoreCase) ||
					trimmed.Equals("复制下载", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				sb.AppendLine(line);
			}
			string result = sb.ToString().Trim();
			return (result.Length == 0) ? null : result;
		}

		/// <summary>
		/// 解析 tf_write 语言行里的 key=value。path 和 mode 均为必填；不再推断默认追加行为。
		/// 示例：tf_write path="D:\a.txt" mode=overwrite
		/// </summary>
		private static bool IsAbsoluteFilePath(string path)
		{
			if (string.IsNullOrWhiteSpace(path)) return false;
			string value = path.Trim();
			bool drivePath = value.Length >= 3 &&
				((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z')) &&
				value[1] == ':' && (value[2] == '\\' || value[2] == '/');
			return drivePath || value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal);
		}

		private static string StripFileWriteMarkers(string code)
		{
			if (string.IsNullOrEmpty(code)) return code;
			// 不能用 Split + AppendLine 重建正文：当原始内容以 CRLF/LF 结尾时，
			// Split 会产生末尾空元素，AppendLine 会把它变成额外空行（典型表现为 400 行变 401 行）。
			// 这里按原始字符区间复制，仅删除标记所在整行及其行结束符，正文的其他字符和换行完全保留。
			StringBuilder sb = new StringBuilder(code.Length);
			int position = 0;
			while (position < code.Length)
			{
				int lineEnd = position;
				while (lineEnd < code.Length && code[lineEnd] != '\r' && code[lineEnd] != '\n') lineEnd++;
				string line = code.Substring(position, lineEnd - position).Trim();
				bool marker = line.IndexOf(FileWriteHeadMarker, StringComparison.Ordinal) >= 0 ||
					line.IndexOf(FileWriteTailMarker, StringComparison.Ordinal) >= 0;
				int next = lineEnd;
				if (next < code.Length)
				{
					if (code[next] == '\r' && next + 1 < code.Length && code[next + 1] == '\n') next += 2;
					else next++;
				}
				if (!marker) sb.Append(code, position, next - position);
				position = next;
			}
			return sb.ToString();
		}

		private static void ParseFileWriteInfo(string info, out string path, out string mode)
		{
			path = null;
			mode = null;
			if (string.IsNullOrEmpty(info))
			{
				return;
			}
			// 网页工具栏会把「复制下载」拼进语言行（tf_write复制下载），
			// 所以不能只按空格切。直接在整串里搜 path=/mode=。
			Match quoted = Regex.Match(info, "path\\s*=\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
			if (!quoted.Success)
			{
				quoted = Regex.Match(info, "path\\s*=\\s*'([^']+)'", RegexOptions.IgnoreCase);
			}
			if (!quoted.Success)
			{
				quoted = Regex.Match(info, "path\\s*=\\s*([^\\s\u3002\uff0c\uff1b]+)", RegexOptions.IgnoreCase);
			}
			if (quoted.Success)
			{
				path = quoted.Groups[1].Value.Trim();
			}
			Match m = Regex.Match(info, "mode\\s*=\\s*([A-Za-z]+)", RegexOptions.IgnoreCase);
			if (m.Success)
			{
				mode = m.Groups[1].Value.ToLowerInvariant();
			}
		}

		/// <summary>
		/// 从 tf_write 块体内部再挡一层：模型常把目标路径写在正文第一行。
		/// 支持两种写法：
		///   path=D:\a.txt        { "path": "D:\\a.txt" }
		/// 匹配成功时从正文里剔除该行，避免它被写进文件。
		/// </summary>
		internal static string ExtractLeadingPath(ref string body, ref string mode)
		{
			if (string.IsNullOrEmpty(body)) return null;
			int lineStart = 0;
			int lineEnd = 0;
			int nextLine = 0;
			string head = null;
			while (lineStart <= body.Length)
			{
				lineEnd = lineStart;
				while (lineEnd < body.Length && body[lineEnd] != '\r' && body[lineEnd] != '\n') lineEnd++;
				head = body.Substring(lineStart, lineEnd - lineStart).Trim();
				int breakLength = 0;
				if (lineEnd < body.Length)
				{
					breakLength = (body[lineEnd] == '\r' && lineEnd + 1 < body.Length && body[lineEnd + 1] == '\n') ? 2 : 1;
				}
				nextLine = lineEnd + breakLength;
				if (head.Length > 0) break;
				if (breakLength == 0) return null;
				lineStart = nextLine;
			}
			if (head == null || head.Length == 0) return null;
			Match pm = Regex.Match(head, "^path\\s*=\\s*(.+)$", RegexOptions.IgnoreCase);
			if (!pm.Success)
			{
				// 注释式：# path: D:\a.txt   // path: D:\a.txt
				pm = Regex.Match(head, "^[#/]+\\s*path\\s*[:=]\\s*(.+)$", RegexOptions.IgnoreCase);
			}
			if (!pm.Success)
			{
				pm = Regex.Match(head, "^\"path\"\\s*:\\s*\"(.+?)\"", RegexOptions.IgnoreCase);
			}
			if (!pm.Success) return null;
			string value = pm.Groups[1].Value.Trim();
			if (value.Length == 0) return null;
			Match mm = Regex.Match(head, "mode\\s*=\\s*([A-Za-z]+)", RegexOptions.IgnoreCase);
			if (mm.Success && string.IsNullOrEmpty(mode)) mode = mm.Groups[1].Value.ToLowerInvariant();
			value = Regex.Replace(value, "\\s*mode\\s*=\\s*[A-Za-z]+.*$", "", RegexOptions.IgnoreCase).Trim().Trim('\"', '\'');
			// 删除路径行及其之前的空白行，但原样保留后续正文和换行（包括末尾换行）。
			body = nextLine <= body.Length ? body.Substring(nextLine) : "";
			return value;
		}

		/// <summary>把 "PowerShell"、"PS1" 之类统一成小写语言名。</summary>
		private static string NormalizeLang(string raw)
		{
			if (string.IsNullOrEmpty(raw)) return "";
			string value = raw.Trim();
			// 容错处理：网页提取器可能把语言标签与参数/识别注释粘连。
			if (value.StartsWith("tf_writepath=", StringComparison.OrdinalIgnoreCase)) return "tf_write";
			if (value.StartsWith("tfwritepath=", StringComparison.OrdinalIgnoreCase)) return "tfwrite";
			if (value.StartsWith("powershell_tool#", StringComparison.OrdinalIgnoreCase)) return "powershell_tool";
			Match token = Regex.Match(value, "^[A-Za-z0-9_+#\\-]+");
			if (!token.Success) return "";
			string lang = token.Value.ToLowerInvariant();
			return lang == "powershell_tool#" ? "powershell_tool" : lang;
		}

		/// <summary>去掉首尾空白，并反复剥掉 "$ "、"PS> "、"PS C:\> " 之类提示符。</summary>
		private static string Clean(string code)
		{
			if (code == null)
			{
				return null;
			}
			string text = code.Trim();
			if (text.Length == 0)
			{
				return null;
			}
			string[] prompts = new string[4] { "$ ", "PS> ", "PS C:\\> ", "> " };
			string[] shells = new string[2] { "powershell ", "pwsh " };
			bool stripped = true;
			while (stripped && text.Length > 0)
			{
				stripped = false;
				foreach (string prompt in prompts)
				{
					if (text.StartsWith(prompt, StringComparison.OrdinalIgnoreCase))
					{
						text = text.Substring(prompt.Length).TrimStart();
						stripped = true;
					}
				}
				foreach (string shell in shells)
				{
					if (!text.StartsWith(shell, StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}
					string rest = text.Substring(shell.Length).TrimStart();
					// "powershell -Command ..." 是一条真实命令，不能当成提示符剥掉
					if (rest.StartsWith("-", StringComparison.Ordinal))
					{
						continue;
					}
					text = rest;
					stripped = true;
				}
			}
			if (text.Length == 0)
			{
				return null;
			}
			return text;
		}
	}
}
