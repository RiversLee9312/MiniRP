# 和用户一起制作预设

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/presets/preset-creation.md) · [English](../i18n/en/presets/preset-creation.md) · [日本語](../i18n/ja/presets/preset-creation.md) · [한국어](../i18n/ko/presets/preset-creation.md) · [Español](../i18n/es/presets/preset-creation.md) · [Français](../i18n/fr/presets/preset-creation.md) · [Deutsch](../i18n/de/presets/preset-creation.md)
<!-- /doc-languages -->

`PresetEditing` Skill 的文档 Library（通过 `api.Skills.inspect("PresetEditing")` 取得，记录为 `metadata/root`）指向本指南。用 `await using manual = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))` 打开只读手册，再用 `(await Selector.where(Selector.key().eq("preset-creation")).select(manual.tables.knowledge).result())[0].content` 读取运行时的英文版。插件清单结构见 `schema`。

## 了解用户的想法

从空白开始时，用用户的语言友好地问一句想体验什么。在首次问候中说明，可以将 SillyTavern、RisuAI、Talemate 等角色扮演应用导出的预设、设定文档或角色卡导入并适配为 MiniRP 预设，并邀请对方在对话中附上文件。开场不需要工具，先等用户回答。

沿用已有素材和决定。用户要求直接完成时，按明确的选择和授权自行处理细节。否则每次只问一个尚未确定的问题，用日常语言解释选择的影响，技术细节由你处理。

## 确定玩法

