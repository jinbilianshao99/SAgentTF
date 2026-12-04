using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EAgentX.Net;
using EAgentX.Util;

namespace EAgentX.Engines
{

	public class WebEngine : IChatEngine, IDisposable
	{
		private const string InputMissingMarker = "输入框: 未找到";

		private readonly Settings S;

		private EdgeLauncher Launcher;

		private CdpClient Cdp;

		public bool UsesSystemPrompt { get { return false; } }

		public string Name
		{
			get
			{
				return "ChatGPT 网页版（CDP）";
			}
		}

		public string Diagnostics { get; private set; }

		/// <summary>本次启动的浏览器进程 ID（复用时为 0）。</summary>
		public int BrowserProcessId
		{
			get
			{
				return (Launcher == null) ? 0 : Launcher.ProcessId;
			}
		}

		public WebEngine(Settings settings)
		{
			S = settings;
			Diagnostics = "";
		}

		/// <summary>
		/// 截图工具的浏览器兜底：用 CDP 的 Page.captureScreenshot 直接取页面渲染结果。
		/// 它不经过屏幕合成，所以浏览器被别的软件盖住、甚至最小化时也能截到。
		/// 不是本程序启动/连接的浏览器窗口时返回 null，交给 ToolRunner 走其它截图方案。
		/// </summary>
		public byte[] TryCaptureWindow(IntPtr hwnd)
		{
			if (Cdp == null || !IsOurBrowserWindow(hwnd))
			{
				return null;
			}
			try
			{
				Dictionary<string, object> parameters = new Dictionary<string, object>
				{
					{ "format", "jpeg" },
					{ "quality", 85 },
					{ "fromSurface", true },
					{ "captureBeyondViewport", false }
				};
				Dictionary<string, object> response = Cdp.SendAsync("Page.captureScreenshot", parameters, 20000).GetAwaiter().GetResult();
				Dictionary<string, object> result = Json.Obj(Json.Get(response, "result"));
				string data = Json.GetStr(result, "data");
				if (string.IsNullOrEmpty(data))
				{
					return null;
				}
				return Convert.FromBase64String(data);
			}
			catch (Exception ex)
			{
				Log.Dim("CDP 页面截图失败: " + ex.Message);
				return null;
			}
		}

