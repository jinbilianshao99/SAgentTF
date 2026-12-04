using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Text;
using EAgentX.Util;

namespace EAgentX.Core
{
	/// <summary>
	/// 提示词拼装。测试版内置系统提示词直接采用开源 EAgent 的原文
	/// （assets\eagent_prompt.txt，编译时嵌入 exe），只做三处运行期替换：
	/// 工作目录、临时目录、技能目录。工具协议也按 EAgent 的
	/// powershell_tool / agent_getjpg / agent_getfile / agent_mouse_simulate /
	/// agent_keyboard_simulate 标记解析。
	/// 设置里填了自定义提示词时，内置内容整体被替换（BuiltIn 仍返回原文，供设置窗口预填）。
	/// </summary>
	public static class PromptBuilder
	{
		private const string ResourceName = "eagent_prompt.txt";
		private const string TfPromptResourceName = "tf_prompt.txt";
		private const string TfPromptMarker = "SAGENTTF_TF_1_5_1_M3_1";

		private static readonly object CacheGate = new object();
		private static string CachedTfPrompt;

		private const string PersonaResource = "prompt_personas.txt";

		private static string[] PersonaVariants;
		private static int PersonaIndex = -1;
		private static readonly object PersonaGate = new object();


		private static string CachedTemplate;

		// 这四行是「本机信息」，自定义提示词里出现时按当前机器刷新
		private const string PrefixOs = "- 操作系统: ";
		private const string PrefixTime = "- 当前时间: ";
		private const string PrefixDir = "- 工作目录: ";
		private const string PrefixDirCn = "- 工作目录：";
		private const string PrefixTemp = "- 临时目录: ";
		private const string PrefixTempCn = "- 临时目录：";
		private const string PrefixUser = "- 用户身份: ";

		private const string HostRulesMarker = "## SAgentTF 宿主执行约束（强制）";
		private const string ToolBridgeMarker = "## SAgentTF 文本协议桥接（必须理解）";
		private const string ToolMarkerProtocolMarker = "SAGENTTF_TOOLBLOCK_BOUNDARY_M14";

		// ChatGPT 网页版没有把本机工具注册成 ChatGPT 原生 function/tool。
		// SAgentTF 是通过解析 assistant 普通文本中的 fenced code block 来执行工具，
		// 必须向模型说清楚这一点，否则模型容易把“没有原生工具面板”误判为“没有宿主工具”。
		private const string ToolBridgeRules =
			"\r\n\r\n" + ToolBridgeMarker + "\r\n" +
			ToolMarkerProtocolMarker + "\r\n" +
			"- 重要机制：SAgentTF 的本机工具不是 ChatGPT 内置 Function Calling，也不会显示在 ChatGPT 的工具按钮/工具面板里。不要等待原生工具连接，不要因为看不到 ChatGPT 工具按钮就说‘当前会话没有本机工具’。\r\n" +
			"- SAgentTF 桌面宿主会读取你发出的普通 assistant 回复，并解析其中指定语言的 Markdown 代码围栏。你只需按下面的文本协议输出代码块；宿主收到后会实际执行并把结果作为下一条用户消息回传。代码块就是工具调用，不需要另行调用 ChatGPT 原生工具。\r\n" +
			"- 需要创建/修改本机文件：直接输出一个 ```tf_write 代码块；先输出头标记 # tf_write_调用工具_识别头_本行注释一定要完全保留，下一行写 path=\"工作目录内的绝对路径\" mode=overwrite，随后写完整文件内容，最后输出尾标记 # tf_write_调用工具_识别尾_本行注释一定要完全保留。不要省略标记。\r\n" +
			"- 需要读取目录、检查文件、构建或测试：输出一个 ```powershell_tool 代码块，按工具章节保留识别头尾注释。不要用普通 ```powershell 代码块代替宿主可识别格式。\r\n" +
			"- 一条回复只输出一个可执行代码块。宿主执行完成后会回传真实结果；你再根据结果继续下一步。没有收到回执前，不得声称已经执行。\r\n" +
			"- 禁止输出‘SAgentTF 工具未开放/未连接/当前会话无法调用 tf_write’等错误声明；正确做法是输出宿主协议代码块。只有宿主明确回传工具不可用错误时，才报告真实阻塞。\r\n";

