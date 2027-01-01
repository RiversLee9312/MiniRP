# 运行路径

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/project/runtime.md) · [English](../i18n/en/project/runtime.md) · [日本語](../i18n/ja/project/runtime.md) · [한국어](../i18n/ko/project/runtime.md) · [Español](../i18n/es/project/runtime.md) · [Français](../i18n/fr/project/runtime.md) · [Deutsch](../i18n/de/project/runtime.md)
<!-- /doc-languages -->

客户端负责界面、网络和系统 I/O。HarnessCore 维护会话与任务顺序，接收一个命令后会发出流式事件。模型响应分块和平台 I/O 回复可以在长任务中直接送达核心。Android 使用 JNI，桌面使用同一套 C ABI。

普通聊天有一个直接面对用户的 ChatAgent。群像 Room 从预设的初始聊天和角色阵容开始。Room 内共享 EnvAgent 和世界状态，每位人物独占自己的 ChatAgent。打开 Room 时并发准备各角色的会话，角色通过 `api.RoomLoading.roomProgress` 上报满进度即完成准备。有开场指令时，每位人物完成一次房间级开场，自行选择是否向已加入的聊天发言。中途退出可以重新打开并继续未完成的开场。房间开放后，角色独立接收已加入聊天的新消息，按自身视角选择发言的目的地或等待。EnvAgent 可以创建聊天、变更成员和归档退出剧情的聊天。选中 Chat 或回到房间概览只改变前台视图。离开 Room 时取消角色工作并释放运行资源。

通过 `api.Storage.getLibraryAssetURL("chats", {view:"history", chat})` 读取历史时，句柄绑定到打开时的聊天和成员可见范围。新消息不会使句柄失效。角色被移除后再加入，如果历史起点改变，必须重新打开 Library。Copilot 切换视角不会改变已有句柄的目标。

普通对话是只有一位 ChatAgent 和一条 Chat 的 Room。两种模式都在打开 Room 时启动接收工作，在离开时取消当前任务，并保留已持久化的会话和待收消息。Chat 保存该处发生的消息和成员关系，角色的运行生命周期属于 Room。

每位角色使用一个持久化会话接收用户消息、所在 Chat 的消息和其他 Agent 的消息。剧情内私信进入角色的同一上下文，OOC 消息带有明确标识。`Communications` 技能的 `api.Communications.chatSend` 向 Chat 发言，`api.Communications.sendMessage` 向同一个 Room 中的 Agent 发消息。回执确认投递，是否回复由收信方决定。角色的运行轨迹在私信入口集中显示。

ChatAgent 和 EnvAgent 可以用 `chats` Library 按 Chat 读取历史，按关键词查找或用 `next_before` 翻到更早的消息。普通对话默认查当前 Chat。群像里，ChatAgent 可读取获准参与以来的群聊消息和自己的玩家私信，查看历史无需处于在场状态。EnvAgent 可查询 Room 中活动的公开 Chat。

## Room 播放与等待状态

`RoomPacing` 统一判断 Room 是否暂停。手动暂停、待答问题、Copilot 处理玩家输入、`detailed` 回复的阅读时间各自持有暂停条件。所有适用于当前角色的条件都解除后，该角色才继续。暂停按钮只控制手动条件，手动暂停时玩家不能输入。EnvAgent 始终可以继续处理任务，并在实际暂停或恢复时收到通知。问答的读写权限和暂停随分支继承并重绑。

