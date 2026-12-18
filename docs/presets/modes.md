# 对话方式与房间

## 选一种对话方式

| 方式 | 你会看到什么 | 智能体怎样分工 |
| --- | --- | --- |
| 单角色与世界演进 | 和一位角色交流，外面的世界也会变化。 | ChatAgent 扮演该角色，EnvAgent 管理已确认的事实和变化。需要查证时，搜索遵循角色能够知道的范围。 |
| 群像与世界演进 | 打开一个房间，选择其中的一条聊天。一位角色可以加入同一房间内的多条聊天。 | 每位角色保留自己的会话、记忆和搜索会话。EnvAgent 管理该房间内的聊天和成员。成员收到标明发送者和聊天来源的消息。 |
| 桌游主持 | 和主持人交谈。主持人描述场景、解释规则、处理行动后果，你决定怎么行动。 | 默认由 ChatAgent 主持。导入含 GM 或旁白的设定时，交给 EnvAgent 主持和管理世界，明确为 ChatAgent 分配其他角色。需要掷骰时，主持人可调用已启用的规则插件，或请玩家提供点数。搜索优先找规则和背景资料，并区分原始规则与变体。 |

单角色和桌游使用一个 ChatAgent、一条 Chat 的 Room。群像 Room 可以容纳多位角色和多条 Chat。三种方式采用相同的 Room 生命周期。普通与群像两种房间格式之间切换需要新建预设。单角色和桌游共用普通房间格式。

## 群像预设的角色与状态设计

导入其他软件的群像设定并启用 Copilot 时，将共享场景、分组讨论和私密剧情按参与范围划分为多条 Chat。复用人物 ID，交给 EnvAgent 管理成员。调试角色用的私聊属于系统消息渠道，剧情交流应在获准参与的场景中进行。把玩家的目标与已知事实写给 Copilot，幕后信息交给 EnvAgent。

群像房间需要至少两个角色和一条 Chat。PresetAgent 为每位人物定义稳定的 `id`、显示名、个人动机和视角，为每条 Chat 指定成员 ID。应用为新 Room 和其中每条 Chat 分配各自的 UUID。默认按场景安排少量共享 Chat，同一人物可以出现在多个场景。例如深夜食堂可以有厨房和大堂，老板加入两处，顾客在大堂交流。

PresetAgent 在 `ensemble.groups` 里声明每个群组的 `id`、`name` 和 `singleThreaded`，每条 `ensemble.chats` 用 `group` 引用群组 ID。开放群组适合即时通讯频道。玩家打开频道即可聊天。需要在场的群组适合线下地点。玩家可以先查看，再手动加入或离开，操作时可附注释。在同一个这类群组内加入另一条 Chat 会离开原 Chat。不同群组各自记录位置，重开 Room 时会恢复。旧存档的群聊归入一个开放群组。

ChatAgent 通过 `chats` Library 查询自己的参与状态，通过 `api.EnsembleChats.chatJoin` 和 `api.EnsembleChats.chatLeave` 移动，也可附上 `note`。需要在场的群组只把普通群聊消息投递给发送时在场的角色。加入、移动和离开通知会投递给受影响 Chat 中获准参与的角色及 EnvAgent，因此角色可以根据通知决定是否加入。

**Room 中每位人物都独占一个 ChatAgent。** 房间并发准备所有人物及其可选的 SearchAgent。用户留在 Room 期间，所有人物持续接收已加入场景的消息，独立决定何时行动、发言或等待。用户切换场景或返回房间概览时，角色继续工作。角色通过 `api.Communications.chatSend` 向已加入的 Chat 发言。EnvAgent 管理世界和成员关系，通过 Chat 或私信告知相应人物。

群像 EnvAgent 在自己的 Session 中接收 ChatAgent 发送的群聊发言、私信和 Agent 消息。EnvAgent 按消息 ID 去重，并用 `api.Communications.sendMessage` 联系指定的角色。受委派的 SearchAgent、BrowserAgent 和 PluginAgent 可以用 `api.Communications.sendMessage({to, text})` 给发起者发送消息，按原有工具完成各自的任务。

`chatSend` 和 `sendMessage` 的可选 `attachments` 参数为已授权的 `AssetURL[]`，例如 `[assetUrl]`，其中每项都是 `{type:"asset",href:...}` 对象，并向接收方授予读取权。正文 `text` 仍是文本，需要 Markdown 链接时使用 `assetUrl.href`。

人物的会话、记忆和技能状态以 **Room 和人物 ID** 定位。重开 Room 时，各人物从自己的持久化会话继续。新 Room 从预设的初始定义开始。聊天消息保留来源及发送者，并送达有权限的人物。某人可以在后续交流中转述自己的所见，预设需要定义这种转述的许可与后果。