		private const string HostRules =
			"\r\n\r\n" + HostRulesMarker + "\r\n" +
			"- 这是本机 Agent：本机文件操作优先：本机文件的读取、创建、修改和验证必须通过 SAgentTF 工具完成；不得用 ChatGPT 侧的附件、sandbox:/ 下载链接、代码沙盒路径或‘已替你改好’来替代本机操作。\r\n" +
			"- 创建文件或输出完整文件必须使用单个 ```tf_write 代码块；先写头标记 # tf_write_调用工具_识别头_本行注释一定要完全保留，下一行必须是 path=\"绝对路径\" mode=overwrite，后面是完整文件内容，最后写尾标记 # tf_write_调用工具_识别尾_本行注释一定要完全保留。客户端会剥离标记。只有明确追加才用 mode=append。\r\n" +
			"- 每条回复最多一个可执行工具块；一个 tf_write 块只写一个文件；不得混用 PowerShell 写文件命令与 tf_write。\r\n" +
			"- 读取、构建、测试和非文件修改命令使用单个 ```powershell_tool 代码块；本机项目文件不得使用 Set-Content、Add-Content、Out-File 或 .NET 文件写入 API 修改。\r\n" +
			"- 不得省略源码、用省略号代替内容、输出差异却要求覆盖文件，也不得在收到宿主成功回执前宣称写入成功。\r\n" +
			"- 先检查实际回执；失败、超时、路径/模式缺失或校验不符时停止后续步骤并修复本步。完成后在代码块外独立输出 [TASK_DONE]；缺少关键输入时独立输出 [NEED_INPUT]。\r\n";

		public static string System(Settings s)
		{
			if (s != null && !string.IsNullOrEmpty(s.SystemPrompt))
			{
				string custom = RefreshRuntimeLines(s.SystemPrompt, s);
				if (custom.IndexOf(HostRulesMarker, StringComparison.OrdinalIgnoreCase) < 0)
					custom += HostRules;
				// 旧版自定义提示词可能已经有桥接章节，但没有 M1.4 的工具边界标记格式。
				// 使用独立版本标记，确保升级后会补入新协议，不因旧章节标题相同而漏更新。
				if (custom.IndexOf(ToolMarkerProtocolMarker, StringComparison.OrdinalIgnoreCase) < 0)
					custom += ToolBridgeRules;
				if (custom.IndexOf(TfPromptMarker, StringComparison.OrdinalIgnoreCase) < 0)
					custom += LoadTfPrompt();
				return custom;
			}
			return BuiltIn(s);
		}

		/// <summary>内置系统提示词原文（EAgent 提示词 + 当前机器的目录替换）。</summary>
		public static string BuiltIn(Settings s)
		{
			string template = LoadEAgentPrompt();
			string workDir = WorkDir(s);
			string tempDir = Path.Combine(workDir, ".eagentx");
			string skillsDir = Path.Combine(tempDir, "skills");
			string prompt = template
				.Replace("{{PERSONA}}", CurrentPersona())
				.Replace("{{SKILLS_DIR}}", skillsDir)
				.Replace("{{TEMP_WORKDIR}}", tempDir)
				.Replace("{{WORKDIR}}", workDir);
			if (s != null && !s.EnableTools)
			{
				prompt = WithoutTools(prompt);
			}
			return prompt + LoadTfPrompt();
		}

		/// <summary>关闭 4 个扩展工具时，把 EAgent 提示词里的工具 2–5 段落去掉，避免模型调用被宿主拒绝。</summary>
		private static string WithoutTools(string prompt)
		{
			int start = prompt.IndexOf("## 5. 工具 2：截图", StringComparison.Ordinal);
			int end = prompt.IndexOf("## 9. 任务执行流程", StringComparison.Ordinal);
			if (start < 0 || end <= start)
			{
				return prompt;
			}
			return prompt.Substring(0, start) +
				"（本客户端已在设置里关闭截图 / 上传 / 鼠标 / 键盘工具，只能使用 PowerShell 或 tf_write。）\r\n\r\n" +
				prompt.Substring(end);
		}

		private static string LoadTfPrompt()
		{
			string cached = CachedTfPrompt;
			if (cached != null) return cached;
			lock (CacheGate)
			{
				if (CachedTfPrompt != null) return CachedTfPrompt;
				try
				{
					using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(TfPromptResourceName))
					{
						if (stream != null)
						{
							using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
								CachedTfPrompt = reader.ReadToEnd();
						}
					}
				}
				catch { CachedTfPrompt = null; }
				if (string.IsNullOrWhiteSpace(CachedTfPrompt))
					CachedTfPrompt = "\r\n\r\n## tf 1.5.1 文件工具补充规范\r\n" + TfPromptMarker + "\r\n" +
						"本机文件必须通过内嵌 tf 1.5.1 操作；检查退出码和写入回执。不要猜测 GBK 编码；默认 UTF-8。大文件按需读取指定范围，避免整文件回显。\r\n";
				return CachedTfPrompt;
			}
		}