- **等待玩家回答。** Copilot 或有发言身份的 EnvAgent 通过 `api.EnsembleChats.askQuestion` 提问。Room 同时只接受一个待答问题。`visible` 保持原有通知范围和单一路径；`invisible` 静默且不解除其它暂停。玩家回答只填入任务答案并解除等答，不会直接解除问题持有；提问方通过 `controller.waitForAnswer()` 取得 `CustomDecision | ProvidedDecision`，直到调用 `controller.proceed()` 或 `controller.cancel()` 才释放该暂停。
- **输入框。** 同一个 Room 的 Copilot 共用一份草稿。切换场景、提问、更换问题、显示进度、暂停和交接都保留输入框及选区。没有问题时发送给 Copilot，有问题时回答当前提问者。点选选项保留草稿文字，只附上该问题出现后添加的附件和引用。手动发送成功才清除已提交的内容，失败时保留。普通聊天中独立弹出的世界问题使用自己的草稿。
- **处理玩家输入。** 玩家给 Copilot 发消息时进入其会话。处于开场或角色交接期间的消息先进入持久化收件箱。Copilot 可以在自己的回复暂停中继续运行，手动暂停和待答问题仍会约束它。包含对应玩家消息的模型请求通过暂停检查后，界面才显示「Copilot 正在回应…」。连续输入都进入同一会话，由最新的 `responseId` 完成这一轮回复。
- **展示回复。** 模型先用 `temporary` 简短回应玩家的消息或选择，随后可多次更新进展和答案。处理玩家输入期间，每次更新都要带上当前的 `responseId`。自主推进剧情时省略该参数。两种更新共用同一面板，默认使用 `temporary`，区别在于何时允许下一条更新替换当前文字，任一种更新后都可以调用 `api.EnsembleChats.resumeRoom` 表示已经答完，无需另发结束语。`temporary` 不增加阅读暂停，新状态可以直接替换正在播放的 `temporary`。上一条为 `detailed` 时，下一次 `api.EnsembleChats.updateCopilotStatus` 会等到文字播放完毕再写入。额外的阅读时间只约束剧情播放。`detailed` 回复按玩家阅读速度安排吐字，并在结束后预留 750 毫秒。阅读期间 Copilot 可以处理信息。它只有在回应当前玩家输入时才能提前发送剧情消息，再调用 `api.EnsembleChats.resumeRoom`。其他自主发言、移动和新的提问会等到阅读结束。如果一轮在给出回复前失败或结束，回复暂停会解除，也不会启动角色交接。
- **等待角色就绪。** `api.EnsembleChats.resumeRoom` 只邀请调用时已启用的其他角色用 `api.CopilotReadiness.readyForCopilot` 确认。角色开始停用时立即退出本轮等待，新启用的角色从下一轮交接开始参与。角色忘记确认时会收到一次额外提醒，重新打开 Room 时仍在等待名单中的角色可以再次收到通知。等待名单清空后，Copilot 处理已排队的消息。收件箱为空时，Copilot 收到一条交接完成通知，自行决定是否推进剧情。这个阶段允许其他角色推进剧情。
- **展示 Chat 消息。** 群像中，正在观看的 Chat 有消息在逐字展示时，后续 `api.Communications.chatSend` 等待展示结束。切换所看的 Chat 会释放这一等待。其他工具和模型轮次可以继续，也不会为这种发送节奏向 EnvAgent 派发暂停通知。
- **群像冷场。** 启用 Copilot 的群像 Room 在所有角色、Copilot 和 EnvAgent 均空闲且没有暂停时，向 EnvAgent 的收件箱投递推进剧情的提醒。如果 EnvAgent 结束后房间仍然空闲，可补发一次。新的剧情互动或玩家输入会重新开始计数。

## 智能体运行时

- 插件开发与子任务管理的每个操作都在 SDK 的受保护 Skill 中声明。生成器从 `@agentSkill` 和 `@harnessActions` 生成操作表。内置清单的 `hostAction` 必须与方法、来源 Skill 逐项对应，不能同时声明脚本处理器。宿主在每次调用时复核授权、校验参数并选择操作，禁止从输入参数或事件载荷指定要执行的操作。新增操作要同步更新声明、文档库和拒绝越权的测试。
- 预设、模板、聊天、世界、事实和检索记录通过限定范围的 SQLite Library 和 `Library.modify` 事务读写。宿主在连接上附加只读的声明式策略和调用方角色，字段访问、规范化、保护和生成规则在提交时由事务检查；没有按执行创建的临时投影或写回步骤，`finish()` 成功提交后直接持久化并产生观察修订，失败回滚整个事务。试运行只验证，不提交修改。普通查询和提交不需要序列化整库，显式下载时才生成可携带的数据库文件。已有文件型资源继续使用不可变版本和原子发布。

