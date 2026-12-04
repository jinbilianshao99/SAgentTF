# SAgentTF Changelog

## 1.5.1（2026-12-04）

### 修复
- 修复 `tf_write` 识别标记剥离逻辑：保留正文原始 CRLF/LF 和末尾换行，避免尾部空元素经 `AppendLine` 变成额外空行。
- 修复正文首行 `path=` 回退解析：只移除路径行，剩余正文逐字符保留。
- 将无命令文字回复后的自动催办收敛为一次，防止单轮模型对话被重复催促。
- 工具桥接恢复消息明确说明 SAgentTF 不是 ChatGPT 原生 Function Calling，而是宿主解析普通 assistant 回复中的文本工具协议。
- 强化系统提示词中的本机文件优先约束，明确不得用 ChatGPT 侧附件或 sandbox 下载链接替代本机文件操作。

### 自检修订
- `ChattyTestEngine`、`ToolTestEngine` 和 `DelayTestEngine` 使用协议要求的独占行 `[TASK_DONE]`。
- 增加 `tf_write` 解析正文精确相等断言、path 回退换行保留断言和标记块尾部换行断言。
- e2e 写入回读不再使用宽松 `TrimEnd()`，改为严格比较规范化后的完整正文。
- 增加同一行尾随文字不得触发 `[TASK_DONE]` 的协议断言。

# SAgentTF-M1 变更记录

日期：2026-12-02

## M1.4 · 工具块边界恢复与命令解析修复

1. 根据真实日志确认：网页端回复提取器在部分新版 ChatGPT 代码块 DOM 下丢失 Markdown 三反引号围栏，只保留 `tf_writepath=...` 或 `powershell_tool#...` 与正文；M1.3 `CommandParser` 只接受 fenced block，导致工具调用被静默忽略。
2. `tf_write` 增加成对头尾标记；解析器识别后剥离标记，不会把标记写入目标文件。
3. `powershell_tool` 继续使用已有头尾标记；围栏缺失时仅在头尾标记同时存在的情况下重建 fenced block。
4. 缺少可靠边界的扁平文本（包括本次日志中的 `tf_writepath=`）返回明确 `ParseError`，不猜文件正文范围，不执行不完整内容。
5. 保持兼容 M1.3 标准 fenced block；增加扁平 DOM、标记缺失和损坏输出的回归断言。
6. 协议错误反馈和所有首轮/恢复提示统一为新标记格式，避免提示词与解析器再次不一致。
7. 增加真实日志中的 `ChatGPT 说：ChatGPTpowershell_tool#...` 前缀粘连回归覆盖；标记重建遇到嵌套头标记时拒绝拼接，孤立尾标记也作为边界损坏处理。标准 fenced block 若只出现一侧标记或标记重复，同样拒绝执行；完全不带标记的旧版 fenced block 仍兼容。
8. 修正解析错误分类：只有多个可执行块使用“工具调用歧义”恢复；工具边界扁平化或标记损坏使用工具协议纠正，不再把错误反馈成“发现多个工具块”。
7. 增加真实日志中的 `ChatGPT 说：ChatGPTpowershell_tool#...` 前缀粘连回归覆盖；标记重建遇到嵌套头标记时拒绝拼接，孤立尾标记也作为边界损坏处理。
8. 修正解析错误分类：只有多个可执行块使用“工具调用歧义”恢复；工具边界扁平化或标记损坏使用工具协议纠正，不再把错误反馈成“发现多个工具块”。

**兼容说明：** M1.3 已经生成的标准 `tf_write` / `powershell_tool` fenced block 仍可解析；新版本提示词会要求 `tf_write` 保留头尾标记，以适配网页 DOM 扁平化。

## 目标

保留原有桌面界面和双引擎工作方式，强化 ChatGPT 对 SAgentTF 本地工具协议的遵循，并修复影响生成收集、文件完整性和会话生命周期的缺陷。

## 主要修复

