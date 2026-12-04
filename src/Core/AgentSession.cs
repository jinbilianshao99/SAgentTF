using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EAgentX.Engines;
using EAgentX.Util;

namespace EAgentX.Core
{
	/// <summary>
	/// 智能体主循环：发送 → 解析 → 审批 → 执行 → 回喂，直到 [TASK_DONE] 或步数用尽。
	/// 每一步都会写进会话轨迹（&lt;工作目录&gt;\.eagentx\session-时间戳.md），可审计。
	/// </summary>
	public class AgentSession : IDisposable
	{
		private readonly Settings S;

		private readonly PowerShellRunner Runner;

		private readonly object FileGate = new object();

		private readonly string TranscriptPath;

		private bool Started;

		/// <summary>是否已经跑过任务；决定首轮是发完整任务包装还是「新任务」追问。</summary>
		private bool HasRun;

		/// <summary>上一轮模型回答到达的时间。发送间隔从这里开始算（回答之后 → 下一次发送）。</summary>
		private DateTime LastReplyAt = DateTime.MinValue;

		/// <summary>模型只回文字、不给命令时自动催它继续的次数；给了命令就清零。</summary>
		private int ContinueNudges;

		private static readonly Random Rng = new Random();

		private static readonly object RngGate = new object();

		/// <summary>测试版：本次任务要随消息一起发送的附件（截图/上传）。</summary>
		private string[] PendingAttachments;

		/// <summary>命令审批回调，返回 false 表示用户拒绝执行。</summary>
		public Func<string, bool> ApproveHandler;

		public IChatEngine Engine { get; private set; }

		public string TranscriptFile
		{
			get
			{
				return TranscriptPath;
			}
		}

		public event Action<string> StateChanged;

		public event Action<string> AssistantMessage;

		public event Action<string> CommandStarted;

		public event Action<RunResult> CommandFinished;

		public event Action<string> UserMessage;