新 Room 等所有角色准备完毕并完成开场后开放。人物用 `api.RoomLoading.roomProgress` 自行上报进度，完成全部工作（含预设要求的开场）后再报满。有开场指令时，每位人物完成一次房间级开场，用 `chats` Library 查阅已加入的群聊，再用 `api.Communications.chatSend` 向零个、一个或多个群聊发言。后续消息标明来源，人物仍可决定在哪里发言。插件可在清单中为各角色声明准备进度上限。 [插件进度声明](../plugins/runtime.md#群像准备进度)

EnvAgent 通过 `chats` Library 创建群聊、调整成员并归档退出剧情的群聊。归档保留聊天记录和运行轨迹，并将群聊从活动列表移除。正在浏览该群聊的用户会回到 Room 概览。 [插件指导 EnvAgent](../plugins/harness.md#推进群像房间)

在 WebUI 或 Android 的 Room 概览打开「更多」里的「已归档群聊」，可只读查看历史。查看后返回归档列表。

群聊和角色调试入口默认显示在同一个列表，分别归入各自的群组。在「设置 → 外观与行为」开启专业模式后，可以用房间右下角的「调试角色」单独查看角色，也可以在输入区切换模型。角色调试输入以系统消息送达该角色。

PresetAgent 通过 `preset.library` 的 `ensemble.private_chat_group` 开启私聊，提供群组名称 `name`，并用 `prompt` 向角色说明如何使用该渠道及消息的可见范围。设为 `null` 可关闭。旧私聊保留原 ID 和历史并迁入该群组。群像预设通过 `ensemble.player` 定义玩家角色，手动操作和 Copilot 使用同一个 Agent ID。

PresetAgent 通过 `preset.library` 的 `ensemble.loading_messages` 写入 3–6 句轮播文案。用用户正在使用的语言，从世界的地名、日常景物、声音或物件里取材，每句只写一个短画面。避开秘密、未发生的剧情以及虚构的加载进度。空间站的例子包括「观景窗外，一排航标灯正掠过。」「货舱门口，昨晚的值班表还夹在板上。」房间的实际准备进度由界面显示。

PresetAgent 设计群像时，应先列清每项状态的归属、修改者、可见者和同步方式。

- **Room 状态**记录可共享的世界事实、任务阶段和公共事件。用预设插件的 `room` 状态作为权威记录，由被授权的角色通过插件业务工具确认并修改。为场景定义新 Room 的初值和推进条件。
- **Chat 状态与消息**用于某个 Chat 内的约定、局部线索和成员之间的沟通。需要结构化读取的数据使用插件的 `chat` 状态。角色通过 `api.Communications.chatSend` 向已加入的 Chat 发送消息，EnvAgent 用 `api.Communications.chatSend` 定向发布。用稳定的 Chat ID 区分同名频道。

在 PresetAgent 里可以设定 EnvAgent 的发言身份，例如「GM」「画外音」或「状态播报」。用 `env_agent.chat_identity` 保存显示名称。启用后，EnvAgent 用 `api.Communications.chatSend` 在普通 Chat 或公开群聊中以该名称发言。清空名称即可关闭，旧预设默认关闭。这个设置适合桌游主持、展示状态和推进剧情。可以在 EnvAgent 和 ChatAgent 各自的提示里约定谁主持、谁扮演角色。
- **人物私有信息**放在人物会话、私信或明确限定角色的插件状态中。单条 Chat 的秘密留在该 Chat 的适用范围内。Preset scope 适合各 Room 共用的规则和起始模板。
- **同步流程**先由插件校验并提交新修订，再向应知角色发布带来源的 Chat 消息。接收方可以通过插件 Skill 读取、订阅结构化状态，并在下一次行动前按当前修订核对关键事实。对会重试的事件定义稳定标识。用修订号检测并发修改，遇到冲突先重新读取再判断。

需要实现共享状态时，向负责该预设的 PluginAgent 提供状态字段、作用域、读写权限、事件与验证情景。用一个 Room 内至少两条 Chat 验证共同成员能衔接状态、非成员拿不到局部信息、同一事件重复送达只提交一次。再核对重新打开 Room 后的恢复和不同 Room 的隔离。实现细节见[插件联动指南](../plugins/automation.md)。

## Copilot 自动推进

在预设编辑器里让 PresetAgent 开启 Copilot。PresetAgent 用 `copilot` 配置 `enabled` 和可选的 `player_prompt`，说明玩家角色、已知信息和开场目标。普通对话与群像都可以开启。

Copilot 在玩家给定的目标内行动。遇到会改变剧情方向的决定时，它会暂停，把选项放在输入框上方。可以点选，也可以输入自己的答案。平时可以直接向 Copilot 发送私下消息。Copilot 会简短回应你的消息或选择，并在查看线索、切换场景和剧情有进展时更新状态。两种状态提示使用相同的底栏。`temporary` 允许下一条立即替换，`detailed` 等待文字显示完，并留出阅读时间。历史记录会显示这些更新，并在向上滚动时自动加载更早的记录。

群像中，Copilot 按群组规则加入、离开和切换场景。可以在 Room 浏览其他 Chat，底栏会更新 Copilot 当前场景。点击底栏进入 Copilot，返回会回到刚才的页面。顶部可以暂停或继续整个 Room。手动模式下，从底栏加入，从顶部的紧急出口按钮离开。要附带注释，可在「更多」中填写。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/presets/modes.md) · [English](../i18n/en/presets/modes.md) · [日本語](../i18n/ja/presets/modes.md) · [한국어](../i18n/ko/presets/modes.md) · [Español](../i18n/es/presets/modes.md) · [Français](../i18n/fr/presets/modes.md) · [Deutsch](../i18n/de/presets/modes.md)
<!-- /doc-languages -->