1. 修复 `AgentSession` 把普通字母 `r` 替换成 `n` 后再统计行数的问题，改为按 LF/CRLF 语义统计行数。
2. 移除网页助手脚本中强制 `generating=false` 和伪造 `actions>=1` 的行为；让 WebEngine 读取真实页面状态。
3. 新建会话统一重置 Agent 内部状态和引擎上下文；API 会话重新建立 system 消息，避免旧对话历史泄漏到新会话。
4. 覆盖写入采用同目录临时文件、严格 UTF-8 回读校验、SHA-256 和替换；验证失败不提前删除原文件。
5. tf 进程启动后先排空 stdout/stderr，再写 stdin；写入超时或异常明确返回失败。
6. 多个可执行代码块、缺少 `tf_write` 路径或缺少 `mode` 时拒绝执行；底层写入器也拒绝隐式追加；完成标记和补充信息标记仅识别代码块外的独立行。
7. CDP 接收循环异常/关闭时失败所有等待请求；发送锁等待失败也清除对应 Pending。
8. ChatGPT Web 页面选择不再回退到任意普通网页；没有 ChatGPT 标签页时新建专用标签页。
9. PowerShell 脚本将错误偏好设为 Stop，异常时以非零状态反馈。
10. 增加 Web DOM 回复序列化缓存，并把回复节点的嵌套查找从双重遍历改为祖先链遍历。
11. CDP 发送锁排队和 WebSocket 发送纳入超时预算，避免并发请求拥塞时无限等待。
12. API 本地端点判定兼容空配置值；tf_write 支持显式创建空文件，且拒绝从普通聊天文字猜测写入路径。
13. 只有成功收到模型回复后才标记 Agent 会话已有历史，避免首次请求失败后把下一次任务错误包装成“新任务”。

## 提示词改进

- 内置提示词明确区分本机执行与聊天附件：本机文件读取/写入/验证必须经 SAgentTF 工具，不得使用下载链接、`sandbox:/` 或声称已修改来替代执行。
- 完整文件一文件一个 `tf_write` 块，正文首行必须是 `path="绝对路径" mode=overwrite`；只有明确追加时才用 `mode=append`。
- 每轮只允许一个可执行工具块；不完整代码、多个工具块、执行回执缺失时停止推进。
- 自定义提示词保留用户正文，但若没有宿主规则标记，会自动附加强制宿主约束，包括 `powershell_tool` 用途及禁止通过 PowerShell 直接写本机项目文件。
- 模型收到宿主回执前不得声明写入或命令已成功；任务完成后才输出独立行 `[TASK_DONE]`。

## 自检

- `SelfTest.cs` 包含 36 项检查，增加了行数统计、代码块外完成标记、多个可执行块拒绝、正文首行带引号路径等覆盖。
- 当前交付环境不具备 Windows .NET Framework 4.8 / MSBuild 工具链；本次仅能完成源码级检查，未声称编译和 Windows 运行测试通过。


## M1.1 · ChatGPT 网页提交与回复抓取修复

- 将 ChatGPT DOM helper 从超长 C# 字符串迁移为 `assets/sagent_helper.js` 内嵌资源，独立版本号 v15，便于跟随网页 DOM 更新。
- 输入框识别优先匹配 `#prompt-textarea`、`data-testid=prompt-textarea`、textarea 和 contenteditable，不再依赖旧 `.markdown` / conversation-turn 选择器。
- 输入采用 CDP `Input.insertText`，先全选编辑器现有内容，再通过真实浏览器输入通道写入，并核对输入框正文；不再直接改写 React/ProseMirror DOM。
- 发送优先对真实发送按钮执行 CDP 鼠标事件；按钮不存在时再用 CDP `rawKeyDown` / `keyUp` Enter。
- 提交确认加入输入框清空、用户消息节点增长、消息节点增长和生成状态等条件。不会因节点选择器失效就重新填入同一条消息，降低重复发送风险。
- 回复抓取优先使用 `[data-message-author-role="assistant"]`，兼容 `data-chatgpt-assistant-response`、conversation-turn、主聊天区域内配置的 markdown/prose 选择器。消息节点可见性检测不再依赖自身矩形尺寸，兼容 `display:contents` / 虚拟化容器；无 role 属性时会排除本轮用户消息，防止把用户输入误当成助手回复。
- 回复完成判定不再强制依赖动作栏按钮，改为本轮新 assistant 消息、生成状态和文本稳定时间联合判断；超时日志区分“已提交但未抓取回复”。
- 增加 DOM helper 内嵌资源自检和用户/助手消息节点诊断信息，包括 role 原始计数、turn/markdown 候选数、识别来源及助手节点样本。生成状态检测收窄到停止按钮及最新助手消息，避免页面其他区域的 `aria-busy` 导致永久等待。