- Chat、Env、Preset、Plugin、Temporary 和插件短生成统一通过 `AgentSession.Factory` 创建会话。工厂只接受已校验的模板。内置角色从基础插件声明的模板 Library 加载，子代理直接使用派发时解析的模板。每个回合固定一份模板快照，压缩分支继承它，预设变更从下一回合生效。角色声明身份、模型路由、存储范围、业务 Skill 和宿主权限。群像提供参与者作用域。插件短生成使用当轮内存会话和空业务工具目录。

- 新建 Room 采用预设的非空 `default_room_name` 作为初始标题。普通及群像房间中的标题更新统一交由 EnvAgent，通过 `world` Library 的 `title` 字段提交。普通未命名房间的首轮对话完成后通知 EnvAgent 命名。用户也可在世界对话中要求 EnvAgent 命名，或通过聊天设置手动命名。世界状态和标题保存在同一 `world.library` 的 `world/root` 记录中，日期、阶段等状态与标题可在同一次 `Library.modify` 事务提交，不存在单独写标题或写回投影的步骤。手动标题默认受保护：只有现有标题为空、来源为自动/默认/分支，或 Agent 角色以 `replace_manual: true` 显式确认时才会被替换；后台更新不能确认替换，但可提交同一事务里的其他字段。宿主/工作区旧快照提交时按最后基线、当前记录和请求做三方合并，互不相交的字段（包括旧缓存和标题）保留双方修改，同一字段重叠冲突时明确失败并要求刷新，不发布部分状态或观察修订。在标题提交之前显示本地化的新对话名称。显式无名分支显示本地化分支占位名称，普通重试沿用源房间标题。建议使用对话语言，约 4–12 个中日文字、3–8 个韩文音节或 2–5 个短词，适应其他书写系统。
- Session 持久化对话上下文和收件箱。每个 Session 同时最多有一个 Run，由 Agent 服务线程执行。宿主结束前台执行授权时停止运行，已记录的输入、轨迹和工具结果仍可恢复。如果中断时工具结果未知，先检查它实际产生的效果，再决定是否重新调用。
- `AgentSession` 在每次模型请求前刷新 Skill 目录，保留仍获授权的已激活技能，并用 `SessionInstructions` 生成系统提示词、技能和工具定义的变更帧。随后估算模型实际输入，判断并应用压缩，再使用同一循环处理流式响应、工具调用、转向输入、取消和保存。可继续的会话在提交后可以预生成后台检查点。单轮任务也经过请求前的用量和压缩判断。
- 后台压缩成功切换后，用摘要替换触发时的整个历史快照，只保留快照之后新增的消息。前台压缩保留尚未处理的输入。原文可通过会话历史检索或压缩归档查阅。
- 一次任务会持续处理模型回复和工具调用，直到正常完成、收到取消或发生错误。模型和工具没有按次数结束任务的固定上限。模型设置可以调低上下文窗口。留空时使用提供商上报的窗口，未上报时使用现有的回退值。单次回复上限由提供商配置决定。
- 同批调用可以并行执行。Action 的 Promise 按声明返回结果或抛出错误。等待超过五秒或收到收件箱通知时，Promise 仍保留原返回类型。旧执行日志中的延迟回执可继续查询。会话笔记按键读取，提交时只校验和写入改动的记录。压缩分支仅可读取记忆和历史，禁止用 Ripgrep 写入。
- 模型发送方法为 `AgentSession` 私有实现。压缩器调用会话提供的分支回调，通过普通会话循环和原来的模型生成检查点。临时分支复用正常分支的数据库快照，追加专用系统消息，只提供会话记忆和历史读取工具。用量估算和发送共用同一个协议请求构建器，宿主负责网络和平台 I/O。业务智能体提交任务定义与业务退出条件，运行时负责处理每个模型轮次。
- 会话创建、分支及插件读取使用 `SessionFiles` 的路径。对话和群像使用同一附件预处理及交互轮收尾。会话消息投影统一剔除内部指令变更帧和隐藏记录，插件按现有授权访问。SQLite 原始历史、模型当前上下文和用户可见记录具有各自的用途。
- 回复选区以 `{id, kind: "quote", text}` 作为消息附件，引用正文随对话、分支和导出保存。模型请求把它标记为引用资料，群像角色在收到的原消息中一并看到引用。
- 本轮模型快照同时约束请求、附件采样、工具结果裁剪和检查点。插件工具的授权同时用于生成工具目录和执行工具。轮次失败时已接收的转向输入仍会保存，群像通过 Room 消息标识避免重复投递给已消费的角色。
- Code Mode 默认启用。基础系统提示包含使用指引，第一次模型请求即可在 `exec` 中用 PsychoScript 执行 JavaScript 或可擦除类型的 TypeScript。用 `api.Skills.list()` 找到 Skill URL，将它们放入独立模型工具 `activateSkill` 的 `names` 数组，从下一次请求起使用已激活的 Skill。用 `api.Skills.inspect(url)` 查询有权访问的 Action 和 Hook。用 `api.Skills.open(url)` 打开可调用的 Skill，再从 Skill 客户端 调用 Action 或读取 Hook 字段。完整示例见 [Code Mode 指南](../plugins/codemode.md)。
- 支持 Run 级 Code Mode 虚拟机协议的宿主将 V8 isolate 的生命周期绑定到当前 Run。每次成功的 `exec` 仍保存完整 PsychoScript 快照，仅在权威快照和当前 Skill 目录一致、且解释器可安全复用时继续使用热会话。模型等待期间可以有限度地预加载与恢复，但不能执行模型代码或调用业务工具。重置时置换 Context，Run 结束时释放 isolate。不支持该协议的宿主继续使用逐次调用的独立 isolate。
- 工具失败回执包含 `diagnostic`，其中 `tool` 是实际工具名，`skill` 是当前可识别的归属，`code` 和 `phase` 表示错误类别与阶段，`next_step` 提供下一步排查建议。参数解析、Skill 未激活、权限、平台超时和插件处理函数失败使用不同诊断。原工具回执的错误和退出状态继续保留，显式取消仍会结束当前任务。