		/// <summary>加载十套口语化人设变体（内嵌资源）。</summary>
		private static string[] LoadPersonas()
		{
			string[] cached = PersonaVariants;
			if (cached != null) return cached;
			lock (PersonaGate)
			{
				if (PersonaVariants != null) return PersonaVariants;
				System.Collections.Generic.List<string> list = new System.Collections.Generic.List<string>();
				try
				{
					using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PersonaResource))
					{
						if (stream != null)
						{
							using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
							{
								string all = reader.ReadToEnd();
								string[] chunks = all.Split(new string[] { "===== PERSONA =====" }, StringSplitOptions.RemoveEmptyEntries);
								for (int i = 0; i < chunks.Length; i++)
								{
									string t = chunks[i].Trim();
									if (t.Length > 0) list.Add(t);
								}
							}
						}
					}
				}
				catch { }
				if (list.Count == 0) list.Add("咱俩搭伙干活，直接上手，别客套。");
				PersonaVariants = list.ToArray();
				return PersonaVariants;
			}
		}

		/// <summary>每个会话开始时随机抽一套；同一会话内固定不变。</summary>
		public static void PickPersonaForSession()
		{
			string[] variants = LoadPersonas();
			// 用 Guid 哈希做种子：避免短时间内多次调用撞到相同 TickCount 种子
			int seed = Guid.NewGuid().GetHashCode();
			lock (PersonaGate)
			{
				PersonaIndex = new Random(seed).Next(variants.Length);
			}
		}

		private static string CurrentPersona()
		{
			string[] variants = LoadPersonas();
			int idx;
			lock (PersonaGate) { idx = PersonaIndex; }
			if (idx < 0 || idx >= variants.Length)
			{
				PickPersonaForSession();
				lock (PersonaGate) { idx = PersonaIndex; }
			}
			return variants[idx];
		}

		private static string LoadEAgentPrompt()
		{
			string cached = CachedTemplate;
			if (cached != null)
			{
				return cached;
			}
			lock (CacheGate)
			{
				if (CachedTemplate != null)
				{
					return CachedTemplate;
				}
				try
				{
					using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
					{
						if (stream != null)
						{
							using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
							{
								CachedTemplate = reader.ReadToEnd();
							}
						}
					}
				}
				catch
				{
					CachedTemplate = null;
				}
				if (string.IsNullOrEmpty(CachedTemplate))
				{
					CachedTemplate = Fallback;
				}
				return CachedTemplate;
			}
		}

		/// <summary>资源缺失时的兜底：保留 EAgent 的 5 个工具标记，不让主流程崩掉。</summary>
		private const string Fallback =
			"# SAgentTF 默认约束\r\n" +
			"- 工作目录：{{WORKDIR}}\r\n- 临时目录：{{TEMP_WORKDIR}}\r\n- 技能库：{{SKILLS_DIR}}\r\n" +
			"- 你不能直接访问本机磁盘；所有本机操作必须通过 SAgentTF 工具。\r\n" +
			"- 本机文件创建和修改必须使用 tf_write；完整文件使用 mode=overwrite，明确追加才使用 mode=append。\r\n" +
			"- 每条回复最多一个可执行块；每个 tf_write 块只写一个文件；必须保留 tf_write 头尾识别标记，头标记之后第一条有效行写 path=绝对路径 和 mode=...。\r\n" +
			"- 禁止用下载链接、sandbox:/、附件或声称已经修改文件来替代本机 tf_write。\r\n" +
			"- 不得省略完整源码或在没有宿主成功回执时宣称完成。完成后在代码块外独立输出 [TASK_DONE]；缺少关键输入时独立输出 [NEED_INPUT]。\r\n\r\n" +
			"** 工具1：PowerShell **\r\n" +
			"- 每轮一个 powershell_tool 块，建议不超过 3500 字符；用于只读检查、构建、测试和非文件写入操作。\r\n" +
			"** 工具2：截图 **\r\n```agent_getjpg\r\nagent_getjpg_1_star(屏幕)_1_getjpg_end\r\n```\r\n" +
			"** 工具3：上传 **\r\n```agent_getfile\r\nagent_getfile_head('D:\\1.jpg')agent_getfile_end\r\n```\r\n" +
			"** 工具4：鼠标 **\r\n```agent_mouse_simulate\r\nagent_mouse_simulate_1_start(200)_agent_mouse_simulate_1_end\r\nagent_mouse_simulate_2_start(300)_agent_mouse_simulate_2_end\r\nagent_mouse_simulate_3_start(0)_agent_mouse_simulate_3_end\r\n```\r\n" +
			"** 工具5：键盘 **\r\n```agent_keyboard_simulate\r\nagent_keyboard_simulate_1_start(91)_agent_keyboard_simulate_1_end\r\nagent_keyboard_simulate_2_start(82)_agent_keyboard_simulate_2_end\r\n```\r\n" +
			"## SAgentTF 宿主执行约束（强制）\r\n" +
			"本机文件必须用 ```tf_write；不得生成下载链接替代本机写入；每轮最多一个可执行块；文件内容必须完整；收到成功回执和验证后才能输出 [TASK_DONE]。\r\n" +
			"## SAgentTF 文本协议桥接（必须理解）\r\n" +
			"SAgentTF 工具不是 ChatGPT 原生 Function Calling；宿主会解析你的普通回复中的 ```tf_write / ```powershell_tool 代码块并执行。不要声称工具未开放或要求用户切换会话；直接输出可解析代码块即可。\r\n";


		/// <summary>
		/// 把提示词里的本机信息替换为当前值。内置提示词走 BuildIn 的占位符替换；
		/// 自定义提示词（包括用户从内置提示词复制出来的 EAgent 原文）走这里。
		/// </summary>
		internal static string RefreshRuntimeLines(string prompt, Settings s)
		{
			if (string.IsNullOrEmpty(prompt))
			{
				return prompt;
			}
			string osLine = BuildOsLine();
			string timeLine = BuildTimeLine();
			string userLine = BuildUserLine();
			string workDir = WorkDir(s);
			string tempDir = Path.Combine(workDir, ".eagentx");
			string skillsDir = Path.Combine(tempDir, "skills");
			string[] lines = prompt.Replace("\r\n", "\n").Split('\n');
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i];
				if (line.StartsWith(PrefixOs, StringComparison.Ordinal))
				{
					lines[i] = osLine;
				}
				else if (line.StartsWith(PrefixTime, StringComparison.Ordinal))
				{
					lines[i] = timeLine;
				}
				else if (line.StartsWith(PrefixDirCn, StringComparison.Ordinal))
				{
					lines[i] = PrefixDirCn + workDir + " 默认只在此目录内读取和修改项目；访问目录外路径时先说明原因并按宿主审批流程执行。";
				}
				else if (line.StartsWith(PrefixDir, StringComparison.Ordinal))
				{
					lines[i] = PrefixDir + workDir;
				}
				else if (line.StartsWith(PrefixTempCn, StringComparison.Ordinal))
				{
					lines[i] = PrefixTempCn + tempDir + " 这是Agent缓存目录，用户一般用不到，这里面的所有东西会随时删除。";
				}
				else if (line.StartsWith(PrefixTemp, StringComparison.Ordinal))
				{
					lines[i] = PrefixTemp + tempDir;
				}
				else if (line.StartsWith(PrefixUser, StringComparison.Ordinal))
				{
					lines[i] = userLine;
				}
				else if (line.StartsWith("- 技能库: ", StringComparison.Ordinal))
				{
					lines[i] = "- 技能库: " + skillsDir + "（每个技能目录里的 SKILL.md 说明用途；能用就用，先读 SKILL.md）";
				}
				else if (line.StartsWith("- skill：", StringComparison.Ordinal))
				{
					lines[i] = "- skill：" + skillsDir + "（已解压，直接读各技能目录里的 SKILL.md）";
				}
			}
			return string.Join("\r\n", lines);
		}

		private static string WorkDir(Settings s)
		{
			return (s == null || string.IsNullOrEmpty(s.WorkDir)) ? Environment.CurrentDirectory : s.WorkDir;
		}

		private static string BuildOsLine()
		{
			return PrefixOs + Environment.OSVersion.VersionString + " (" + (Environment.Is64BitOperatingSystem ? "64 位" : "32 位") + ")";
		}

		private static string BuildTimeLine()
		{
			return PrefixTime + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
		}

		private static string BuildUserLine()
		{
			return PrefixUser + Environment.UserName;
		}

		/// <summary>一轮任务的第一条消息：系统设定 + 用户任务。</summary>
		public static string FirstTask(Settings s, string task)
		{
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("==================== 系统设定 ====================");
			sb.AppendLine(System(s));
			sb.AppendLine("==================== 用户任务 ====================");
			sb.AppendLine(task);
			sb.AppendLine();
			sb.AppendLine("执行要求：先用不超过 3 行说明理解和第一步，然后在同一条回复中立即给出一个完整工具块，不要等待用户确认；仅在缺少会改变执行结果的必要信息时提问并以独立一行 [NEED_INPUT] 结束。");
			sb.AppendLine("本地文件操作优先用 tf_write。代码块中必须依次包含头标记 # tf_write_调用工具_识别头_本行注释一定要完全保留、path=绝对路径 mode=overwrite/append、完整文件正文、尾标记 # tf_write_调用工具_识别尾_本行注释一定要完全保留；标记由客户端剥离，不会写入文件。完整文件使用 overwrite。禁止用 sandbox:/、下载链接或声称已修改文件来替代本机写入。");
			sb.AppendLine("每轮最多一个可执行工具块；不要同时输出 PowerShell 与 tf_write。执行结果以宿主返回为准，未看到成功回执和必要验证前，不得宣称完成。完成后才输出独立一行 [TASK_DONE] 并总结。");
			sb.AppendLine(ToolBridgeDirective(s));
			return sb.ToString();
		}

		/// <summary>API 引擎已用 system role 注入提示词，首轮只发送任务，避免重复传输系统提示词。</summary>
		public static string FirstApiTask(string task)
		{
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("【用户任务】");
			sb.AppendLine(task);
			sb.AppendLine();
			sb.AppendLine("遵守 system 提示词中的 SAgentTF 工具协议：本机文件使用 tf_write，不得用下载链接或声称已修改文件替代本机操作；每轮最多一个可执行工具块；未获得执行成功回执不得宣称完成。必要信息缺失时以独立一行 [NEED_INPUT] 结束，完成时以独立一行 [TASK_DONE] 结束。");
			sb.AppendLine(ToolBridgeDirective(null));
			return sb.ToString();
		}

		/// <summary>
		/// 简短、放在当前任务消息末尾的协议提醒。网页模式的 system prompt 是作为首轮文本
		/// 发送的，因此将最关键的“文本代码块就是宿主工具调用”规则再放在任务末尾提高遵循率。
		/// </summary>
		private static string ToolBridgeDirective(Settings s)
		{
			string workDir = (s == null) ? "系统提示词中给出的工作目录" : WorkDir(s);
			return "\r\n【本轮实际执行方式（优先级最高）】\r\n" +
				"你不需要 ChatGPT 原生工具/function calling。SAgentTF 桌面程序会解析你普通回复中的代码围栏并执行：```tf_write 是本机文件写入调用，```powershell_tool 是本机命令调用。不要回答‘当前会话没有向我开放本机工具’或让用户切换会话。\r\n" +
				"当前工作目录：" + workDir + "。内嵌文件工具版本固定为 tf 1.5.1；命令细节以系统提示词末尾的 SAGENTTF_TF_1_5_1_M3_1 规范为准。用户要求本机创建/修改文件时，直接输出一个完整 ```tf_write 块：第一行头标记 # tf_write_调用工具_识别头_本行注释一定要完全保留，第二行 path=\"绝对路径\" mode=overwrite，随后是完整文件正文，最后一行尾标记 # tf_write_调用工具_识别尾_本行注释一定要完全保留；本轮只输出一个可执行块。\r\n" +
				"宿主执行后会把成功/失败回执发回给你。现在直接执行用户任务，不要只给计划、下载链接或免责声明。";
		}

		/// <summary>
		/// 单个 ChatGPT 对话达到长度上限后，在已点击并确认新会话为空的前提下续接任务。
		/// 只携带有界本地记录；强调对已完成副作用先核实、不盲目重放。
		/// </summary>
		public static string ConversationLimitContinuation(Settings settings, string originalTask, string transcriptTail, string pendingOutbound, string reason)
		{
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("【SAgentTF 跨会话任务续接】");
			sb.AppendLine(System(settings));
			sb.AppendLine("【会话切换原因】当前单个 ChatGPT 对话达到长度上限。宿主已经点击页面「新建聊天」按钮，并验证新对话的消息列表为空、输入框可用；这不是账号额度或请求频率限流。");
			if (!string.IsNullOrWhiteSpace(reason)) sb.AppendLine("页面提示摘录：" + reason.Trim());
			sb.AppendLine();
			sb.AppendLine("【用户原始任务（最高优先级，继续完成它）】");
			sb.AppendLine(originalTask ?? "");
			sb.AppendLine();
			sb.AppendLine("【本地会话记录最近片段（来自宿主本地 transcript，不是模型记忆）】");
			sb.AppendLine(string.IsNullOrWhiteSpace(transcriptTail) ? "（没有可用记录）" : transcriptTail);
			string pending = (pendingOutbound ?? "").Trim();
			if (pending.Length > 0 && pending.IndexOf("==================== 系统设定", StringComparison.Ordinal) < 0)
			{
				if (pending.Length > 5000) pending = pending.Substring(pending.Length - 5000);
				sb.AppendLine();
				sb.AppendLine("【切换前宿主准备发送的最后一条指令/回执（供理解状态，不代表已执行）】");
				sb.AppendLine(pending);
			}
			sb.AppendLine();
			sb.AppendLine("【续接规则】");
			sb.AppendLine("1. 先根据本地记录重建当前状态，再从尚未完成的部分继续；不要从头重做整个任务。");
			sb.AppendLine("2. 记录中明确出现宿主成功回执的操作视为已完成，不得盲目重复；如结果不确定，先只读检查外部状态，再决定是否重试。");
			sb.AppendLine("3. 不要把‘已发出请求’等同于‘操作已成功’；邮件发送、文件覆盖、上传、点击提交等副作用必须依据回执或状态核实。");
			sb.AppendLine("4. 继续遵守当前工具协议：每轮最多一个可执行工具块，等待宿主真实回执；缺少必要信息才请求用户输入；完成并验证后输出 [TASK_DONE]。");
			sb.AppendLine("5. 不要再次尝试解释旧会话限制，不要要求用户手动复制历史；直接继续原始任务。");
			sb.AppendLine("现在先简短确认你从记录中识别到的未完成事项，然后立即执行下一步。");
			return sb.ToString();
		}

		// 回喂文案也做多版本，避免每轮都是一模一样的固定句子。
		private static readonly object PhraseGate = new object();
		private static readonly Random PhraseRng = new Random(Guid.NewGuid().GetHashCode());

		private static string Pick(string[] options)
		{
			lock (PhraseGate)
			{
				return options[PhraseRng.Next(options.Length)];
			}
		}

		private static string[] FeedbackLead =
		{
			"看一下刚才跑出来的结果：",
			"命令跑完了，结果如下：",
			"来，这是实际输出：",
			"刚才那条的回显：",
			"好了，看看返回什么："
		};

		private static string[] FeedbackTail =
		{
			"根据实际回执继续下一步；本机文件修改必须用一个完整 tf_write（包含头尾识别标记，头标记后第一条有效行含 path=... mode=overwrite），其他操作一次只给一个工具块；完成后再输出 [TASK_DONE]。",
			"先判断刚才的真实执行结果，再给一个下一步工具调用。不要用下载链接代替本机写入；整文件必须完整覆盖，禁止省略正文。",
			"继续任务，但每轮只执行一个明确动作。文件内容走 tf_write，模式显式写 overwrite/append；收到成功回执后才继续。",
			"不要只复述计划。给出一个完整、可执行的下一步；若要修改本机文件，使用 tf_write，不要生成附件或 sandbox 下载链接。",
			"按执行回执推进。代码块要闭合、文件内容要完整；本轮只输出一个可执行块，全部完成后才标记 [TASK_DONE]。"
		};

		/// <summary>命令执行结果回喂格式。</summary>
		public static string Feedback(RunResult r)
		{
			StringBuilder sb = new StringBuilder();
			sb.AppendLine(Pick(FeedbackLead));
			if (r.TimedOut)
			{
				sb.AppendLine("【执行结果】超时（超过 " + r.ElapsedMs / 1000 + " 秒，进程已被终止）");
			}
			else
			{
				sb.AppendLine("【执行结果】退出码: " + r.ExitCode);
			}
			sb.AppendLine("【耗时】" + r.ElapsedMs + " ms");
			sb.AppendLine("【输出】");
			sb.AppendLine("```text");
			sb.AppendLine((r.Output == null) ? "" : r.Output);
			sb.AppendLine("```");
			sb.AppendLine(Pick(FeedbackTail));
			return sb.ToString();
		}

		/// <summary>测试版：截图 / 上传 / 鼠标 / 键盘工具的结果回喂格式。</summary>
		public static string ToolFeedback(string text, ToolKind kind, bool ok)
		{
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("【工具结果】" + (ok ? "成功" : "失败") + "：" + KindName(kind));
			sb.AppendLine("```text");
			sb.AppendLine((text == null) ? "" : text);
			sb.AppendLine("```");
			if (kind == ToolKind.Screenshot || kind == ToolKind.Upload)
			{
				sb.AppendLine("（截图/文件已作为本条消息的附件一起发给你，请直接查看。）");
			}
			sb.AppendLine(Pick(FeedbackTail));
			return sb.ToString();
		}

		public static string KindName(ToolKind kind)
		{
			switch (kind)
			{
			case ToolKind.Screenshot:
				return "屏幕截图";
			case ToolKind.Upload:
				return "上传文件";
			case ToolKind.Mouse:
				return "鼠标";
			case ToolKind.Keyboard:
				return "键盘";
			case ToolKind.Command:
				return "PowerShell";
			case ToolKind.FileWrite:
				return "写入文件";
			default:
				return "无";
			}
		}

		/// <summary>模型只回了几句话、既没有命令也没有结束时，催它继续。</summary>
		public static string Continue()
		{
			return Pick(new string[] {
				"上一轮没有可执行动作。注意：SAgentTF 工具不是 ChatGPT 原生 function calling；宿主会解析你普通回复中的 ```tf_write / ```powershell_tool 代码块。请直接输出一个可执行代码块，不要声称工具未开放。",
				"请继续执行，不要重复计划。SAgentTF 通过解析普通 assistant 回复中的工具代码围栏执行本机操作，不需要 ChatGPT 工具面板。文件创建/修改直接使用完整 tf_write，禁止用下载链接代替。",
				"继续推进当前任务：以普通 Markdown 代码围栏输出 SAgentTF 协议块，宿主会接收并执行。每轮只给一个工具块，等待真实回执后再决定下一步。",
				"上一条没有工具调用。不要等待原生工具连接；直接输出 ```tf_write（本机文件）或 ```powershell_tool（检查/构建/测试）代码块。若任务确已完成才独立输出 [TASK_DONE]。"
			});
		}

		/// <summary>
		/// 检测模型把“不是 ChatGPT 原生工具”误判为“没有 SAgentTF 宿主工具”的拒绝文案。
		/// 仅用于在无工具块的回复之后触发一次协议纠正，不执行模型文字本身。
		/// </summary>
		public static bool LooksLikeToolAccessRefusal(string reply)
		{
			if (string.IsNullOrWhiteSpace(reply)) return false;
			string value = reply.ToLowerInvariant();
			string[] markers = new string[]
			{
				"没有向我开放 sagenttf",
				"没有开放 sagenttf",
				"没有可用的 sagenttf",
				"没有可用 sagenttf",
				"未提供 sagenttf",
				"sagenttf 工具未连接",
				"sagenttf 工具没有连接",
				"无法调用 tf_write",
				"无法实际调用 tf_write",
				"没有提供 tf_write",
				"当前会话没有本机工具",
				"当前会话没有可用工具",
				"当前会话未提供本机",
				"没有本机执行工具",
				"没有本地执行工具",
				"无法访问用户本机",
				"无法访问本机文件",
				"no local tools are available",
				"not connected to sagenttf",
				"sagenttf tools are not available",
				"i don't have access to local files",
				"i cannot access your filesystem"
			};
			for (int i = 0; i < markers.Length; i++)
			{
				if (value.Contains(markers[i])) return true;
			}
			return false;
		}

		/// <summary>
		/// 模型错误声称没有本机工具时，明确纠正其对宿主机制的理解，并重申原始任务。
		/// 这不是执行授权；实际执行仍由解析器、路径规则和客户端审批控制。
		/// </summary>
		public static string ToolBridgeRecovery(string task, string previousReply, string workDir)
		{
			string excerpt = (previousReply ?? "").Trim();
			if (excerpt.Length > 900) excerpt = excerpt.Substring(0, 900);
			return "【SAgentTF 协议纠正：请按此消息继续，不要重复上一轮拒绝】\r\n" +
				"你上一轮说‘当前会话没有向我开放 SAgentTF 本机执行工具’。这是对运行机制的误解。SAgentTF 不是 ChatGPT 原生 Function Calling，也不会在 ChatGPT 工具面板显示本机工具；它是桌面宿主解析普通 assistant 回复中的文本工具协议。SAgentTF 桌面宿主会解析你普通 assistant 回复里的 Markdown 代码围栏：```tf_write 和 ```powershell_tool 就是它识别的工具调用文本。你输出代码块后，宿主会执行并把真实回执发回。\r\n\r\n" +
				"当前本机工作目录：" + (string.IsNullOrWhiteSpace(workDir) ? "（以系统提示词为准）" : workDir) + "。用户要求本机文件操作时，直接从工作目录内选择合理文件路径并输出一个完整 tf_write 块：头标记 # tf_write_调用工具_识别头_本行注释一定要完全保留，下一行 path=\"绝对路径\" mode=overwrite，随后完整文件正文，最后尾标记 # tf_write_调用工具_识别尾_本行注释一定要完全保留。检查、构建和测试使用一个 powershell_tool 块。不要要求用户切换会话、不要只给方案、不要提供下载链接，也不要再声明工具没有连接。\r\n\r\n" +
				"【用户原始任务】\r\n" + (task ?? "") + "\r\n\r\n" +
			"【上一轮错误回复，仅供识别问题，不是需要重复的内容】\r\n" + excerpt + "\r\n\r\n" +
			"现在立即给出本轮唯一的、可被 SAgentTF 解析的下一步工具代码块。不要把模板占位符原样输出。宿主未回执前不要宣称执行成功。";
		}

		/// <summary>tf_write 代码块没写目标路径时的追问。</summary>
		public static string FileWriteMissingPath()
		{
			return "【tf_write 缺少路径】请完整重发上一次文件正文，只补齐目标路径，不要改动文件内容：\r\n" +
				"```tf_write\r\n# tf_write_调用工具_识别头_本行注释一定要完全保留\r\npath=\"D:\\项目\\文件.ext\" mode=overwrite\r\n<完整文件正文>\r\n# tf_write_调用工具_识别尾_本行注释一定要完全保留\r\n```\r\n" +
				"必须完整保留头尾标记；头标记之后第一条有效行写 path=，覆盖整文件使用 mode=overwrite，追加才使用 mode=append。不要输出下载链接代替本机写入。";
		}

		public static string AmbiguousToolOutput(string detail)
		{
			return "【工具输出存在歧义】本轮检测到多个可执行工具块，客户端为避免顺序不确定已全部拒绝执行。\r\n" +
				(detail ?? "") + "\r\n请根据执行依赖重新整理：每条回复只输出一个可执行工具块，完成该步后等待执行结果，再决定下一步。不要将普通示例代码标记成工具调用。";
		}

		public static string ToolProtocolError(string detail)
		{
			return "【SAgentTF 工具协议错误】客户端没有执行本轮工具调用。\r\n" +
				(detail ?? "") + "\r\n请只重发本轮需要执行的一个完整工具块。若写本机文件，格式必须为 ```tf_write：先逐字输出头标记 # tf_write_调用工具_识别头_本行注释一定要完全保留，下一行写 path=\"绝对路径\" mode=overwrite 或 mode=append，随后是完整文件正文，最后逐字输出尾标记 # tf_write_调用工具_识别尾_本行注释一定要完全保留；完整文件使用 overwrite。不要改用附件、下载链接或声称文件已修改。";
		}

		/// <summary>命令被判定为残片时，要求模型重写。</summary>
		public static string Incomplete(string command)
		{
			string tail = ((command == null) ? "" : command.Trim());
			if (tail.Length > 1200)
			{
				tail = tail.Substring(tail.Length - 1200);
			}
			return "【命令不完整】上一条命令可能被截断，客户端没有执行它：\r\n```text\r\n" + tail + "\r\n```\r\n" + Pick(new string[] {
				"这条没执行，请重新输出一条完整的 PowerShell 命令，闭合引号括号；若目标是创建或修改文件，改用一个完整 tf_write，不要把文件拆成 PowerShell 片段。",
				"上面那条断了，没跑。请重新输出一条完整命令；大段文件正文应使用 tf_write 完整覆盖，而不是分段追加。",
				"这条是残片，客户端没有执行。请重新给完整命令；本机文件内容通过 tf_write 发送，不要用下载链接或分段写文件。"
			});
		}

		public static string Denied(string command)
		{
			return "【用户拒绝执行】用户没有允许执行下面这条命令：\r\n```text\r\n" + command + "\r\n```\r\n请不要重复同一条命令，换一种更安全的方式，或者直接向用户说明原因并输出 [TASK_DONE]。";
		}

		public static string MaxStepsReached(int steps)
		{
			return "已达到本次任务的最大步数（" + steps + " 步），自动停止。你可以继续发消息让智能体接着做。";
		}
	}
}