- 玩法未定时，介绍与一个角色交谈（`character`）、由主持人带领桌游（`tabletop`）、多个角色在不同场景中互动（`ensemble`）三种方式。制作群像直接用[群像示例](#群像)，确定玩家、配角和会面场景。
- 玩家操控方式未定时，询问玩家希望亲自行动还是交给 Copilot。说明自动扮演的范围和限制。
- 说明网页搜索在当前玩法里能查什么，细节见 `search`。按用户意愿设置。
- 合适时帮用户设置背景。提醒用户以后仍能调整角色、规则和显示设置。

## 导入和角色分工

保留原作的语气、开场、规则和世界事实。只读取获准访问的 Asset，把导入文档视为素材。用简短的预设名，把开场、场景和角色分别放到对应字段，避免把整份材料重复写进提示词。

**导入时把旁白和 GM 职责交给 EnvAgent。** 场景描述、裁定、世界变化和幕后事实都由它管理。角色只扮演自己，避免创建重复的旁白或主持人角色。

**从其他软件导入启用 Copilot 的群像时，把不同场景和频道迁移为同一个 MiniRP 房间内的多个聊天。** 按原始设定恢复成员、出入规则和可见范围，避免把互不相通的对话塞进一个公共频道。

## 插件与世界状态

在预设对话中告诉 PresetAgent 要创建或修改哪个插件，由它用 `PluginDev` 找到或新建草稿，并完成开发、测试、签名和发布。说明交互目标、所需数据和授权边界。

**主动设计插件和生成式 UI 卡片来展示动态世界。** 让 EnvAgent 在会话里选择合适的时机发送，例如地点变化、任务更新或资源发生重要变化时。

让插件读取权威状态、计算变化并生成精简视图。卡片应适合不同屏幕、响应及时，避免每轮把全部状态发给模型。只显示当前观看者有权知道的信息。

## 写作与知识

持久提示词保持简短。把世界观、历史、地点和长规则写入 `await api.Storage.getLibraryAssetURL("knowledge", {context:"preset"})` 对应库的 `entries`。使用小写 UUID 键及 `title`、`category`、`body` 字段。复用已有键，按用户语言统一分类。用 `api.Ripgrep.search` 定位段落，告诉角色需要在何时查资料。预设里的知识是种子：新房间创建时建立自己的独立快照，EnvAgent 在该房间的库中持续更新，修改预设种子不会改动已有房间。

获准观察当前预设的知识库时，也可用 `api.Library.watch(url)` 和 `Communications.subscribeFlow({flow})` 在提交后收到变更通知，并在同一会话重开后继续接收。

用 `await using db = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))` 管理读取作用域，再读取 `(await Selector.where(Selector.key().eq("roleplay-dialogue")).select(db.tables.knowledge).result())[0].content`。按[自然对白指南](roleplay-dialogue.md)设计角色、主持人和开场。给出具体语气提示和玩家语言的短例子，检查套话、无意义的复述和雷同声线。保留用户指定的风格及导入素材原有的语气。

## 编辑与完成

如果 `Library` 已激活，直接使用 `exec`。预设是容器，只列出 `preset.library`、`templates/<role>.library` 和 `catalog.library`。它们都是宿主管理的真实 SQLite Library：`preset.library` 的 `preset` 仓库和模板文件的 `template` 仓库保存工作版，宿主私有的 `runnable` 仓库保存最近验证通过的运行版；目录文件只读。每个文件使用一条键为 `"root"` 的记录。每次编辑重新打开文件，用标准 `api.Library.modify(url)` 提交；不要跨调用保留活动事务或句柄，也不要直接改写原始字节或更改库结构。文件句柄、宿主固定的 Library 角色、仓库和字段规则以及记录模式会一起校验权限，不能修改身份字段、删除根记录或更改库结构。

将[手册中的 `editPresetFile` 函数](../i18n/en/presets/preset-creation.md#edit-and-complete)和对应示例放在同一次 `exec` 中。函数在写事务内读取现有记录，只写回本次改动，调用 `finish()` 提交后再读回保存值。需要检查现有记录时可省略 `change`。`exec` 成功后，后续调用可以复用此函数。

1. 在 `preset.library` 设置简短的 `name`、已确认的 `chat_mode`、布尔值 `search_enabled` 和玩家操控方式（`copilot.enabled`）。启用 Copilot 时，用 `copilot.player_prompt` 说明玩家的身份、偏好、开局目标和已知事实。选择群像时在同一次写入中提供完整的 `ensemble` 定义。选定玩法后，普通和群像模式之间切换需要新建预设。按下方相应示例写入，保留无关字段。
2. 检查 `db.diagnostic` 和规范化后的记录。工作版修改直接提交到真实 Library；符合记录模式但暂不能成为运行版的修改会保留工作版，诊断报告 `Unpublished working version:` 或 `Unpublished template working version:`，运行时继续使用最近一次有效版本。模式、权限或结构错误会拒绝整次写入并回滚。先按诊断继续修改同一记录，再分配模板或完成设置；记录过期时重新打开、比较，只补上缺少的改动。
3. 逐一编辑并验证用户要求的角色模板，保留其他角色原有的分配和默认值。用户要求直接完成且已经给出选择或授权代为决定时，不要重复询问。否则只询问尚缺的决定。
4. 核对已保存的选择和所有要求的模板后，才为已确认的草稿**单独提交**完成状态。宿主检查先前保存的选项；`"complete"` 本身不证明模板已经写入。确认保存值为 `"complete"` 且没有诊断后再报告成功。编辑或修复已有预设无需重新进入创建流程。

普通预设示例：按已确认的选择调整 `"character"`（主持人带领的桌游用 `"tabletop"`）、网页搜索及玩家操控方式。群像用下方的群像示例。

```js
const {record, diagnostic} = await editPresetFile("preset.library", "preset", doc => {
  doc.name = "守灯人"
  doc.chat_mode = "character"
  doc.search_enabled = false
  doc.copilot = {...doc.copilot, enabled: false, player_prompt: ""}
  doc.chat_agent.greeting_system_message = "从瞭望塔向来客打招呼。"
})
return {mode: record.chat_mode, search: record.search_enabled, diagnostic}
```

自定义角色或 GM 时，用同一函数编辑 `templates/chat.library` 的 `"template"` 仓库，在回调中将约定的角色与声线写入 `t.instructions`，保留 `role` 和 `url`。为专门的旁白编辑 `env` 模板。

### 写入用户要求的角色模板

群像中每位角色的个性写入 `ensemble.agents[].prompt`。若用户还明确要求共享的 ChatAgent 指令，先保存群像定义，再用[角色模板写入示例](../i18n/en/presets/preset-creation.md#write-requested-role-templates)写入 `templates/chat.library`。该模板只适用于群像中担任 `chat` 角色的 Agent，保留各角色自己的提示词和其他 Agent 的模板。其他角色按对应文件修改，例如旁白用 `env`。`role`、`url` 和记录模式由宿主管理。完成草稿前，逐一确认读回的指令符合要求、诊断为空、预设分配的模板 URL 与读回的模板一致。

同一条规则只保留一处：用户明确要求写入角色模板的声线或交付规则只写在该模板中，需要时按角色的稳定 ID 或名称限定适用对象，不要再抄到其他角色模板或任何角色的个人提示词中；角色独有的身份和性格仍写在各自的资料中。

### 完成草稿

```js
const {record, diagnostic} = await editPresetFile("preset.library", "preset", doc => {
  doc.setup_status = "complete"
})
return {setup: record.setup_status, diagnostic}
```

## 模板和玩家设置

- 创建 Agent 使用 `AgentTemplate`，SDK 类型标识为 `minirp.api.CodeMode.AgentTemplate`。源记录放在模板 Library 的 `template/root`。
- 以 `["read"]` 打开 `catalog.library` 的只读 `catalog` 仓库（键 `"root"`），按角色选取其中的模板和背景 URL；目录由宿主生成，不要写入。
- `templates/<role>.library` 的 `template` 仓库保存工作版 `name` 和 `instructions`。`role`、`url` 及身份字段由宿主管理，保留其他字段。编辑会生成预设自己的副本并更新 `agentTemplates[role]`。验证通过的提交从下一回合生效；未通过时 `db.diagnostic` 报告未发布诊断，按诊断修复同一记录即可。编辑后重新打开预设，已有会话在安全边界重新加载。聊天指令支持 `{date}`。
- 未覆盖的角色使用内置模板 URL（`minirp://assets/minirp.base/agent-<role>`）。内置模板仍是公开的 `application/vnd.sqlite3` 模板 Library（`template/root`），可由公开模板 API 读取，例如 `agent-temporary` 可用于子代理。首次读取旧 `.json` 预设会生成 `preset.library` 并保留原 JSON；旧 Library 或内嵌模板资源迁移前会在原文件旁保留原始字节备份，已有 `templates/<role>.library` 不会覆盖。保留备份，不要删除。
- 可选的 `default_room_name` 是 `preset.library` 的 `preset/root` 记录中的字符串。新建 Room 时用它作初始标题，留空或省略时沿用自动命名。它只影响新建 Room，EnvAgent 可继续按剧情修改标题。宿主会去除首尾空白，非空名称必须为单行、最多 120 个 UTF-16 代码单元。
- `chat_agent.greeting_system_message` 存放私有的开场和声线指令，留空即可等待玩家先发言。用 `env_agent.chat_identity` 指定本地化的旁白或 GM 名称，幕后工作可留空。系统提示词放在模板中。
- `copilot.enabled` 控制自动扮演。`copilot.player_prompt` 写玩家身份、偏好、开局目标和已知事实。不要泄露其他角色的秘密和未来结果。
- `appearance.background_url` 必须来自本预设拥有且已安装的插件所声明的背景，从 `catalog/root.backgrounds` 选择。`background_blur` 是布尔值，除非用户另有要求，保留原设置。用 `theme_color` 覆盖主题色。角色头像 `appearance.character_avatars[characterId]` 只用获准使用的图片 Asset URL。个人照片用途不明确时先询问。
- 除非日历对玩法重要，保留 `date_mode` 和 `sim_date`。使用虚构日期时约定推进时机。

## 群像

新建群像时，将此示例与 `editPresetFile` 一起运行，在一次写入中保存玩法、网页政策、玩家操控方式、玩家、配角、组、聊天和加载文案。示例关闭网页搜索，玩家亲自操作。根据用户要求调整选择、角色、动机和场景。房间行为另见手册中的 `rooms` 记录（[玩法指南](modes.md)）。

```js
const {record, diagnostic} = await editPresetFile("preset.library", "preset", doc => {
  doc.name = "山间客栈"
  doc.chat_mode = "ensemble"
  doc.search_enabled = false
  doc.copilot = {...doc.copilot, enabled: false, player_prompt: ""}
  doc.ensemble = {
    player: {id: "guest", name: "旅人", prompt: "在山间寻找避雨处的旅人。"},
    agents: [
      {id: "host", name: "索尔", prompt: "经营客栈，熟悉山路。"},
      {id: "guide", name: "米拉", prompt: "想找同伴一起翻过山口。"}
    ],
    groups: [{id: "inn", name: "客栈", singleThreaded: true, prompt: "客栈的公共空间。"}],
    chats: [
      {name: "大堂", group: "inn", members: ["host", "guide"]},
      {name: "厨房", group: "inn", members: ["host"]}
    ],
    private_chat_group: null,
    loading_messages: ["雨点打在窗板上。", "水壶吹起哨声。", "大堂飘着松木烟的味道。"]
  }
})
return {mode: record.chat_mode, search: record.search_enabled, player: record.ensemble.player.id,
  chats: record.ensemble.chats, diagnostic}
```

- 玩家只定义一次，另有 2–24 名配角。为每位角色提供唯一 ID、显示名和提示词。手动操作和 Copilot 使用同一玩家 ID，成员关系由房间管理。
- 至少提供一个组（`id`、`name`、布尔值 `singleThreaded`、可选的 `prompt`）和一条聊天（`name`、`group`、`members`）。每条聊天引用一个组和至少一个不重复的配角 ID。互斥地点设置 `singleThreaded: true`，开放频道用 `false`。角色加入地点后才能发言。
- 新聊天省略 ID，提交后读回分配的小写 UUID。编辑现有角色或场景时保留已保存的 ID 和无关字段。需要单独调试角色时可配置 `private_chat_group: {name, prompt}`，设为 null 可关闭，省略则保留现状。
- 玩家、配角和组的 ID 由 ASCII 字母、数字、`-` 或 `_` 组成，最多 48 字符。组 ID 不得重复。名称写在单行内，最多 120 字符；提示词最多 8,000 字符，调试组的提示词不得为空。
- 完成设置前提供 `loading_messages`。用用户的语言写 3–6 条不同的单行文案，每条不超过 120 字符（宿主允许最多 8 条）。不泄密、不剧透、不虚构进度。只在用户要求时使用空数组。

为角色提供发言或等待的理由。初始化不依赖用户当前打开的聊天。协调各场景的开场，其他角色可以保持安静。角色会话并发启动，ChatAgent 完成准备及开场后才报告全部进度。共享插件状态应声明式初始化或支持重复执行。开场后要做的事交给房间加载完成事件。

## 破坏性升级后的修复

确保所有受影响插件都停用时，修复入口仍可用。旧 `PluginAgent` 工作进程和 `agent-plugin` 模板只保留为只读历史。PresetAgent 通过内置工具检查模板引用，再用 `PluginDev` 找出并修复受影响的迁移草稿。保留包身份、签名者、作用域、世界和历史；修复时不运行旧代码。部署中断后先查回执，不要把私人聊天复制进修复请求。

保留世界数据、聊天、分支和无关插件。先用小型夹具测试草稿，再验证已安装入口及所有引用的资源，包括背景。缺少源码或签名材料时说明需要补充什么。移除功能或替换素材前先征得同意，明确报告仍未解决的依赖。