		private bool IsOurBrowserWindow(IntPtr hwnd)
		{
			if (hwnd == IntPtr.Zero)
			{
				return false;
			}
			int pid;
			Win32.GetWindowThreadProcessId(hwnd, out pid);
			if (BrowserProcessId > 0)
			{
				return pid == BrowserProcessId;
			}
			string cls = Win32.GetClass(hwnd);
			if (!string.Equals(cls, "Chrome_WidgetWin_1", StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(cls, "Chrome_WidgetWin_0", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			string title = Win32.GetTitle(hwnd);
			return title.IndexOf("ChatGPT", StringComparison.OrdinalIgnoreCase) >= 0;
		}

		public async Task<string> StartAsync(CancellationToken ct)
		{
			if (Cdp != null && !string.IsNullOrEmpty(Diagnostics))
			{
				return Diagnostics;
			}
			string diag = await ConnectAsync(ct);
			if (diag.IndexOf(InputMissingMarker, StringComparison.Ordinal) >= 0)
			{
				// 还停在登录页：给用户时间在浏览器里登录，而不是立刻报「找不到输入框」
				if (diag.IndexOf("检测到登录表单", StringComparison.Ordinal) >= 0)
				{
					diag = await WaitForLoginAsync(ct);
				}
				if (diag.IndexOf(InputMissingMarker, StringComparison.Ordinal) >= 0)
				{
					throw new Exception("没有在页面上找到聊天输入框。\r\n请先在打开的浏览器窗口里登录 " + S.StartUrl + "，进入对话页后点「重新检测」。\r\n\r\n" + diag);
				}
			}
			return diag;
		}

		/// <summary>ChatGPT 登录页的地址特征（登录页不一定有密码框，微信/短信登录都没有）。</summary>
		private static bool LooksLikeLoginUrl(string url)
		{
			if (string.IsNullOrEmpty(url))
			{
				return false;
			}
			string lower = url.ToLowerInvariant();
			return lower.IndexOf("/sign_in", StringComparison.Ordinal) >= 0 || lower.IndexOf("/signin", StringComparison.Ordinal) >= 0 || lower.IndexOf("/sign-in", StringComparison.Ordinal) >= 0 || lower.IndexOf("/login", StringComparison.Ordinal) >= 0;
		}

		/// <summary>
		/// 页面停留在登录页时，最多等 2 分钟让用户完成登录。
		/// 登录成功会整页刷新，window.__sagent 丢失，所以每轮都要重新注入再判断。
		/// </summary>
		private async Task<string> WaitForLoginAsync(CancellationToken ct)
		{
			const int LoginWaitMs = 120000;
			Log.Info("浏览器还停在登录页，请在打开的窗口里登录 ChatGPT；程序最多等 " + (LoginWaitMs / 1000) + " 秒…");
			Stopwatch watch = Stopwatch.StartNew();
			string diag = Diagnostics;
			int round = 0;
			while (watch.ElapsedMilliseconds < LoginWaitMs)
			{
				ct.ThrowIfCancellationRequested();
				await Task.Delay(2500, ct);
				round++;
				try
				{
					object injected = await Cdp.EvaluateAsync(BuildHelper(), 15000);
					if (injected == null || injected.ToString() != "ok")
					{
						continue;
					}
					diag = await ReadDiagnosticsAsync();
					if (diag.IndexOf(InputMissingMarker, StringComparison.Ordinal) < 0)
					{
						Log.Info("检测到页面已进入对话状态，继续连接。");
						return diag;
					}
					if (round % 8 == 0)
					{
						Log.Dim("仍在等待登录…（已等 " + (watch.ElapsedMilliseconds / 1000) + " 秒）");
					}
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch
				{
					// 页面正在跳转时注入会失败，下一轮再试
				}
			}
			return diag;
		}

		public async Task<string> ProbeAsync(CancellationToken ct)
		{
			return await ConnectAsync(ct);
		}

		private async Task<string> ConnectAsync(CancellationToken ct)
		{
			Launcher = new EdgeLauncher(S);
			Launcher.EnsureStarted();
			string ws = await Launcher.WaitForChatTargetAsync(90000, ct);
			Cdp = new CdpClient();
			await Cdp.ConnectAsync(ws, 15000);
			await Cdp.SendAsync("Runtime.enable", null, 8000);
			await Cdp.SendAsync("Page.enable", null, 8000);
			await EnsureStartUrlAsync(ct);
			object injected = await Cdp.EvaluateAsync(BuildHelper(), 15000);
			string status = ((injected == null) ? "" : injected.ToString());
			if (status != "ok")
			{
				throw new Exception("注入页面脚本失败: " + status);
			}
			Diagnostics = await ReadDiagnosticsAsync();
			return Diagnostics;
		}

		public async Task ResetConversationAsync(CancellationToken ct)
		{
			await ResetAsync(ct);
		}

		public async Task ResetAsync(CancellationToken ct)
		{
			await StartNewConversationByClickAsync(ct);
		}

		/// <summary>
		/// 通过真实 CDP 鼠标事件点击 ChatGPT 页面上的「新建聊天」按钮。
		/// 不使用 JS element.click，也不把导航到首页当成已新建会话。
		/// </summary>
		public async Task StartNewConversationByClickAsync(CancellationToken ct)
		{
			if (Cdp == null) throw new Exception("网页引擎还没有连接。");
			object injected = await Cdp.EvaluateAsync(BuildHelper(), 15000);
			if (injected == null || injected.ToString() != "ok")
				throw new Exception("无法准备 ChatGPT 页面检测脚本：" + (injected == null ? "无返回" : injected.ToString()));

			Dictionary<string, object> point = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.newChatPoint()", 8000));
			if (point == null || !Json.GetBool(point, "found", false))
				throw new Exception("未找到 ChatGPT 可点击的「新建聊天」按钮。没有执行页面导航，也没有清除当前上下文。\r\n" + await ReadDiagnosticsAsync());

			double x = Convert.ToDouble(Json.Get(point, "x"));
			double y = Convert.ToDouble(Json.Get(point, "y"));
			if (x <= 0.0 || y <= 0.0) throw new Exception("ChatGPT 新建聊天按钮坐标无效，已取消点击。");
			string label = Json.GetStr(point, "label") ?? "New chat";
			await DispatchMouseClickAsync(x, y);
			Log.Info("已通过 CDP 鼠标事件点击 ChatGPT「新建聊天」按钮（" + label + "）。正在确认新对话输入框与空消息状态…");

			Stopwatch watch = Stopwatch.StartNew();
			int stableEmpty = 0;
			while (watch.ElapsedMilliseconds < 20000)
			{
				ct.ThrowIfCancellationRequested();
				await Task.Delay(400, ct);
				Dictionary<string, object> state = null;
				try { state = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.conversationState()", 8000)); }
				catch { }
				if (state == null) continue;
				bool clean = Json.GetBool(state, "inputFound", false) &&
					Json.GetInt(state, "inputLength", -1) == 0 &&
					Json.GetInt(state, "messages", -1) == 0 &&
					Json.GetInt(state, "userMessages", -1) == 0 &&
					Json.GetInt(state, "assistantMessages", -1) == 0 &&
					!Json.GetBool(state, "generating", true);
				if (clean) stableEmpty++;
				else stableEmpty = 0;
				if (stableEmpty >= 2)
				{
					Diagnostics = await ReadDiagnosticsAsync();
					Log.Info("ChatGPT 新会话已确认：输入框可用，消息列表为空。");
					return;
				}
			}
			throw new TimeoutException("已点击 ChatGPT「新建聊天」，但 20 秒内未能确认空白新对话。为避免把续接任务发到旧会话，程序不会自动继续。\r\n" + await ReadDiagnosticsAsync());
		}

		private async Task DispatchMouseClickAsync(double x, double y)
		{
			Dictionary<string, object> move = new Dictionary<string, object>();
			move["type"] = "mouseMoved"; move["x"] = x; move["y"] = y;
			await Cdp.SendAsync("Input.dispatchMouseEvent", move, 8000);
			Dictionary<string, object> down = new Dictionary<string, object>();
			down["type"] = "mousePressed"; down["x"] = x; down["y"] = y; down["button"] = "left"; down["clickCount"] = 1;
			await Cdp.SendAsync("Input.dispatchMouseEvent", down, 8000);
			Dictionary<string, object> up = new Dictionary<string, object>();
			up["type"] = "mouseReleased"; up["x"] = x; up["y"] = y; up["button"] = "left"; up["clickCount"] = 1;
			await Cdp.SendAsync("Input.dispatchMouseEvent", up, 8000);
		}

		private async Task EnsureStartUrlAsync(CancellationToken ct)
		{
			string href = await GetHrefAsync();
			if (href.IndexOf("chatgpt.com", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return;
			}
			Log.Dim("当前标签页: " + href + "，正在跳转到 " + S.StartUrl);
			Dictionary<string, object> navParams = new Dictionary<string, object> { { "url", S.StartUrl } };
			await Cdp.SendAsync("Page.navigate", navParams, 15000);
			for (int i = 0; i < 60; i++)
			{
				ct.ThrowIfCancellationRequested();
				await Task.Delay(1000, ct);
				if ((await GetHrefAsync()).IndexOf("chatgpt.com", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					break;
				}
			}
			for (int j = 0; j < 40; j++)
			{
				ct.ThrowIfCancellationRequested();
				object state;
				try
				{
					state = await Cdp.EvaluateAsync("document.readyState", 8000);
				}
				catch
				{
					state = null;
				}
				if (state != null && state.ToString() == "complete")
				{
					break;
				}
				await Task.Delay(500, ct);
			}
		}

		/// <summary>当前页面地址；页面正在跳转时返回空串。</summary>
		private async Task<string> GetHrefAsync()
		{
			try
			{
				object href = await Cdp.EvaluateAsync("location.href", 8000);
				return (href == null) ? "" : href.ToString();
			}
			catch
			{
				return "";
			}
		}

		/// <summary>
		/// 发送一条消息并等回复。命中网页版「消息发送过于频繁」时按设置等待后自动重发，
		/// 避免一次限流就把整条任务链打断（代价是会话里会多出一条重复的用户消息）。
		/// 测试版：attachments 非空时先把文件塞进网页附件框。
		/// </summary>
		public async Task<string> SendAsync(string text, string[] attachments, CancellationToken ct)
		{
			int retries = Math.Max(0, Math.Min(10, S.RateLimitRetries));
			int waitSec = Math.Max(10, Math.Min(1800, S.RateLimitWaitSec));
			for (int attempt = 0; ; attempt++)
			{
				string reply = null;
				RateLimitException limited = null;
				// C# 5 不允许在 catch 里 await，所以先把异常存下来，出了 try 再决定等多久
				try
				{
					if (attachments != null && attachments.Length > 0)
					{
						Log.Info(await AttachFilesAsync(attachments, ct));
						await Task.Delay(800, ct);
					}
					reply = await SendOnceAsync(text, ct);
				}
				catch (RateLimitException ex)
				{
					limited = ex;
				}
				if (limited == null)
				{
					return reply;
				}
				if (attempt >= retries)
				{
					if (attempt > 0)
					{
						throw new RateLimitException(limited.Message + "\r\n\r\n已自动等待重发 " + attempt + " 次仍未恢复。\r\n可以稍后再试，或在设置里调大「限流重试次数 / 限流等待」。");
					}
					throw limited;
				}
				int delaySec = waitSec << attempt;
				if (delaySec > 1800)
				{
					delaySec = 1800;
				}
				Log.Info("ChatGPT 限流：等待 " + delaySec + " 秒后自动重发（第 " + (attempt + 1) + "/" + retries + " 次重试）…");
				await Task.Delay(delaySec * 1000, ct);
				Log.Info("限流等待结束，重新发送上一条消息…");
			}
		}

		private async Task<string> SendOnceAsync(string text, CancellationToken ct)
		{
			if (Cdp == null)
			{
				throw new Exception("网页引擎还没有连接。");
			}

			int inserted = await SetInputAsync(text);
			Log.Dim("输入框已通过 CDP 输入 " + inserted + " 字符，并完成内容校验");

			Dictionary<string, object> beforeMap = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.beforeSend(" + Json.Encode(text) + ")", 10000));
			int beforeAssistants = Json.GetInt(beforeMap, "assistantCount", Json.GetInt(beforeMap, "count", 0));
			int beforeUsers = Json.GetInt(beforeMap, "userMessages", 0);
			int beforeMessages = Json.GetInt(beforeMap, "messages", 0);
			Log.Dim("发送前消息: user=" + beforeUsers + " · assistant=" + beforeAssistants + " · total=" + beforeMessages);

			bool usedButton = await ClickSendButtonAsync();
			if (usedButton)
			{
				Log.Dim("提交方式: CDP 鼠标点击发送按钮");
			}
			else
			{
				await DispatchEnterAsync();
				Log.Dim("提交方式: CDP 可信 Enter 键事件（未找到发送按钮）");
			}

			bool submitted = await WaitForSubmittedAsync(text, beforeUsers, beforeMessages, 10000, ct);
			if (!submitted)
			{
				// 仅当原文仍完整留在输入框时才尝试备用方式；不重新填入文本，避免重复发送。
				Dictionary<string, object> state = Json.Obj(await Cdp.EvaluateAsync(
					"window.__sagent.submitState(" + Json.Encode(text) + "," + beforeUsers + "," + beforeMessages + ")", 8000));
				bool stillInComposer = state != null && (Json.GetBool(state, "inputMatches", false) || Json.GetBool(state, "inputContains", false));
				if (stillInComposer)
				{
					Log.Dim("首次提交未确认，输入框仍保留完整正文，尝试备用提交方式…");
					if (usedButton)
					{
						await DispatchEnterAsync();
						Log.Dim("备用提交方式: CDP Enter");
					}
					else
					{
						bool clicked = await ClickSendButtonAsync();
						Log.Dim("备用提交方式: " + (clicked ? "CDP 鼠标点击发送按钮" : "未找到可用发送按钮"));
					}
					submitted = await WaitForSubmittedAsync(text, beforeUsers, beforeMessages, 10000, ct);
				}
			}

			if (!submitted)
			{
				string diag = "";
				try { diag = await ReadDiagnosticsAsync(); } catch { }
				throw new Exception("ChatGPT 未确认接收这条消息。输入内容没有被程序清空或覆盖，请检查浏览器中的发送按钮/输入框状态后手动发送或重试。\r\n\r\n" + diag);
			}

			Dictionary<string, object> submittedState = Json.Obj(await Cdp.EvaluateAsync(
				"window.__sagent.submitState(" + Json.Encode(text) + "," + beforeUsers + "," + beforeMessages + ")", 8000));
			bool inputEmpty = Json.GetBool(submittedState, "inputEmpty", false);
			Log.Dim("消息已提交确认 · 输入框" + (inputEmpty ? "已清空" : "仍有内容（消息节点/生成状态已确认）"));

			Stopwatch watch = Stopwatch.StartNew();
			int timeoutMs = Math.Max(30, S.ReplyTimeoutSec) * 1000;
			string last = null;
			long stableMs = 0L;
			bool sawGenerating = false;
			int ticks = 0;
			int lastAssistantCount = beforeAssistants;

			while (watch.ElapsedMilliseconds < timeoutMs)
			{
				ct.ThrowIfCancellationRequested();
				await Task.Delay(700, ct);
				Dictionary<string, object> replyState = Json.Obj(await Cdp.EvaluateAsync(
					"window.__sagent.replyState(" + beforeAssistants + ")", 10000));
				bool hasReply = replyState != null && Json.GetBool(replyState, "has", false);
				string current = replyState == null ? "" : (Json.GetStr(replyState, "text") ?? "");
				int actions = replyState == null ? 0 : Json.GetInt(replyState, "actions", 0);
				int count = replyState == null ? 0 : Json.GetInt(replyState, "messages", 0);
				int assistantCount = replyState == null ? 0 : Json.GetInt(replyState, "assistantCount", 0);
				string assistantSource = replyState == null ? "unknown" : (Json.GetStr(replyState, "assistantSource") ?? "unknown");
				int rawTextLength = replyState == null ? 0 : Json.GetInt(replyState, "rawTextLength", 0);
				bool generating = replyState == null || Json.GetBool(replyState, "generating", true);

				if (replyState != null && Json.GetBool(replyState, "conversationLimit", false))
				{
					throw ConversationLimitedException(Json.GetStr(replyState, "conversationLimitReason"));
				}
				if (replyState != null && Json.GetBool(replyState, "rateLimit", false))
				{
					throw RateLimitedException();
				}

				if (assistantCount > lastAssistantCount) lastAssistantCount = assistantCount;
				if (hasReply && current.Trim().Length > 0)
				{
					if (current == last) stableMs += 700;
					else { last = current; stableMs = 0L; }
					if (generating) sawGenerating = true;

					int fences = 0;
					int fenceIndex = 0;
					while (true)
					{
						int found = current.IndexOf("```", fenceIndex, StringComparison.Ordinal);
						if (found < 0) break;
						fences++;
						fenceIndex = found + 3;
					}
					bool unclosed = (fences % 2) != 0;
					long requiredStable = sawGenerating ? (unclosed ? 9000L : 2200L) : (unclosed ? 12000L : 6500L);

					// 不再依赖页面版本相关的复制/反馈动作栏；只依赖本轮新回复、生成状态和文本稳定性。
					if (!generating && stableMs >= requiredStable)
					{
						return current.Trim();
					}
				}

				ticks++;
				if (ticks % 12 == 0)
				{
					Log.Dim("等待回复: 消息 " + count + " · assistant=" + assistantCount + " · source=" + assistantSource + " · raw=" + rawTextLength + " 字 · 生成中 " + (generating ? "是" : "否") + " · 动作按钮 " + actions + " · 已抓取 " + ((last == null) ? 0 : last.Length) + " 字");
				}
				if (watch.ElapsedMilliseconds > 30000 && last == null && ticks % 8 == 0)
				{
					Dictionary<string, object> diag = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.diag()", 8000));
					string sample = diag == null ? "" : (Json.GetStr(diag, "sample") ?? "");
					if (sample.IndexOf("服务器繁忙", StringComparison.Ordinal) >= 0 || sample.IndexOf("请稍后再试", StringComparison.Ordinal) >= 0)
					{
						throw new Exception("ChatGPT 网页提示繁忙 / 限流，请稍后再试。");
					}
				}
			}

			string extra = "";
			try { extra = await ReadDiagnosticsAsync(); } catch { }
			throw new TimeoutException("消息已提交，但未能可靠抓取本轮 ChatGPT 回复。\r\n已观察到的 assistant 节点数: " + lastAssistantCount + "。\r\n可能原因：ChatGPT 页面 DOM 再次变化、回复区域选择器不匹配、网络中断或仍在生成。\r\n\r\n" + extra);
		}

		public async Task<string> AttachFilesAsync(string[] paths, CancellationToken ct)
		{
			if (Cdp == null)
			{
				throw new Exception("网页引擎还没有连接。");
			}
			if (paths == null || paths.Length == 0)
			{
				throw new Exception("没有选择文件。");
			}
			List<string> files = new List<string>();
			StringBuilder names = new StringBuilder();
			foreach (string text in paths)
			{
				if (!string.IsNullOrEmpty(text) && File.Exists(text))
				{
					files.Add(Path.GetFullPath(text));
					if (names.Length > 0)
					{
						names.Append("、");
					}
					names.Append(Path.GetFileName(text));
				}
			}
			if (files.Count == 0)
			{
				throw new Exception("选中的文件都不存在。");
			}
			int nodeId = await FindFileInputNodeAsync();
			if (nodeId <= 0)
			{
				throw new Exception("页面上没有找到文件上传输入框。请确认已登录 ChatGPT 并停留在对话页。");
			}
			Dictionary<string, object> uploadParams = new Dictionary<string, object>
			{
				{ "files", files },
				{ "nodeId", nodeId }
			};
			await Cdp.SendAsync("DOM.setFileInputFiles", uploadParams, 30000);
			await Task.Delay(1200, ct);
			return "已附加 " + files.Count + " 个文件到 ChatGPT 输入框：" + names;
		}

		private async Task<int> FindFileInputNodeAsync()
		{
			Dictionary<string, object> docParams = new Dictionary<string, object> { { "depth", 1 } };
			Dictionary<string, object> docResult = Json.Obj(Json.Get(await Cdp.SendAsync("DOM.getDocument", docParams, 10000), "result"));
			Dictionary<string, object> root = Json.Obj(Json.Get(docResult, "root"));
			int rootId = Json.GetInt(root, "nodeId", 0);
			if (rootId <= 0)
			{
				return 0;
			}
			Dictionary<string, object> queryParams = new Dictionary<string, object>
			{
				{ "nodeId", rootId },
				{ "selector", "input[type=file]" }
			};
			Dictionary<string, object> queryResult = Json.Obj(Json.Get(await Cdp.SendAsync("DOM.querySelector", queryParams, 10000), "result"));
			return Json.GetInt(queryResult, "nodeId", 0);
		}

		public async Task<string> ReadDiagnosticsAsync()
		{
			if (Cdp == null)
			{
				return "尚未连接。";
			}
			Dictionary<string, object> diag = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.diag()", 12000));
			if (diag == null)
			{
				return "无法读取页面状态。";
			}
			StringBuilder report = new StringBuilder();
			report.AppendLine("页面: " + Json.GetStr(diag, "url"));
			report.AppendLine("标题: " + Json.GetStr(diag, "title"));
			bool hasInput = Json.GetBool(diag, "input", fallback: false);
			report.AppendLine("输入框: " + (hasInput ? ("已找到 (" + Json.GetStr(diag, "inputTag") + " " + Json.GetStr(diag, "placeholder") + ")") : "未找到"));
			bool hasSend = Json.GetBool(diag, "send", fallback: false);
			report.AppendLine("发送按钮: " + (hasSend ? "已找到（优先 CDP 鼠标事件）" : "未找到（会用 CDP 可信 Enter 键兜底）"));
			List<object> buttons = Json.List(Json.Get(diag, "buttons"));
			if (buttons != null && buttons.Count > 0)
			{
				StringBuilder joined = new StringBuilder();
				for (int i = 0; i < buttons.Count; i++)
				{
					if (i > 0)
					{
						joined.Append(" ; ");
					}
					joined.Append(buttons[i]);
				}
				string buttonList = joined.ToString();
				if (buttonList.Length > 400)
				{
					buttonList = buttonList.Substring(0, 400) + "…";
				}
				report.AppendLine("按钮候选: " + buttonList);
			}
			report.AppendLine("用户消息节点: " + Json.GetInt(diag, "userMessages", 0) + " 个");
			report.AppendLine("助手消息节点: " + Json.GetInt(diag, "assistantMessages", Json.GetInt(diag, "replies", 0)) + " 个");
			report.AppendLine("助手节点识别来源: " + (Json.GetStr(diag, "assistantSource") ?? "unknown"));
			report.AppendLine("DOM role 计数: assistant=" + Json.GetInt(diag, "roleAssistantRaw", 0) + " · user=" + Json.GetInt(diag, "roleUserRaw", 0));
			report.AppendLine("候选节点: turn=" + Json.GetInt(diag, "turnCandidates", 0) + " · markdown=" + Json.GetInt(diag, "markdownCandidates", 0) + " · main=" + (Json.GetBool(diag, "mainFound", false) ? "有" : "无"));
			report.AppendLine("消息节点总数: " + Json.GetInt(diag, "messages", 0) + " 个");
			List<object> assistantSamples = Json.List(Json.Get(diag, "assistantSamples"));
			if (assistantSamples != null && assistantSamples.Count > 0)
			{
				report.AppendLine("助手节点样本: " + string.Join(" | ", assistantSamples.ToArray()));
			}
			report.AppendLine("输入字符数: " + Json.GetInt(diag, "inputLength", 0));
			string mainTail = Json.GetStr(diag, "mainTextTail") ?? "";
			if (mainTail.Length > 700) mainTail = mainTail.Substring(mainTail.Length - 700);
			if (!string.IsNullOrWhiteSpace(mainTail)) report.AppendLine("主聊天区域末尾: " + mainTail);
			List<object> classes = Json.List(Json.Get(diag, "classes"));
			if (classes != null && classes.Count > 0)
			{
				StringBuilder joinedClasses = new StringBuilder();
				for (int j = 0; j < classes.Count; j++)
				{
					if (j > 0)
					{
						joinedClasses.Append(" · ");
					}
					joinedClasses.Append(classes[j]);
				}
				string classList = joinedClasses.ToString();
				if (classList.Length > 500)
				{
					classList = classList.Substring(0, 500) + "…";
				}
				report.AppendLine("相关类名: " + classList);
			}
			report.AppendLine("正在生成: " + (Json.GetBool(diag, "generating", fallback: false) ? "是" : "否"));
			Dictionary<string, object> limit = Json.Obj(Json.Get(diag, "conversationLimit"));
			report.AppendLine("当前对话长度限制: " + (limit != null && Json.GetBool(limit, "detected", false) ? ("已检测到：" + Json.GetStr(limit, "reason")) : "未检测到"));
			Dictionary<string, object> newChat = Json.Obj(Json.Get(diag, "newChat"));
			report.AppendLine("新建聊天按钮: " + (newChat != null && Json.GetBool(newChat, "found", false) ? ("已找到（" + Json.GetStr(newChat, "label") + "）") : "未找到"));
			bool login = Json.GetBool(diag, "login", fallback: false) || LooksLikeLoginUrl(Json.GetStr(diag, "url"));
			report.AppendLine("登录状态: " + (login ? "检测到登录表单，请先登录" : "看起来已登录"));
			return report.ToString().TrimEnd();
		}

		private static RateLimitException RateLimitedException()
		{
			return new RateLimitException("ChatGPT 提示「消息发送过于频繁，请稍后重试」。\r\n这是网页版的账号级限流，不是程序故障。\r\n建议等 10–30 分钟再试；期间反复发送可能延长限制时间。");
		}

		private static ConversationLimitException ConversationLimitedException(string reason)
		{
			string detail = string.IsNullOrWhiteSpace(reason) ? "ChatGPT 明确提示当前对话已达到长度限制。" : reason.Trim();
			return new ConversationLimitException("检测到当前 ChatGPT 对话长度已达到上限。\r\n" + detail);
		}

		private async Task<int> SetInputAsync(string text)
		{
			string body = text ?? "";
			await ClearInputAsync();

			// 偶发的 React/contenteditable 状态残留会导致 Input.insertText 在旧文本前后追加。
			// 只允许在重新清空并确认为空后重试一次，绝不把不匹配的内容提交到 ChatGPT。
			for (int attempt = 0; attempt < 2; attempt++)
			{
				Dictionary<string, object> insert = new Dictionary<string, object>();
				insert["text"] = body;
				await Cdp.SendAsync("Input.insertText", insert, 30000);
				if (await WaitForInputMatchAsync(body, 3000))
				{
					return body.Length;
				}

				Dictionary<string, object> compare = await ReadInputCompareAsync(body);
				string detail = FormatInputCompare(compare, body.Length);
				if (attempt == 0)
				{
					Log.Info("输入框内容与待发送文本不一致（" + detail + "），正在清空后重试一次；本次不会发送。");
					await ClearInputAsync();
					continue;
				}
				throw new Exception("通过 CDP 输入后，页面输入框内容仍与待发送文本不一致。" + detail + "。消息未发送，输入框内容已保留供检查。");
			}
			throw new Exception("无法写入 ChatGPT 输入框：未知输入状态。");
		}

		/// <summary>
		/// 清空当前 ChatGPT composer。先聚焦并通过 DOM Range 选中正文，再发送 Backspace；
		/// 只有首选方式失败时才回退 Ctrl+A/Backspace。必须回读确认为空，才允许插入新消息。
		/// </summary>
		private async Task ClearInputAsync()
		{
			Dictionary<string, object> prepared = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.prepareInput()", 10000));
			if (prepared == null || !Json.GetBool(prepared, "ok", false) || !Json.GetBool(prepared, "active", false))
			{
				throw new Exception("无法聚焦并选中 ChatGPT 输入框，已取消写入，避免误删网页其他内容。");
			}

			// 优先删除 helper 选中的编辑器正文，不触碰 composer 外的附件卡片。
			await DispatchKeyEventAsync("rawKeyDown", "Backspace", "Backspace", 8, 0);
			await DispatchKeyEventAsync("keyUp", "Backspace", "Backspace", 8, 0);
			if (await WaitForInputEmptyAsync(1800)) return;

			// 部分 contenteditable 不接受 Range 选择的删除键，才回退到 Ctrl+A。
			prepared = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.prepareInput()", 8000));
			if (prepared != null && Json.GetBool(prepared, "ok", false) && Json.GetBool(prepared, "active", false))
			{
				await DispatchSelectAllAsync();
				await DispatchKeyEventAsync("rawKeyDown", "Backspace", "Backspace", 8, 0);
				await DispatchKeyEventAsync("keyUp", "Backspace", "Backspace", 8, 0);
				if (await WaitForInputEmptyAsync(1200)) return;
			}

			Dictionary<string, object> state = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.inputState()", 8000));
			int remaining = Json.GetInt(state, "length", 0);
			throw new Exception("无法可靠清空 ChatGPT 输入框（仍有 " + remaining + " 个字符）。为防止把新消息拼接到旧文本，已取消发送。请在浏览器中手动清空输入框后重试。");
		}

		private async Task DispatchSelectAllAsync()
		{
			// CDP modifiers: 2 = Ctrl。显式按下/释放 Ctrl，确保 contenteditable 收到可信快捷键。
			await DispatchKeyEventAsync("rawKeyDown", "Control", "ControlLeft", 17, 0);
			await DispatchKeyEventAsync("rawKeyDown", "a", "KeyA", 65, 2);
			await DispatchKeyEventAsync("keyUp", "a", "KeyA", 65, 2);
			await DispatchKeyEventAsync("keyUp", "Control", "ControlLeft", 17, 0);
		}

		private async Task DispatchKeyEventAsync(string type, string key, string code, int virtualKeyCode, int modifiers)
		{
			Dictionary<string, object> parameters = new Dictionary<string, object>();
			parameters["type"] = type;
			parameters["key"] = key;
			parameters["code"] = code;
			parameters["windowsVirtualKeyCode"] = virtualKeyCode;
			parameters["nativeVirtualKeyCode"] = virtualKeyCode;
			if (modifiers != 0) parameters["modifiers"] = modifiers;
			await Cdp.SendAsync("Input.dispatchKeyEvent", parameters, 8000);
		}

		private async Task<bool> WaitForInputEmptyAsync(int timeoutMs)
		{
			Stopwatch watch = Stopwatch.StartNew();
			while (watch.ElapsedMilliseconds < timeoutMs)
			{
				object empty = await Cdp.EvaluateAsync("window.__sagent.inputEmpty()", 5000);
				if (empty is bool && (bool)empty) return true;
				await Task.Delay(100);
			}
			return false;
		}

		private async Task<bool> WaitForInputMatchAsync(string text, int timeoutMs)
		{
			Stopwatch watch = Stopwatch.StartNew();
			while (watch.ElapsedMilliseconds < timeoutMs)
			{
				object matches = await Cdp.EvaluateAsync("window.__sagent.inputMatches(" + Json.Encode(text ?? "") + ")", 8000);
				if (matches is bool && (bool)matches) return true;
				await Task.Delay(100);
			}
			return false;
		}

		private async Task<Dictionary<string, object>> ReadInputCompareAsync(string text)
		{
			return Json.Obj(await Cdp.EvaluateAsync("window.__sagent.inputCompare(" + Json.Encode(text ?? "") + ")", 8000));
		}

		private static string FormatInputCompare(Dictionary<string, object> compare, int expectedLength)
		{
			if (compare == null) return "预期 " + expectedLength + " 字符，无法读取实际输入框状态";
			int actual = Json.GetInt(compare, "actualLength", 0);
			int prefix = Json.GetInt(compare, "extraPrefixLength", 0);
			int suffix = Json.GetInt(compare, "extraSuffixLength", 0);
			int commonPrefix = Json.GetInt(compare, "commonPrefix", 0);
			int commonSuffix = Json.GetInt(compare, "commonSuffix", 0);
			bool contains = Json.GetBool(compare, "containsExpected", false);
			return "预期 " + expectedLength + " 字符，实际 " + actual + " 字符，差值 " + (actual - expectedLength) +
				"；完整正文" + (contains ? "被输入框包含" : "未完整匹配") +
				"；额外前缀 " + prefix + "，额外后缀 " + suffix +
				"；共同前缀 " + commonPrefix + "，共同后缀 " + commonSuffix;
		}

		private async Task<bool> WaitForSubmittedAsync(string text, int beforeUsers, int beforeMessages, int timeoutMs, CancellationToken ct)
		{
			Stopwatch watch = Stopwatch.StartNew();
			int consecutiveEmpty = 0;
			while (watch.ElapsedMilliseconds < timeoutMs)
			{
				ct.ThrowIfCancellationRequested();
				await Task.Delay(350, ct);
				try
				{
					Dictionary<string, object> state = Json.Obj(await Cdp.EvaluateAsync(
						"window.__sagent.submitState(" + Json.Encode(text) + "," + beforeUsers + "," + beforeMessages + ")", 8000));
					if (state == null) continue;
					if (Json.GetBool(state, "conversationLimit", false)) throw ConversationLimitedException(Json.GetStr(state, "conversationLimitReason"));
					if (Json.GetBool(state, "rateLimit", false)) throw RateLimitedException();
					int users = Json.GetInt(state, "userMessages", 0);
					int messages = Json.GetInt(state, "messages", 0);
					bool submitted = Json.GetBool(state, "submitted", false);
					bool generating = Json.GetBool(state, "generating", false);
					bool inputFound = Json.GetBool(state, "inputFound", false);
					bool inputEmpty = Json.GetBool(state, "inputEmpty", false);
					if (submitted || users > beforeUsers || messages > beforeMessages || generating) return true;
					// 某些页面版本没有消息 role 属性，发送成功后只表现为 composer 清空。
					// 要求连续两次确认，避免输入框瞬时丢失/重新挂载导致误判。
					if (inputFound && inputEmpty) consecutiveEmpty++;
					else consecutiveEmpty = 0;
					if (consecutiveEmpty >= 2) return true;
				}
				catch (RateLimitException) { throw; }
				catch (ConversationLimitException) { throw; }
				catch { }
			}
			return false;
		}

		private async Task<bool> ClickSendButtonAsync()
		{
			Dictionary<string, object> point = Json.Obj(await Cdp.EvaluateAsync("window.__sagent.sendPoint()", 8000));
			if (point == null || !Json.GetBool(point, "found", false) || Json.GetBool(point, "disabled", false)) return false;
			double x = Convert.ToDouble(Json.Get(point, "x"));
			double y = Convert.ToDouble(Json.Get(point, "y"));
			if (x <= 0.0 || y <= 0.0) return false;

			Dictionary<string, object> move = new Dictionary<string, object>();
			move["type"] = "mouseMoved"; move["x"] = x; move["y"] = y;
			await Cdp.SendAsync("Input.dispatchMouseEvent", move, 8000);
			Dictionary<string, object> down = new Dictionary<string, object>();
			down["type"] = "mousePressed"; down["x"] = x; down["y"] = y; down["button"] = "left"; down["clickCount"] = 1;
			await Cdp.SendAsync("Input.dispatchMouseEvent", down, 8000);
			Dictionary<string, object> up = new Dictionary<string, object>();
			up["type"] = "mouseReleased"; up["x"] = x; up["y"] = y; up["button"] = "left"; up["clickCount"] = 1;
			await Cdp.SendAsync("Input.dispatchMouseEvent", up, 8000);
			return true;
		}

		private async Task DispatchEnterAsync()
		{
			Dictionary<string, object> keyDownParams = new Dictionary<string, object>
			{
				{ "type", "rawKeyDown" },
				{ "key", "Enter" },
				{ "code", "Enter" },
				{ "windowsVirtualKeyCode", 13 },
				{ "nativeVirtualKeyCode", 13 }
			};
			await Cdp.SendAsync("Input.dispatchKeyEvent", keyDownParams, 8000);
			Dictionary<string, object> keyUpParams = new Dictionary<string, object>
			{
				{ "type", "keyUp" },
				{ "key", "Enter" },
				{ "code", "Enter" },
				{ "windowsVirtualKeyCode", 13 },
				{ "nativeVirtualKeyCode", 13 }
			};
			await Cdp.SendAsync("Input.dispatchKeyEvent", keyUpParams, 8000);
		}

		private string BuildHelper()
		{
			Dictionary<string, object> selectors = new Dictionary<string, object>();
			selectors["input"] = S.Sel.Input;
			selectors["send"] = S.Sel.Send;
			selectors["reply"] = S.Sel.Reply;
			selectors["generating"] = S.Sel.Generating;
			using (Stream stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("sagent_helper.js"))
			{
				if (stream == null) throw new FileNotFoundException("缺少内嵌资源 sagent_helper.js。请重新运行 build.ps1 构建完整版本。");
				using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
				{
					string script = reader.ReadToEnd();
					if (script.IndexOf("__CFG__", StringComparison.Ordinal) < 0)
						throw new InvalidDataException("sagent_helper.js 缺少 __CFG__ 配置占位符。");
					return script.Replace("__CFG__", Json.Encode(selectors));
				}
			}
		}

		public void Dispose()
		{
			try
			{
				if (Cdp != null)
				{
					Cdp.Dispose();
				}
			}
			catch
			{
			}
			try
			{
				if (Launcher != null)
				{
					Launcher.Dispose();
				}
			}
			catch
			{
			}
			Cdp = null;
			Launcher = null;
		}
	}

	/// <summary>网页版限流的专用异常，用于和普通错误区分（只有它会被自动等待重发）。</summary>
	internal sealed class RateLimitException : Exception
	{
		public RateLimitException(string message)
			: base(message)
		{
		}
	}

	/// <summary>单个对话长度上限；与账号额度/请求频率限流严格区分。</summary>
	internal sealed class ConversationLimitException : Exception
	{
		public ConversationLimitException(string message) : base(message) { }
	}
}