此前各入口自行创建并补配会话，技能刷新依赖调用方是否提供可选回调，单轮生成还通过空任务技能条件跳过了技能装配。当前由工厂一次性绑定能力，每轮无条件运行技能刷新。架构测试检查私有发送入口，角色矩阵测试验证工具变更后下一次请求携带相同格式的 Delta。

插件与智能体的分工由 [清单与 Skill](../plugins/skills-settings.md) 决定。插件可以接收 [Actions 与宿主事件](../plugins/runtime.md)，并通过持久化状态和卡片与智能体、用户交互。状态更新属于插件业务工具，智能体可读取和订阅授权投影。

## C# Skill 契约

房间提问使用 `api.EnsembleChats.askQuestion({question, pauseType, options:[{id, text}]})`，返回 `Task<QuestionController>`。回答只填入任务答案并解除等答；`controller.waitForAnswer()` 返回 `CustomDecision | ProvidedDecision` 并保留附件，直到调用 `controller.proceed()` 或 `controller.cancel()` 才释放问题持有。`pauseType: "visible"` 保持原有通知范围和单一路径；`"invisible"` 静默且不解除其它暂停。问答的读写权限和暂停随分支继承并重绑。EnvAgent 与 Copilot 共用生成的输入契约，仍分别检查各自的房间状态。Roslyn 根据 `[Skill]`、`[Action]`、`[Hook]` 生成绑定和强类型 Stub。调用仍经过当前回合的激活与授权检查。见[声明和测试示例](../../src/MiniRP.SkillGenerator/README.md)。