		public AgentSession(Settings settings, IChatEngine engine)
		{
			// 每个会话开始时随机抽一套人设变体，同一会话内保持一致
			PromptBuilder.PickPersonaForSession();
			S = settings;
			Engine = engine;
			Runner = new PowerShellRunner(settings.WorkDir, settings.CommandTimeoutSec);
			// 测试版：先把技能包解压到工作目录，提示词里会带上技能库路径
			Skills.Ensure(settings);
			// 窗口截图被遮挡时的浏览器兜底：走 CDP 页面截图，不依赖窗口是否可见
			WebEngine web = engine as WebEngine;
			if (web != null)
			{
				ToolRunner.BrowserCapture = delegate(IntPtr hwnd)
				{
					return web.TryCaptureWindow(hwnd);
				};
			}
			else
			{
				ToolRunner.BrowserCapture = null;
			}
			try
			{
				string sessionDir = Path.Combine(settings.WorkDir, ".eagentx");
				if (!Directory.Exists(sessionDir))
				{
					Directory.CreateDirectory(sessionDir);
				}
				TranscriptPath = Path.Combine(sessionDir, "session-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".md");
				WriteLine("# SAgentTF 会话记录\r\n");
				WriteLine("- 时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
				WriteLine("- 引擎: " + engine.Name);
				WriteLine("- 工作目录: " + settings.WorkDir);
				WriteLine("");
			}
			catch
			{
				// 轨迹写不了不能影响主流程
				TranscriptPath = null;
			}
		}

		public async Task<string> StartAsync(CancellationToken ct)
		{
			if (Started)
			{
				return "";
			}
			Raise(StateChanged, "正在连接引擎…");
			string info = await Engine.StartAsync(ct);
			Started = true;
			Raise(StateChanged, "引擎就绪");
			Log.Dim(info);
			return info;
		}

		/// <summary>重置引擎上下文与 Agent 轮次状态，供“新建会话”统一调用。</summary>
		public async Task ResetConversationAsync(CancellationToken ct)
		{
			if (!Started)
			{
				await StartAsync(ct);
			}
			await Engine.ResetConversationAsync(ct);
			HasRun = false;
			LastReplyAt = DateTime.MinValue;
			ContinueNudges = 0;
			PendingAttachments = null;
			WriteLine("## 系统\r\n\r\n已重置为新会话。\r\n");
			Raise(StateChanged, "新会话已就绪");
		}

		public async Task RunTaskAsync(string task, CancellationToken ct)
		{
			if (!Started)
			{
				await StartAsync(ct);
			}
			Raise(UserMessage, task);
			WriteLine("## 用户\r\n\r\n" + task + "\r\n");
			string outbound = HasRun
				? ("【新任务】\r\n" + task + "\r\n\r\n继续遵守系统提示词与工具协议。每轮最多输出一个可执行工具块；本地文件必须使用 tf_write。")
				: (Engine.UsesSystemPrompt ? PromptBuilder.FirstApiTask(task) : PromptBuilder.FirstTask(S, task));
			ContinueNudges = 0;
			PendingAttachments = null;
			int step = 0;
			int incompleteRetries = 0;
			int toolBridgeRetries = 0;
			int automaticNewChats = 0;
			while (step < S.MaxSteps)
			{
				ct.ThrowIfCancellationRequested();
				step++;
				// 网页版限流：上一次「回答结束」到这一次「发送指令」之间至少间隔 interval 秒
				// 测试版：SendIntervalMaxSec 大于下限时，每一步在 [下限, 上限] 里随机
				int intervalMs = NextIntervalMs();
				if (intervalMs > 0 && LastReplyAt != DateTime.MinValue)
				{
					int waitMs = intervalMs - (int)(DateTime.Now - LastReplyAt).TotalMilliseconds;
					if (waitMs > intervalMs)
					{
						// 系统时间被往回调时别无限等
						waitMs = intervalMs;
					}
					if (waitMs > 0)
					{
						Raise(StateChanged, "发送间隔：等待 " + (waitMs + 999) / 1000 + " 秒…");
						await Task.Delay(waitMs, ct);
					}
				}
				Raise(StateChanged, "第 " + step + " 步：等待模型回复…");
				string reply = null;
				ConversationLimitException limitEx = null;
				try
				{
					reply = await Engine.SendAsync(outbound, PendingAttachments, ct);
				}
				catch (ConversationLimitException ex)
				{
					// C# 5 不允许在 catch 里 await：先保存异常，出了 try/catch 再处理续接。
					limitEx = ex;
				}
				if (limitEx != null)
				{
					WebEngine web = Engine as WebEngine;
					if (web == null || !S.AutoNewChatOnLimit) throw limitEx;
					if (automaticNewChats >= 2)
					{
						string stop = "本任务已自动新建 2 次 ChatGPT 对话，但仍再次触发单会话长度上限。为避免无限切换和重复副作用，已停止自动续接。请检查本地会话记录后手动新建会话继续。";
						WriteLine("## 系统\r\n\r\n" + stop + "\r\n");
						throw new Exception(stop, limitEx);
					}
					automaticNewChats++;
					string transcriptTail = ReadTranscriptTail(16000);
					WriteLine("## 会话长度限制\r\n\r\n检测到单个 ChatGPT 对话达到长度上限（第 " + automaticNewChats + " 次自动续接）。\r\n" + limitEx.Message + "\r\n");
					Raise(StateChanged, "当前对话已达到长度上限，正在点击「新建聊天」并准备从本地记录续接（" + automaticNewChats + "/2）…");
					Log.Info("检测到单个对话长度限制；这不是账号额度或请求频率限流，准备创建新对话。");
					// 必须实际点击页面按钮，并确认新对话为空；失败时不把续接消息发送到旧会话。
					await web.StartNewConversationByClickAsync(ct);
					outbound = PromptBuilder.ConversationLimitContinuation(S, task, transcriptTail, outbound, limitEx.Message);
					LastReplyAt = DateTime.MinValue;
					ContinueNudges = 0;
					incompleteRetries = 0;
					toolBridgeRetries = 0;
					HasRun = true;
					if (step > 0) step--; // 会话切换不是模型执行步，不消耗 MaxSteps。
					WriteLine("## 系统\r\n\r\n已确认新对话为空。将携带原始任务、最近本地记录和未确认请求续接；已确认成功的副作用不会盲目重放。\r\n");
					Raise(StateChanged, "新对话已确认，正在恢复原任务…");
					continue;
				}
				// 只有成功取得模型回复后，才把会话标记为已有上下文；请求失败时下一次仍走首轮包装。
				HasRun = true;
				PendingAttachments = null;
				LastReplyAt = DateTime.Now;
				if (string.IsNullOrEmpty(reply) || reply.Trim().Length == 0)
				{
					throw new Exception("模型返回了空内容，请重试。");
				}
				Raise(AssistantMessage, reply);
				WriteLine("## 助手（第 " + step + " 步）\r\n\r\n" + reply + "\r\n");
				ParsedCommand parsed = CommandParser.Parse(reply);
				if (!string.IsNullOrEmpty(parsed.ParseError))
				{
					incompleteRetries++;
					string parseNote = "【工具解析拒绝】本轮未执行（" + incompleteRetries + "/3）：" + parsed.ParseError;
					Log.Error(parseNote);
					WriteLine("## 系统\r\n\r\n" + parseNote + "\r\n");
					Raise(StateChanged, "工具格式未识别，正在要求模型按协议重发（" + incompleteRetries + "/3）…");
					if (incompleteRetries >= 3)
					{
						throw new Exception("模型连续输出不符合 SAgentTF 工具协议的内容，已停止以避免错误执行。\r\n" + parsed.ParseError);
					}
					if (parsed.ParseError.StartsWith("【工具调用歧义】", StringComparison.Ordinal))
					{
						outbound = PromptBuilder.AmbiguousToolOutput(parsed.ParseError);
					}
					else
					{
						outbound = PromptBuilder.ToolProtocolError(parsed.ParseError);
					}
					continue;
				}
				if (parsed.NeedInput)
				{
					Raise(StateChanged, "等待用户补充信息");
					WriteLine("## 助手请求补充信息\r\n\r\n" + reply + "\r\n");
					return;
				}

				// tf_write：代码块原文直接落盘。它不受 4000 字符命令配额限制，
				// 也不经过 here-string，所以模型可以一次写很大一段内容。
				if (parsed.Tool == ToolKind.FileWrite)
				{
					incompleteRetries = 0;
					ContinueNudges = 0;
					string target = (parsed.FileWritePath == null) ? "" : parsed.FileWritePath.Trim();
					if (target.Length == 0)
					{
						// 这个分支必须可见：上一版既不写日志也不写转录，
						// 导致「模型一直报缺少路径」在现场完全看不见。
						string noPath = "tf_write 缺少路径（语言行与正文首行都没有 path=），已要求模型重发。";
						Log.Error(noPath);
						WriteLine("## 系统\r\n\r\n" + noPath + "\r\n");
						Raise(StateChanged, "写入路径缺失，已要求模型重发");
						outbound = PromptBuilder.FileWriteMissingPath();
						continue;
					}
					string content = parsed.ToolPayload ?? "";
					string mode = parsed.FileWriteMode;
					if (ApproveHandler != null && !ApproveHandler("【写入文件】" + target + "（" + mode + "，" + content.Length + " 字符）"))
					{
						WriteLine("## 审批\r\n\r\n用户拒绝写入 " + target + "。\r\n");
						Raise(StateChanged, "写入被拒绝，已把结果告知模型");
						outbound = PromptBuilder.Denied("【写入文件】" + target);
						continue;
					}
					Raise(CommandStarted, "【写入文件】" + target);
					WriteLine("## 写入文件\r\n\r\n" + target + "（" + mode + "，" + content.Length + " 字符）\r\n");
					Raise(StateChanged, "写入文件：" + target + "…");
					string writeTarget = target;
					string writeMode = mode;
					string writeBody = content;
					RunResult writeRun = await Task.Run(() => TfRunner.WriteFile(writeTarget, writeBody, writeMode, S.WorkDir, S.CommandTimeoutSec));
					Raise(CommandFinished, writeRun);
					WriteLine("## 写入结果\r\n\r\n- 退出码: " + writeRun.ExitCode + "（" + writeRun.ElapsedMs + " ms）\r\n\r\n```text\r\n" + (writeRun.Output ?? "") + "\r\n```\r\n");
					if (writeRun.ExitCode != 0 || writeRun.TimedOut)
					{
						Log.Error("写入文件失败：" + writeRun.Output);
					}
					// 完整性检测：缺少指标、解析失败或行数不一致，一律不继续后续步骤。
					int expectedLines = TfRunner.CountTextLines(writeBody);
					if (writeRun.ExitCode == 0 && !writeRun.TimedOut)
					{
						System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(writeRun.Output ?? "", "lines=(\\d+)");
						int wroteLines;
						if (!m.Success || !int.TryParse(m.Groups[1].Value, out wroteLines) || wroteLines != expectedLines)
						{
							string actual = m.Success ? m.Groups[1].Value : "缺失";
							string warn = "【写入完整性校验失败】预期写入 " + expectedLines + " 行，tf 回报 " + actual + " 行。未获得可验证的完整写入回执，暂不执行后续步骤；请检查目标文件并完整重发 tf_write（mode=overwrite）。";
							Log.Error(warn);
							outbound = warn + "\r\n" + PromptBuilder.Feedback(writeRun);
							continue;
						}
					}
					if (parsed.Done && writeRun.ExitCode == 0 && !writeRun.TimedOut)
					{
						Raise(StateChanged, "任务完成");
						return;
					}
					outbound = PromptBuilder.Feedback(writeRun);
					continue;
				}

				// 测试版：截图 / 上传 / 鼠标 / 键盘 → 宿主执行，把结果（和附件）回喂给模型
				if (parsed.Tool != ToolKind.None && parsed.Tool != ToolKind.Command)
				{
					incompleteRetries = 0;
					ContinueNudges = 0;
					string toolName = PromptBuilder.KindName(parsed.Tool);
					if (!S.EnableTools)
					{
						Raise(StateChanged, "扩展工具已在设置里关闭，已把结果告知模型");
						WriteLine("## 系统\r\n\r\n扩展工具已关闭，拒绝执行：" + toolName + "\r\n");
						outbound = "【工具已关闭】设置里关闭了截图 / 上传 / 鼠标 / 键盘，只能用 PowerShell 完成任务。请改用 ```powershell_tool 代码块，或输出 [TASK_DONE] 结束。";
						continue;
					}
					string payload = (parsed.ToolPayload == null) ? "" : parsed.ToolPayload;
					if ((parsed.Tool == ToolKind.Mouse || parsed.Tool == ToolKind.Keyboard) && ApproveHandler != null &&
						!ApproveHandler("【" + toolName + "】" + payload))
					{
						WriteLine("## 审批\r\n\r\n用户拒绝执行该工具调用。\r\n");
						Raise(StateChanged, "工具调用被拒绝，已把结果告知模型");
						outbound = PromptBuilder.Denied("【" + toolName + "】" + payload);
						continue;
					}
					Raise(CommandStarted, "【" + toolName + "】" + payload);
					WriteLine("## 工具（" + toolName + "）\r\n\r\n```text\r\n" + payload + "\r\n```\r\n");
					Raise(StateChanged, "执行工具：" + toolName + "…");
					long startedAt = Environment.TickCount;
					ToolResult toolResult = await Task.Run(() => ToolRunner.Run(S, parsed.Tool, parsed.ToolPayload));
					RunResult toolRun = new RunResult();
					toolRun.Command = "【" + toolName + "】" + payload;
					toolRun.ExitCode = (toolResult.Ok ? 0 : 1);
					toolRun.Output = toolResult.Text;
					toolRun.ElapsedMs = Environment.TickCount - startedAt;
					Raise(CommandFinished, toolRun);
					WriteLine("## 工具结果\r\n\r\n" + (toolResult.Text == null ? "" : toolResult.Text) + "\r\n");
					if (parsed.Done && toolResult.Ok)
					{
						Raise(StateChanged, "任务完成");
						return;
					}
					if (!toolResult.Ok)
					{
						Log.Error("工具执行失败：" + toolResult.Text);
					}
					outbound = PromptBuilder.ToolFeedback(toolResult.Text, parsed.Tool, toolResult.Ok);
					PendingAttachments = toolResult.Attachments;
					continue;
				}

				// 情况一：有命令，但形状不完整（被截断）→ 不执行，要求重写
				if (parsed.Command != null && !CommandShape.IsComplete(parsed.Command))
				{
					incompleteRetries++;
					string warning = "命令可能被截断，已拒绝执行（" + incompleteRetries + "/3）：\r\n" + parsed.Command;
					Log.Error(warning);
					WriteLine("## 系统\r\n\r\n" + warning + "\r\n");
					Raise(StateChanged, "命令不完整，正在让模型重写（" + incompleteRetries + "/3）…");
					if (incompleteRetries >= 3)
					{
						throw new Exception("模型连续返回不完整命令（引号/括号/here-string 未闭合，或结尾停在操作符）。\r\n请点「新建会话」开一个干净的对话后重试，避免旧上下文继续影响输出。");
					}
					outbound = PromptBuilder.Incomplete(parsed.Command);
					continue;
				}

				// 情况二：没有命令，但回复里的代码块围栏没闭合 → 同样是残片
				if (parsed.Command == null && !parsed.Done && CommandParser.HasUnclosedFence(reply))
				{
					incompleteRetries++;
					string warning = "回复里的代码块没有闭合，已拒绝执行（" + incompleteRetries + "/3）。";
					Log.Error(warning);
					WriteLine("## 系统\r\n\r\n" + warning + "\r\n");
					Raise(StateChanged, "回复不完整，正在让模型重写（" + incompleteRetries + "/3）…");
					if (incompleteRetries >= 3)
					{
						throw new Exception("模型连续返回不完整回复（代码块未闭合）。\r\n请点「新建会话」后重试。");
					}
					outbound = PromptBuilder.Incomplete("（回复中的代码块没有闭合）");
					continue;
				}

				// 情况三：没有命令 → 先确认是不是在等用户补充信息，否则自动催它继续
				if (parsed.Command == null)
				{
					if (parsed.Done)
					{
						Raise(StateChanged, "任务完成");
						return;
					}
					if (parsed.NeedInput)
					{
						Raise(StateChanged, "等待你的补充信息");
						return;
					}
					// 模型有时会把 SAgentTF 的文本协议误认为 ChatGPT 原生 Function Calling，
					// 然后回复“当前会话没有开放本机工具”。这种回复不是用户缺少权限，
					// 应优先明确纠正协议一次，而不是发送普通“继续”提示导致重复拒绝。
					if (PromptBuilder.LooksLikeToolAccessRefusal(reply))
					{
						if (toolBridgeRetries >= 1)
						{
							string refusal = "模型在明确说明 SAgentTF 文本协议后，仍然拒绝输出宿主工具代码块。为避免重复催办，已停止本轮。请检查当前系统提示词是否被自定义指令覆盖，或在新会话重试。";
							Log.Error(refusal);
						WriteLine("## 系统\r\n\r\n" + refusal + "\r\n");
							throw new Exception(refusal);
						}
						toolBridgeRetries++;
						string recovery = PromptBuilder.ToolBridgeRecovery(task, reply, S.WorkDir);
						string note = "检测到模型误判 SAgentTF 工具不可用，已发送一次协议纠正；不会执行上一轮普通说明文字。";
						Log.Info(note);
						WriteLine("## 系统\r\n\r\n" + note + "\r\n");
						Raise(StateChanged, "纠正模型对 SAgentTF 工具协议的误判…");
						outbound = recovery;
						continue;
					}
					if (ContinueNudges < 1)
					{
						ContinueNudges++;
						string nudge = "模型没有给出命令，自动催它继续（" + ContinueNudges + "/1）。";
						Log.Info(nudge);
						WriteLine("## 系统\r\n\r\n" + nudge + "\r\n");
						Raise(StateChanged, "模型只回了文字，正在催它继续（" + ContinueNudges + "/1）…");
						outbound = PromptBuilder.Continue();
						continue;
					}
					Raise(StateChanged, "本轮结束（没有需要执行的命令）");
					return;
				}

				incompleteRetries = 0;
				ContinueNudges = 0;
				bool approved = true;
				if (ApproveHandler != null)
				{
					approved = ApproveHandler(parsed.Command);
				}
				if (!approved)
				{
					WriteLine("## 审批\r\n\r\n用户拒绝执行该命令。\r\n");
					Raise(StateChanged, "命令被拒绝，已把结果告知模型");
					outbound = PromptBuilder.Denied(parsed.Command);
					continue;
				}

				Raise(CommandStarted, parsed.Command);
				WriteLine("## 命令\r\n\r\n```powershell\r\n" + parsed.Command + "\r\n```\r\n");
				Raise(StateChanged, "执行命令中…");
				RunResult result = await Task.Run(() => Runner.Run(parsed.Command));
				Raise(CommandFinished, result);
				WriteLine("## 执行结果\r\n\r\n- 退出码: " + result.ExitCode + "（" + result.ElapsedMs + " ms）\r\n\r\n```text\r\n" + (result.Output ?? "") + "\r\n```\r\n");
				// 模型常把 [TASK_DONE] 写进命令末尾的 Write-Output/注释里；命令失败时不能当成完成
				if (parsed.Done && result.ExitCode == 0 && !result.TimedOut)
				{
					Raise(StateChanged, "任务完成");
					return;
				}
				outbound = PromptBuilder.Feedback(result);
			}
			string tip = PromptBuilder.MaxStepsReached(S.MaxSteps);
			Raise(StateChanged, tip);
			Log.Dim(tip);
			WriteLine("## 系统\r\n\r\n" + tip + "\r\n");
		}

		/// <summary>只读取最近一段本地会话轨迹，避免长任务续接时把整份记录灌入模型上下文。</summary>
		private string ReadTranscriptTail(int maxChars)
		{
			if (string.IsNullOrEmpty(TranscriptPath) || !File.Exists(TranscriptPath)) return "（本地会话记录不可用。）";
			try
			{
				const int MaxBytes = 96 * 1024;
				byte[] bytes;
				using (FileStream stream = new FileStream(TranscriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
				{
					int count = (int)Math.Min(stream.Length, MaxBytes);
					stream.Seek(-count, SeekOrigin.End);
					bytes = new byte[count];
					int offset = 0;
					while (offset < count)
					{
						int read = stream.Read(bytes, offset, count - offset);
						if (read <= 0) break;
						offset += read;
					}
					if (offset != bytes.Length) Array.Resize(ref bytes, offset);
				}
				string text = new UTF8Encoding(false, false).GetString(bytes);
				if (text.Length > maxChars)
				{
					text = text.Substring(text.Length - maxChars);
					int firstLine = text.IndexOf('\n');
					if (firstLine >= 0 && firstLine < text.Length - 1) text = text.Substring(firstLine + 1);
					text = "[较早记录已截断，仅保留最近内容]\r\n" + text;
				}
				return text.Trim();
			}
			catch (Exception ex)
			{
				return "（读取本地会话记录失败：" + ex.Message + "）";
			}
		}

		private void WriteLine(string text)
		{
			if (string.IsNullOrEmpty(TranscriptPath))
			{
				return;
			}
			try
			{
				lock (FileGate)
				{
					File.AppendAllText(TranscriptPath, text + "\r\n", Encoding.UTF8);
				}
			}
			catch
			{
			}
		}

		private int NextIntervalMs()
		{
			int min = S.SendIntervalSec;
			if (min <= 0)
			{
				return 0;
			}
			int max = S.SendIntervalMaxSec;
			if (max < min)
			{
				max = min;
			}
			// 用连续均匀随机（毫秒级）而非整数秒，避免间隔集中在几个固定值上。
			int milliseconds = min * 1000;
			if (max > min)
			{
				lock (RngGate)
				{
					// 在 [min*1000, max*1000) 里取连续值
					milliseconds = (int)(min * 1000 + Rng.NextDouble() * (max - min) * 1000);
				}
			}
			return milliseconds;
		}

		private static void Raise(Action<string> handler, string value)
		{
			if (handler == null)
			{
				return;
			}
			try
			{
				handler(value);
			}
			catch
			{
				// 界面回调抛异常不能打断智能体循环
			}
		}

		private static void Raise(Action<RunResult> handler, RunResult value)
		{
			if (handler == null)
			{
				return;
			}
			try
			{
				handler(value);
			}
			catch
			{
			}
		}

		public void Dispose()
		{
			try
			{
				if (Engine != null)
				{
					Engine.Dispose();
				}
			}
			catch
			{
			}
			Engine = null;
		}
	}
}
