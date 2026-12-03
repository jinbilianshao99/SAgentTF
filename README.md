# SAgentTF

> 基于 [jinbilianshao99/EAgentX-tf](https://github.com/jinbilianshao99/EAgentX-tf) 重设计，目标网页从 **DeepSeek** 换成 **ChatGPT（chatgpt.com / chat.openai.com）**。
> 保留 EAgentX-tf 的核心思想：**把文件创建 / 写入 / 逐行改写从 PowerShell 里剥离出来，交给内置的 `tf.exe` 行编辑器**，绕开单条命令 4000 字符上限。

---

## SAgentTF-M1.4 版本说明（2026-12-02）

M1 保留原有 WinForms UI、网页版 ChatGPT / API 双引擎和 EAgent 风格工具协议，重点提高模型输出约束、写入可靠性和长时间运行的稳定性。

- **输出协议强化**：内置提示词与自定义提示词都会注入 SAgentTF 宿主规则；本机文件只通过 `tf_write`；本机修改不以 ChatGPT 附件、`sandbox:/` 或下载链接替代；每轮最多一个可执行工具块；完整文件必须 `mode=overwrite`，追加必须显式 `mode=append`。
- **工具调用拒绝歧义**：多可执行块、缺少文件路径或缺少写入模式时整轮拒绝，不猜测执行顺序或默认模式；`[TASK_DONE]` / `[NEED_INPUT]` 只在代码块外独立成行时生效。
- **写入可靠性**：`tf_write overwrite` 先写同目录临时文件，严格 UTF-8 回读比对并计算 SHA-256，验证成功后才替换目标；失败时不主动删除原文件。追加写入要求 `tf` 返回 `lines=N` 且与输入行数相符。
- **进程稳定性**：tf 子进程 stdout/stderr 与 stdin 并行处理，避免管道相互阻塞；stdin 异常不再静默吞掉。
- **浏览器稳定性**：不再伪造 ChatGPT“生成完成”状态；回复节点嵌套判断优化为沿祖先链扫描，稳定回复缓存序列化结果，减少轮询期间重复克隆 DOM；CDP 断开时清理等待请求。
- **会话正确性**：新建会话统一重置 Web/API 引擎和 Agent 状态；API 首轮不再重复发送整份系统提示词；API 请求失败会回滚本轮 user message。
- **命令执行反馈**：PowerShell 遇到终止性错误时返回失败；执行回执缺少必要完整性指标时不会继续后续步骤。

M1.4 自检源代码包含 37 个测试组（新增工具块扁平化恢复、畸形工具头拒绝等断言）。请在目标 Windows 环境完成构建并运行 `dist\SAgentTF.exe --selftest`；当前交付环境无法运行 .NET Framework 4.8 / Windows Forms，因此本包没有宣称已经完成 Windows 编译或运行时验证。

---

## 它解决什么问题

用网页版模型操控电脑，链路是：模型输出命令 → 宿主执行 → 结果回喂 → 循环。
网页版模型写大文件时，PowerShell here-string 会被内容截断（出现 `@'` / `"@` 就提前结束），加上单条命令 4000 字符上限，必然死循环。

SAgentTF 沿用 EAgentX-tf 的两把钥匙：

| 入口 | 用途 | 受 4000 字符限制 |
|---|---|---|
| `tf_write` 代码块 | 整段写入文件 | 不受，块体原样落盘 |
| `tf` 命令 | 改行 / 删行 / 插入 / 数行 | 受限制，但命令极短 |

---

## 与 EAgentX-tf 的差异

| 维度 | EAgentX-tf | SAgentTF |
|---|---|---|
| 目标站点 | chat.deepseek.com | chatgpt.com |
| 默认 CDP 端口 | 9555 | 9666（避免与上游抢浏览器实例） |
| 配置目录 | `%APPDATA%\EAgentX-tf` | `%APPDATA%\SAgentTF` |
| 页面脚本命名空间 | `window.__eagentx` | `window.__sagent` |
| 输入框 | `textarea#chat-input` | `div#prompt-textarea`（ProseMirror contenteditable） |
| 发送按钮 | `.ds-button--primary` | `button[data-testid='send-button']` |
| 回复容器 | `.ds-message` + `.ds-markdown` | `article[data-testid^='conversation-turn']` + `.markdown` |
| 生成中判定 | 停止方块 SVG + disabled 类 | 可配置的 ChatGPT 停止按钮选择器（默认 `button[data-testid='stop-button']` 等） |
| 登录判定 | `/sign_in` 等路径 | `button[data-testid='login-button']`、`auth/login`、`auth0` |
| 助手消息定位 | 最后一条 `.ds-message` | `[data-message-author-role='assistant']`，天然区分用户/助手 |
| 完成判定 | 停止按钮消失 + 动作栏 + 文本稳定 | 同上（复制按钮 `data-testid^='copy'` 作为动作栏信号） |

**为什么不改 namespace？** 程序集内部继续使用 `EAgentX.*`，以减少一次性全局重命名造成的维护风险；M1 已经对 `AgentSession`、引擎接口、命令解析器、文件写入器、CDP 客户端和提示词系统做了实质修改，并非仅更换 UI 品牌。

---

## 架构（与上游一致）



    +--------------------------------------------------+
    |  MainForm (WinForms, 深色主题, 手写布局)          |
    |    | 用户任务                                    |
    |    v                                            |
    |  AgentSession -- 主循环 Send-Parse-Approve-Run   |
    |    |             +-- CommandParser / PromptBuild |
    |    |             +-- CommandShape (完整性自检)   |
    |    |             +-- PowerShellRunner / TfRunner |
    |    v                                            |
    |  IChatEngine                                    |
    |    +-- WebEngine -- CDP -- Edge/Chrome -- ChatGPT|
    |    +-- ApiEngine -- HTTPS -- OpenAI 兼容接口     |
    +--------------------------------------------------+

---

## 构建与运行

    powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

产物：dist\SAgentTF.exe（约 868 KB，未签名）。
自检：dist\SAgentTF.exe --selftest（M1.4 源码含 37 个测试组；请以目标 Windows 环境的实际运行结果为准）。

首次使用：启动后选工作目录 → 点「开始」→ 程序用独立 profile 拉起浏览器 → 在弹出的窗口里登录 ChatGPT → 回到客户端发任务。

---

## 免责声明

本软件仅供技术学习与交流。通过 Chrome DevTools Protocol 操作 ChatGPT 网页版，可能与平台服务条款冲突；账号被限流、警告、封禁等风险由使用者自行承担。作者不承担任何直接或间接责任。

本 fork 基于 GPL-3.0 项目 YaoGaoChaoLe/EAgent 及 jinbilianshao99/EAgentX-tf，按 GPL-3.0 发布。



### M1.1：ChatGPT 网页提交与回复抓取

M1.1 将网页端 DOM 适配器独立为 `assets/sagent_helper.js` 并以内嵌资源发布。发送前使用 CDP 输入通道写入并验证输入内容，随后用真实鼠标事件点击发送按钮或使用 CDP Enter 事件。提交确认不会只依赖旧版 `article[data-testid^=conversation-turn]` 选择器；输入框清空、user/assistant 消息节点增长和生成状态均参与判断。回复抓取优先识别 `data-message-author-role="assistant"`，同时兼容 `data-chatgpt-assistant-response`、conversation-turn 和主聊天区域内的 markdown/prose 回退。v15 helper 不再要求消息节点自身有非零矩形（兼容 `display:contents`），无 role 属性时会利用本轮用户正文排除用户消息，并记录节点识别来源、原始 role 计数和候选节点样本。

发生超时时，日志会区分“消息未被接收”和“消息已提交但回复无法抓取”，并输出 `assistantSource`、role 计数、turn/markdown 候选数和节点样本，便于定位 ChatGPT 再次调整 DOM 后的真实结构。发送确认要求消息/生成状态增长，或连续两次确认输入框已清空；不会因一次瞬时空值就误判成功。

#### M1.1.1 回复抓取补强

如果 ChatGPT 网页再次调整 DOM，v15 helper 会在诊断中报告 assistant 节点识别来源、DOM role 数、turn/markdown 候选数和主聊天区域文本尾部。测试覆盖三种合成 DOM：assistant role（包括 `display:contents`）、conversation-turn 回退和主聊天 markdown 回退。注意：这些合成测试不能替代真实 ChatGPT 页面上的运行验收。


### M1.2：输入框残留与长消息输入校验修复

M1.2 针对真实运行日志中“预期 6736 字符、实际 6916 字符”且下一次重试仍固定多出 180 字符的情况，修复 composer 输入和校验。发送前会聚焦正确输入框，先删除编辑器正文并从页面回读确认清空；只有常规 Range 选区删除失败时才回退可信 Ctrl+A/Backspace。确认输入框清空前不会注入新内容。

同时修复了更关键的校验语义：Chromium `contenteditable` 中的每个 `<p>` 段落，`innerText` 可能序列化出双换行。新版本使用 `contentEditableText` 从 DOM 结构还原编辑器文字：段落边界对应一个 LF，`<br>` 对应一个 LF，空段落继续保留。这样多段长提示词不会因排版产生虚假的字符数差异。输入正文后会等待完整文本匹配，首次不匹配时清空后重试一次，仍不匹配则停止发送。

新增 `inputCompare` 诊断，记录实际/预期长度、差值、是否包含整段待发送正文、额外前缀/后缀长度和共同前后缀长度。DOM helper 升级到 v16。

注意：用户提供的 `chatcheck.log` 中短消息测试返回了 `1` 到 `30`，该次短消息对话链路成功；截图中的错误发生在长消息输入校验阶段，尚未提交到 ChatGPT，故这次优先修复输入和校验，而不是继续更换回复选择器。

### M1.4：工具代码块边界恢复与解析修复

M1.4 针对实际日志中出现的 `tf_writepath=...`、`powershell_tool#...` 格式，修复 ChatGPT 新版代码块 DOM 提取丢失 Markdown 围栏后，`CommandParser` 静默忽略工具调用的问题：

- `tf_write` 新增独立头尾识别注释；客户端解析时会剥离，不写入目标文件。
- `powershell_tool` 沿用原有头尾识别注释；当 Markdown 围栏被 DOM 提取器丢失时，解析器可依据成对标记安全重建围栏。
- 只在头尾标记完整匹配时重建工具边界；缺少结束标记、`tf_writepath=` 粘连或工具标记损坏时明确返回协议错误，不猜测文件内容边界、不执行残片。
- 同时兼容原有标准 Markdown fenced block；已存在真实围栏时不会重复嵌套。
- 无法识别的扁平工具输出进入 `ToolProtocolError` 定向纠正流程，不再落入普通“自动催它继续”路径。
- 解析器要求头尾标记成对且顺序正确；若第二个头标记出现在第一个尾标记之前，不会把两个工具调用错误拼成一个块。标准 fenced block 若只出现一侧标记或标记重复，也会被拒绝；旧版完全不带标记的 fenced block 仍兼容。
- 修正解析错误分类：只有多个可执行块才进入“工具调用歧义”提示；围栏丢失、头尾标记损坏使用工具协议纠正，避免把错误原因反馈给模型。
- 增加真实日志形态回归测试，覆盖 `ChatGPT 说：ChatGPTpowershell_tool#...` 前缀粘连、孤立尾标记、嵌套头标记和多个工具块分类。
- 解析器识别头尾标记必须成对且顺序正确；若第二个头标记出现在第一个尾标记之前，不会把两个工具调用错误拼成一个块。
- 修正解析错误分类：只有多个可执行块才进入“工具调用歧义”提示；围栏丢失、头尾标记损坏使用工具协议纠正，避免把错误原因反馈给模型。
- 增加真实日志形态回归测试，覆盖 `ChatGPT 说：ChatGPTpowershell_tool#...` 前缀粘连、孤立尾标记、嵌套头标记和多个工具块分类。

验证重点：用目标 Windows 版本运行 `--selftest`，并重新执行一次文件创建任务。日志应显示识别到 `FileWrite`，随后出现写入路径、tf 写入回执；不能再连续出现“模型没有给出命令，自动催它继续”。

### M1.3：SAgentTF 文本工具协议桥接修复

M1.3 针对模型连续回复“当前会话没有向我开放 SAgentTF 本机执行工具”的情况，明确区分 ChatGPT 原生 Function Calling 与 SAgentTF 的文本协议工具：SAgentTF 并不把本机工具注册到 ChatGPT 工具面板，而是由桌面宿主解析 assistant 普通回复中的 `tf_write` / `powershell_tool` 等 Markdown 代码围栏并执行。提示词不再要求模型等待原生工具连接，并在网页首轮任务消息末尾再次强调文本围栏就是宿主工具调用。

若模型仍输出明确的“本机工具未开放/未连接/无法调用 tf_write”拒绝文案，AgentSession 会识别这种特定误判，向模型重发一次协议纠正消息，其中包含原始任务、当前工作目录和执行方式；该过程不会执行拒绝文案本身。若纠正后仍重复拒绝，程序停止本轮并记录原因，不再浪费两轮相同的普通催办。

旧版自定义提示词即使已经包含 `SAgentTF 宿主执行约束（强制）` 标记，只要没有新协议桥接标记，也会自动追加桥接规则。