## 存储与恢复回归

在仓库根目录运行完整 Core 测试，再检查同一次运行生成的 Cobertura 报告。下面的命令适用于 PowerShell。

```powershell
$report = Join-Path $PWD "artifacts/storage-coverage.xml"
New-Item -ItemType Directory -Force -Path artifacts | Out-Null
dotnet run --project tests/MiniRP.Core.Tests -- --coverage --coverage-output-format cobertura --coverage-output $report
if ($LASTEXITCODE -ne 0) { throw "Core tests failed" }
python eng/check-storage-coverage.py $report
if ($LASTEXITCODE -ne 0) { throw "Storage coverage incomplete" }
```

检查范围包括版本块、会话存储、分支、导入导出、运行恢复和轨迹日志。缺少文件、缺少分支数据或存在未命中的执行行及条件分支时，检查会报告文件和相应的行号。覆盖率只反映插桩工具记录的路径。新增格式或授权边界时，还要在常规单测中验证恢复后的数据、父子分支隔离、取消与重开，以及拒绝异常输入后原数据保持不变。

## 启动迁移

Android 和 WebUI 收到 `ready` 才挂载工作区。宿主在此之前持续处理平台请求和回包。旧身份先按迁移日志转换，再初始化目录索引，并行转换旧房间 JSON 和历史快照。转换最多使用四个工作任务，同一预设内的房间顺序处理。房间写入 Library 后保留旧文件备份，快照逐字节验证通过后才发布块清单。用户命令可以中断空闲期的垃圾回收和归档，启动迁移不可跳过。

`storage_migration` 携带 `completed`、`total` 和 `failed`。完成计数包括已尝试但失败的项目。失败时保留原件，收到 `retry_storage_migration` 后重新扫描未完成项目。刷新页面会重放最近进度。进度达到 100% 仍需等待 `ready`。启动迁移不自动发送模型请求。

使用 `node tests/desktop-web-upgrade-smoke.mjs <桌面程序路径> --migration` 检查 320 个快照、损坏数据、刷新、重试和升级入口。Core 回归见 `StorageMigrationTests`、`RoomMigrationTests` 和 `WorkspaceIdMigrationTests`，Android 真机回归见 `StorageMigrationScreenTest`。

## Android 和 WebUI 旧预设的编辑与升级

普通聊天由核心返回的 `upgrade_required` 控制。设置、切换预设和进入预设 Agent 各自独立。查看历史不应启动模型请求，历史插件轨迹中的运行标记不能充当当前任务锁。

| 操作 | 编辑器与草稿 | 模型请求 |
| --- | --- | --- |
| 从升级页点击编辑或升级 | Android 从 Closed 进入 Opening，匹配当前请求的快照到达后进入 Open。WebUI 收到对应编辑器快照和恢复状态后再判断是否需要预填。升级只预填空白输入框，已有分支草稿、附件与用户输入优先 | 无 |
| 打开设置再返回 | 保持 Open 和当前会话草稿 | 无 |
| 返回首页、切换工作区或打开失败 | 使旧请求失效，迟到的成功、失败和取消不能修改新编辑器。打开失败恢复之前的阶段 | 无 |
| 发送可编辑的升级提示 | 使用普通消息通道，携带 `preset_upgrade`。只有受理后才清除本次草稿 | 发送一次 |
| 停止或失败后重新进入 | 展示已有记录和继续生成入口，保持暂停 | 点击继续生成后才恢复原运行 |