### M1.1.1 · 回复抓取兼容性补强

- DOM helper 升级到 v15：语义消息节点可见性不再要求节点本身具有非零矩形，兼容 `display:contents` 与部分虚拟列表布局。
- 回复识别增加多级回退：assistant role → ChatGPT assistant response 标记 → conversation-turn → 主聊天区域配置的 markdown/prose；回退时排除本轮用户消息正文。
- 生成状态检测不再把页面任意区域的 `aria-busy` 当作回答生成中，只检查停止生成按钮和最新助手消息中的 streaming/busy 标志。
- 发送确认要求消息/生成状态增长，或连续两次确认输入框清空；保留失败时的输入内容，避免误判和重复注入。
- 诊断信息新增识别来源、原始 role 数、turn/markdown 候选数、助手节点样本和主聊天区域末尾文本。
- 本地 Chromium 合成 DOM 测试通过：role-based + `display:contents`、conversation-turn 回退、主区域 markdown 回退三种场景均能抓取助手正文并排除本轮用户消息。该测试不等同于真实 ChatGPT 页面验收。

## M1.2 · 输入框残留与长消息写入校验修复

根据真实日志中两次输入均出现固定差值（预期 6736 / 实际 6916，预期 6729 / 实际 6909）以及截图中 composer 保留整段未提交正文的现象，M1.2 修复了两个叠加问题：输入前可靠清空，以及 contenteditable 文本的正确还原。

1. `SetInputAsync` 不再仅依赖 DOM Range 全选后直接 `Input.insertText`；现在先聚焦目标 composer、选中编辑器正文并通过 CDP Backspace 清空，再从页面回读确认为空。
2. 只有 Range 删除失败时才回退可信 Ctrl+A + Backspace，避免常态下触碰 composer 外的附件卡片。
3. 未确认输入框为空时立即中止，不会把新提示词拼接到旧内容，也不会发送不完整消息。
4. 发现并修复了校验误差的直接技术原因：Chromium `contenteditable` 经 `Input.insertText` 写入多段文本后，`innerText` 会将 `<p>` 段落边界序列化为双换行。M1.2 新增 `contentEditableText`，按编辑器 DOM 结构把段落边界还原为一个 LF、把 `<br>` 还原为换行，并保留空段落，避免长提示词按换行数量累积出额外字符。
5. 写入后最多等待 3 秒确认完整文本；首次不匹配时清空并重试一次，第二次仍不匹配则保留现场并安全失败，不发送。
6. 新增 `inputCompare` 诊断，报告预期/实际长度、差值、是否包含完整正文、额外前缀/后缀长度和共同前后缀长度；避免只输出两个长度而无法判断多出的字符位于何处。
7. DOM helper 升级到 v16，并扩展内嵌资源自检，确保新诊断接口随程序一同发布。

### 验证说明

- 本次 `chatcheck.log` 中短消息往返返回了 `1` 到 `30`，说明该次短消息对话链路确实收到回复；初始诊断中的 `助手消息节点: 0` 是发送前页面状态，不能单独证明回复抓取失败。
- 本地 Chromium 合成页面复现了 contenteditable 多段输入的 `innerText` 双换行问题：5021 字符的长文本原先被读成 5023 字符；升级后的 DOM 结构还原后，长文本（含缩进和多行内容）及含空白段落的文本均精确匹配。该测试验证浏览器编辑器语义，不等同于真实 ChatGPT 页面联调。
- 另外验证了 181 个段落（4776 字符）的长文本、空白段落和 180 字符旧内容清空场景；本地 Chromium DOM helper 比对均精确匹配，清空后确认长度为 0。
- 截图中固定多出的 180 字符与上述段落换行误差类型相符，但用户日志没有提供完整实际/预期文本，故不声称已从原日志逐字符证明 180 的具体构成。
- 已完成 JavaScript 语法检查和本地 Chromium contenteditable 测试；当前环境没有 Windows/.NET Framework 4.8 编译工具链，未声称完成 Windows 编译或真实 ChatGPT 页面联调。

