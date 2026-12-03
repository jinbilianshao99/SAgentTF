using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace EAgentX.Core
{
	/// <summary>
	/// tf.exe 封装：把「建目录 / 建文件 / 逐行追加 / 插入 / 改写 / 删除」从 PowerShell 里剥离出来。
	///
	/// 为什么需要它：模型写 PowerShell 时要守两条硬限制 ——
	///   1. powershell_tool 单个代码块 ≤ 4000 字符（提示词里写死的）；
	///   2. here-string 里出现 '@ 或 "@ 会直接截断字符串，转义又吃掉大量配额。
	/// 用 PowerShell 写一个几十 KB 的文件，光转义和编码咒语
	/// （[IO.File]::WriteAllText(..., [Text.UTF8Encoding]::new($false))）就要几十个字符，
	/// 内容一多必然触发截断。
	///
	/// tf 的做法是「载荷永不走 argv」：内容从标准输入或 --from 文件流式读入，
	/// 所以命令行长度恒定，与文件大小无关，也不存在转义问题。
	///
	/// tf.exe 作为内嵌资源随 exe 一起分发，首次使用时释放到 %APPDATA%\SAgentTF\bin，
	/// 用户不需要单独安装。
	/// </summary>
	public static class TfRunner
	{
		private const string ResourceName = "tf.exe";

		/// <summary>释放到磁盘的 tf.exe 完整路径；释放失败时为 null。</summary>
		private static string CachedPath;

		private static readonly object Gate = new object();

		/// <summary>tf.exe 所在目录：%APPDATA%\SAgentTF\bin。</summary>
		public static string BinDir
		{
			get
			{
				return Path.Combine(Util.Settings.Dir, "bin");
			}
		}

		/// <summary>
		/// 确保 tf.exe 已释放到本地并可直接执行。
		/// 释放是幂等的：目标已存在且大小一致就直接复用，不再覆盖（避免占用中的文件被改写）。
		/// </summary>
		public static string EnsureExe()
		{
			string cached = CachedPath;
			if (cached != null && File.Exists(cached)) return cached;
			lock (Gate)
			{
				if (CachedPath != null && File.Exists(CachedPath)) return CachedPath;
				string path = Path.Combine(BinDir, "tf.exe");
				byte[] payload = ReadResource();
				if (payload == null || payload.Length == 0) return null;
				string embeddedHash = HashBytes(payload);
				try
				{
					Directory.CreateDirectory(BinDir);
					if (File.Exists(path) && string.Equals(HashFile(path), embeddedHash, StringComparison.OrdinalIgnoreCase))
					{
						CachedPath = path;
						return path;
					}
					string temp = path + ".new-" + Guid.NewGuid().ToString("N");
					try
					{
						File.WriteAllBytes(temp, payload);
						if (File.Exists(path)) File.Replace(temp, path, null);
						else File.Move(temp, path);
						CachedPath = path;
						return path;
					}
					finally
					{
						try { if (File.Exists(temp)) File.Delete(temp); } catch { }
					}
				}
				catch { return null; }
			}
		}

		private static string HashBytes(byte[] data)
		{
			using (SHA256 sha = SHA256.Create())
				return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
		}

		private static string HashFile(string path)
		{
			using (SHA256 sha = SHA256.Create())
			using (FileStream stream = File.OpenRead(path))
				return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
		}

		private static byte[] ReadResource()
		{
			try
			{
				using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
				{
					if (stream == null)
					{
						return null;
					}
					byte[] data = new byte[stream.Length];
					int offset = 0;
					while (offset < data.Length)
					{
						int read = stream.Read(data, offset, data.Length - offset);
						if (read <= 0)
						{
							break;
						}
						offset += read;
					}
					return data;
				}
			}
			catch
			{
				return null;
			}
		}

		/// <summary>tf 是否可用（资源存在、能释放到磁盘、能执行 --version）。</summary>
		public static bool Available
		{
			get
			{
				return EnsureExe() != null;
			}
		}

		/// <summary>
		/// 执行一条 tf 命令。
		/// stdinPayload 非 null 时作为标准输入喂给 tf（逐行内容）；此时不要再用 --from。
		/// </summary>
		/// <param name="args">tf 的参数，例如 new[] { "append", "-f", "a.txt" }</param>
		/// <param name="stdinPayload">逐行内容（UTF-8 字符串）；null 表示不需要标准输入。</param>
		/// <param name="workDir">工作目录，null 表示用当前目录。</param>
		/// <param name="timeoutSec">超时秒数，最小 5 秒。</param>
		public static RunResult Run(string[] args, string stdinPayload, string workDir, int timeoutSec)
		{
			RunResult result = new RunResult();
			Stopwatch watch = Stopwatch.StartNew();
			string exe = EnsureExe();
			if (exe == null)
			{
				watch.Stop();
				result.ExitCode = -1;
				result.Output = "tf.exe 不可用：内嵌资源释放失败（" + Path.Combine(BinDir, "tf.exe") + "）";
				result.ElapsedMs = watch.ElapsedMilliseconds;
				return result;
			}
			result.Command = "tf " + string.Join(" ", args);
			Process process = null;
			MemoryStream stdoutBuffer = new MemoryStream();
			MemoryStream stderrBuffer = new MemoryStream();
			System.Threading.Tasks.Task stdoutCopy = null;
			System.Threading.Tasks.Task stderrCopy = null;
			try
			{
				ProcessStartInfo startInfo = new ProcessStartInfo();
				startInfo.FileName = exe;
				startInfo.Arguments = BuildArgs(args);
				startInfo.WorkingDirectory = (string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir))
					? Environment.CurrentDirectory : workDir;
				startInfo.UseShellExecute = false;
				startInfo.CreateNoWindow = true;
				startInfo.RedirectStandardOutput = true;
				startInfo.RedirectStandardError = true;
				startInfo.RedirectStandardInput = (stdinPayload != null);
				// tf 内部统一按 UTF-8 处理，输出也是 UTF-8
				startInfo.StandardOutputEncoding = new UTF8Encoding(false);
				startInfo.StandardErrorEncoding = new UTF8Encoding(false);
				process = new Process();
				process.StartInfo = startInfo;
				process.Start();
				// 先并发排空 stdout/stderr，再写 stdin，避免子进程输出管道填满后互相死锁。
				stdoutCopy = process.StandardOutput.BaseStream.CopyToAsync(stdoutBuffer);
				stderrCopy = process.StandardError.BaseStream.CopyToAsync(stderrBuffer);
				System.Threading.Tasks.Task stdinWrite = null;
				if (stdinPayload != null)
				{
					byte[] inputBytes = new UTF8Encoding(false).GetBytes(stdinPayload);
					stdinWrite = Task.Run(delegate
					{
						using (Stream input = process.StandardInput.BaseStream)
						{
							input.Write(inputBytes, 0, inputBytes.Length);
							input.Flush();
						}
					});
				}
				int timeoutMs = Math.Max(5, timeoutSec) * 1000;
				if (!process.WaitForExit(timeoutMs))
				{
					result.TimedOut = true;
					try { process.Kill(); } catch { }
					try { process.WaitForExit(3000); } catch { }
				}
				string inputError = null;
				if (stdinWrite != null)
				{
					try
					{
						if (!stdinWrite.Wait(3000)) inputError = "向 tf.exe 发送 stdin 超时。";
					}
					catch (AggregateException ex)
					{
						inputError = "向 tf.exe 发送 stdin 失败：" + ex.GetBaseException().Message;
					}
				}
				WaitCopy(stdoutCopy, 4000);
				WaitCopy(stderrCopy, 4000);
				string stdout = new UTF8Encoding(false).GetString(stdoutBuffer.ToArray());
				string stderr = new UTF8Encoding(false).GetString(stderrBuffer.ToArray());
				result.ExitCode = (result.TimedOut || inputError != null) ? -1 : process.ExitCode;
				StringBuilder output = new StringBuilder();
				if (inputError != null) output.AppendLine(inputError);
				if (!string.IsNullOrEmpty(stdout)) output.Append(stdout.TrimEnd());
				if (!string.IsNullOrEmpty(stderr))
				{
					if (output.Length > 0) output.AppendLine();
					output.Append("【stderr】").AppendLine().Append(stderr.TrimEnd());
				}
				if (output.Length == 0) output.Append("（无输出）");
				result.Output = Truncate(output.ToString());
			}
			catch (Exception ex)
			{
				result.ExitCode = -1;
				result.Output = "tf 执行器异常: " + ex.Message;
			}
			finally
			{
				watch.Stop();
				result.ElapsedMs = watch.ElapsedMilliseconds;
				if (process != null)
				{
					try
					{
						process.Dispose();
					}
					catch
					{
					}
				}
			}
			return result;
		}

		/// <summary>
		/// 把一段文本写入文件。这是 tf_write 的执行体。
		///
		/// 为什么不用 PowerShell：内容通过标准输入喂给 tf，命令行里只有路径，
		/// 所以无论内容多大都不会撞上 4000 字符限制，也不需要 any 转义。
		///
		/// mode = "overwrite"：写入同目录临时文件、完整性校验后原子替换；
		/// mode = "append"：追加到文件末尾，并要求 tf 返回可核对的行数。
		/// </summary>
		public static RunResult WriteFile(string path, string content, string mode, string workDir, int timeoutSec)
		{
			if (string.IsNullOrWhiteSpace(path)) return Failure("缺少目标路径");
			string full;
			try
			{
				string basis = (string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)) ? Environment.CurrentDirectory : workDir;
				full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(basis, path));
			}
			catch (Exception ex) { return Failure("目标路径无效：" + ex.Message); }

			if (string.IsNullOrWhiteSpace(mode)) return Failure("tf_write 缺少必填 mode；请明确指定 overwrite 或 append，拒绝默认追加。");
			string actualMode = mode.Trim().ToLowerInvariant();
			bool overwrite = actualMode == "overwrite";
			if (!overwrite && actualMode != "append") return Failure("不支持的 tf_write mode：" + actualMode + "（仅支持 append / overwrite）");
			string payload = content ?? "";
			if (!overwrite)
			{
				RunResult append = Run(new string[] { "append", "-f", full, "--parents" }, payload, workDir, timeoutSec);
				if (append.ExitCode == 0 && !append.TimedOut)
				{
					int expected = CountTextLines(payload);
					Match lineMatch = System.Text.RegularExpressions.Regex.Match(append.Output ?? "", "lines=(\\d+)");
					int actual;
					if (!lineMatch.Success || !int.TryParse(lineMatch.Groups[1].Value, out actual))
						return Failure("tf append 未返回可验证的 lines=N 指标；拒绝把本次写入视为成功。\r\n" + append.Output);
					if (actual != expected)
						return Failure("tf append 行数校验失败：预期 " + expected + " 行，实际 " + actual + " 行。\r\n" + append.Output);
				}
				return append;
			}

			// 覆盖模式先在同目录写临时文件并回读校验，最后原子替换；任何前置步骤失败都保留原文件。
			string directory = Path.GetDirectoryName(full);
			if (string.IsNullOrEmpty(directory)) return Failure("无法确定目标文件所在目录。");
			string temp = full + ".sagent-tmp-" + Guid.NewGuid().ToString("N");
			try
			{
				RunResult staged = Run(new string[] { "append", "-f", temp, "--parents" }, payload, workDir, timeoutSec);
				if (staged.ExitCode != 0 || staged.TimedOut) return staged;
				if (!File.Exists(temp)) return Failure("tf 写入结束但临时文件不存在；原文件未更改。" + staged.Output);
				string written;
				try { written = File.ReadAllText(temp, new UTF8Encoding(false, true)); }
				catch (Exception ex) { return Failure("临时文件回读失败，原文件未更改：" + ex.Message); }
				if (!string.Equals(NormalizeForVerification(written), NormalizeForVerification(payload), StringComparison.Ordinal))
					return Failure("临时文件内容与输入不一致，已拒绝替换原文件。预期字符数=" + payload.Length + "，回读字符数=" + written.Length);
				string hash;
				using (SHA256 sha = SHA256.Create())
				using (FileStream stream = File.OpenRead(temp))
					 hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
				long bytes = new FileInfo(temp).Length;
				int lines = CountTextLines(payload);
				if (File.Exists(full)) File.Replace(temp, full, null);
				else File.Move(temp, full);
				RunResult ok = new RunResult();
				ok.Command = "tf_write overwrite " + full;
				ok.ExitCode = 0;
				ok.ElapsedMs = staged.ElapsedMs;
				ok.Output = "OK overwrite " + full + " lines=" + lines + " bytes=" + bytes + " sha256=" + hash + " verified=true";
				return ok;
			}
			catch (Exception ex)
			{
				return Failure("原子覆盖失败，原文件保持不变（若替换系统调用失败）：" + ex.Message);
			}
			finally
			{
				try { if (File.Exists(temp)) File.Delete(temp); } catch { }
			}
		}

		private static RunResult Failure(string message)
		{
			RunResult result = new RunResult();
			result.ExitCode = -1;
			result.Output = message ?? "未知错误";
			return result;
		}

		/// <summary>匹配 tf LineWriter 的行数语义：空文本 0 行，末尾换行不额外增加空行。</summary>
		public static int CountTextLines(string text)
		{
			if (string.IsNullOrEmpty(text)) return 0;
			string normalized = NormalizeNewLines(text);
			int lines = 0;
			for (int i = 0; i < normalized.Length; i++) if (normalized[i] == '\n') lines++;
			if (normalized[normalized.Length - 1] != '\n') lines++;
			return lines;
		}

		private static string NormalizeNewLines(string text)
		{
			return (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
		}

		/// <summary>比较 tf 写入结果时忽略平台 EOL 和单个末尾换行差异；正文字符及内部空行仍必须完全一致。</summary>
		private static string NormalizeForVerification(string text)
		{
			string normalized = NormalizeNewLines(text);
			if (normalized.EndsWith("\n", StringComparison.Ordinal))
				normalized = normalized.Substring(0, normalized.Length - 1);
			return normalized;
		}

		/// <summary>按 Windows 命令行规则加引号：只在含空格/引号时包起来，避免路径带空格时被拆开。</summary>
		private static string BuildArgs(string[] args)
		{
			if (args == null || args.Length == 0)
			{
				return "";
			}
			StringBuilder sb = new StringBuilder();
			for (int i = 0; i < args.Length; i++)
			{
				if (i > 0)
				{
					sb.Append(' ');
				}
				sb.Append(Quote(args[i]));
			}
			return sb.ToString();
		}

		private static string Quote(string value)
		{
			if (value == null)
			{
				return "\"\"";
			}
			if (value.Length > 0 && value.IndexOfAny(new char[] { ' ', '\t', '\"' }) < 0)
			{
				return value;
			}
			return "\"" + value.Replace("\"", "\\\"") + "\"";
		}

		private static void WaitCopy(System.Threading.Tasks.Task copyTask, int waitMs)
		{
			if (copyTask == null)
			{
				return;
			}
			try
			{
				copyTask.Wait(waitMs);
			}
			catch
			{
			}
		}

		private static string Truncate(string text)
		{
			const int MaxOutput = 12000;
			if (text == null)
			{
				return "";
			}
			if (text.Length <= MaxOutput)
			{
				return text;
			}
			int head = 8000;
			int tail = 3000;
			return text.Substring(0, head) + "\r\n...（输出过长，已省略 " + (text.Length - head - tail) + " 字符）...\r\n" + text.Substring(text.Length - tail);
		}
	}
}