只有核心验证通过后才能解除普通聊天限制。回归入口为 `PresetUpgradeTest` 和真机 `PresetRecoveryTest`，包含无模型配置、设置往返、重复进入、失败恢复与损坏的历史插件库。

WebUI 中过期预设即使带有 `setup_status=draft`，也不能自动发起新建访谈。使用 `node tests/desktop-web-upgrade-smoke.mjs <桌面程序路径>` 检查升级、设置、草稿及中断恢复，追加 `--draft` 验证旧草稿。测试使用独立目录和本地模型替身，断言只有用户明确发送后才有一条升级消息，失败重进不重复填入，继续生成只发出一次 `resume_run`。

## 聊天头像与 Android 悬浮控件验收

普通聊天、群像房间及其中的各个聊天可以独立设置头像。默认头像沿用角色头像的取字和配色方式，显示名称的首字。在 Android 和桌面 WebUI 中，从右上角「更多选项」打开「聊天设置」。选择图片后预览，修改名称，验证取消不写入、保存后重开仍保留，并检查恢复默认头像。名称受限时只能修改头像。标题栏不显示当前聊天头像。切换时应保护上一个聊天，切换后核对群像切换器和气泡。

侧栏的显式分支使用本地化名称，重试变体合并到同一入口，可在原消息的重试切换控件中选择。检查侧栏聊天列表不显示头像，群像切换器与气泡仍正确显示所需图片。

Android 应用内和跨应用使用同一套悬浮控件。开启跨应用悬浮并授予「显示在其他应用上层」权限后，MiniRP 退到后台时可查看玩家在场的所有群聊。开启 Copilot 时只显示 Copilot。普通消息通知有独立开关和通知权限。分别验证只开悬浮、只开通知、两者同时开启及关闭的情况，确认切回前台时仅显示一套控件。检查展开、收起、切换和输入法动画，核对草稿能否保留。

在设备所有者账户下覆盖安装调试包和仪器测试包。记录原有权限和开关状态，确认已获准使用悬浮窗后运行跨应用测试。完成或中断后都要恢复原设置。

```powershell
$runner = "com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner"
adb shell am instrument --user 0 -w -e verifySystemOverlay true -e class com.minirp.app.EnsemblePresenceFlowTest $runner
```

## 大存档验收

普通房间的大附件回归可在 `NativeCoreTest#nativeCoreRestoresPresetAndRoomFromPortableFiles` 上指定 `-e largeRoomAttachment true`，用 16 MiB 不可压缩附件检查归档去重和恢复后的内容。

## 长会话的分页与自动加载

`TranscriptProjection` 按面板从最新记录向前分页。`before` 是不透明游标，只能用于当前预设、房间、聊天和面板的同一代记录。切换会话后丢弃旧响应。底层存储见[活动房间与迁移](workspace-identifiers.md)。

WebUI 每页最多投影 80 个块，群像聊天只投影消息。滚动到上沿附近、视口变大或上一页返回后重新检查位置。空页和重叠页只要游标前进就能继续加载。失败或游标循环时停止并提供重试。侧栏在接近底部时自动显示下一批会话。

Android 普通房间先扩展本地显示窗口，再用 `transcript_page` 获取较早的记录。每页目标为 80 个块，聊天页可在用户或系统输入处断开。为保留子智能体历史或定位切换后的分支，首次投影可能更大。这个页长不限制群像聊天。已归档的群像聊天复用 `TraceLog` 的自动加载，在接近顶部时通过 `ensemble_archive` 获取上一页。

在仓库根目录运行 WebUI 回归，验证快滑、阅读位置、切换和失败重试。Android 真机步骤见[验证 Android 改动](../android/testing.md)。

```sh
node tests/conversation-opening-web.mjs
node tests/transcript-pagination-web.mjs
node tests/retry-history-web.mjs
node tests/desktop-transcript-smoke.mjs
```