### M1.3 · SAgentTF 文本工具协议桥接修复

根据真实对话日志，网页输入、提交确认和回复抓取已经成功，但模型连续三次声称“当前会话没有向我开放 SAgentTF 本机执行工具”，导致 AgentSession 的普通自动催办只重复了拒绝内容。本版将问题定位为模型把 SAgentTF 的文本围栏协议误认为 ChatGPT 原生 Function Calling。

1. 新增 `SAgentTF 文本协议桥接（必须理解）` 提示词：明确 SAgentTF 工具不会出现在 ChatGPT 工具面板中，而是由宿主解析 assistant 普通回复中的 `tf_write` / `powershell_tool` 代码围栏执行。
2. 网页首轮任务与 API 首轮任务末尾增加简短执行指令，提高文本工具协议的显著性；明确禁止以“工具未开放/未连接”为由要求用户切换会话。
3. 自定义系统提示词如果只有旧版宿主约束标记，会自动追加新版文本协议桥接段，避免旧用户提示词绕过此次修复。
4. `AgentSession` 新增特定工具可用性误判识别。模型出现此类拒绝时，宿主只发送一次协议纠正消息，并附带原始任务和当前工作目录；不执行其普通文字。纠正后仍拒绝则明确停止，不再循环发送同义催办。
5. `Continue()` 的普通催办文案同步说明 SAgentTF 是文本围栏协议，而非原生工具调用。
6. 新增自检覆盖工具拒绝识别、非误判文本排除、协议恢复消息内容、原始任务和工作目录透传；自检源代码共 37 项。

验证边界：当前容器没有 Windows/.NET Framework 4.8 / MSBuild 工具链。本版完成源码修改和静态检查，但没有声称完成 Windows 编译或真实 ChatGPT 网页端模型行为验证。最终是否遵循协议仍需在用户的 ChatGPT Web 环境实际验收。


### M1.5：tf 1.5.1 内置源码、性能加固与 ChatGPT 会话自动续接

- 将最新 tf 1.5.1 完整源码纳入 `vendor/tf/`；通过 CMake + Ninja 构建，验证版本、二进制 SHA-256 与源码指纹后嵌入。源代码发布包排除生成的 `tf.exe`，避免旧二进制混入。
- 增加独立 `assets/tf_prompt.txt` 权威规范，内置与自定义提示词均同步 tf 1.5.1 命令语义、编码边界、EOL/BOM、锁、范围读取及回执规则。
- `TfRunner` / `PowerShellRunner` stdout/stderr 捕获改为有界 head/tail 缓冲，持续排空管道但不按输出总量扩展内存。
- `tf_write overwrite` 取得与 tf 原生命令兼容的侧车独占锁，保留 UTF-8 BOM 与 CRLF/LF 风格，使用同目录临时文件完整写入、回读及 SHA-256 校验后原子替换；拒绝隐式覆盖 UTF-16/UTF-32 或无法严格验证为 UTF-8 的现有文件。
- 新增 ChatGPT 单对话长度上限检测和自动续接设置。检测后真实点击“新建聊天”，确认空消息状态，再从本地 transcript 最近片段续接；每项任务自动切换最多 2 次。账号额度与请求频率限制仍走原有限流/错误流程。
- DOM helper 升级至 v18；新增 helper 版本、限制检测、新建聊天按钮和 tf 版本/格式保护自检。

验证边界：本轮可执行的 JS/Python/XML/源码静态检查与源码 ZIP 完整性检查，不等于 Windows MSBuild、.NET Framework 4.8、PowerShell 或 ChatGPT 网页端真实运行测试。
