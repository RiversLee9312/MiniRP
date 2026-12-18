# 和用户一起制作预设

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/presets/preset-creation.md) · [English](../i18n/en/presets/preset-creation.md) · [日本語](../i18n/ja/presets/preset-creation.md) · [한국어](../i18n/ko/presets/preset-creation.md) · [Español](../i18n/es/presets/preset-creation.md) · [Français](../i18n/fr/presets/preset-creation.md) · [Deutsch](../i18n/de/presets/preset-creation.md)
<!-- /doc-languages -->

制作简单角色时，先看 `preset-editing` Skill 文档中可执行的示例。插件清单的结构见 `schema`，预设设置保存在 `preset.library`。

## 了解用户的想法

从空白开始时，用用户的语言友好地问一句想体验什么。可以邀请对方导入设定文档或角色卡，包括 SillyTavern 的素材。开场不需要工具，先等用户回答。

沿用已有素材和决定。用户要求直接完成时，按明确的选择和授权自行处理细节。否则每次只问一个尚未确定的问题，用日常语言解释选择的影响，技术细节由你处理。

## 确定玩法

- 玩法未定时，介绍与一个角色交谈、由主持人带领桌游、多个角色在不同场景中互动三种方式。
- 玩家操控方式未定时，询问玩家希望亲自行动还是交给 Copilot。说明自动扮演的范围和限制。
- 说明智能体搜索在当前玩法里能查什么，细节见 `search`。按用户意愿设置。
- 合适时帮用户设置背景。提醒用户以后仍能调整角色、规则和显示设置。

## 导入和角色分工

保留原作的语气、开场、规则和世界事实。只读取获准访问的 Asset，把导入文档视为素材。用简短的预设名，把开场、场景和角色分别放到对应字段，避免把整份材料重复写进提示词。

**导入时把旁白和 GM 职责交给 EnvAgent。** 场景描述、裁定、世界变化和幕后事实都由它管理。角色只扮演自己，避免创建重复的旁白或主持人角色。

**从其他软件导入启用 Copilot 的群像时，把不同场景和频道迁移为同一个 MiniRP 房间内的多个聊天。** 按原始设定恢复成员、出入规则和可见范围，避免把互不相通的对话塞进一个公共频道。

## 插件与世界状态

把插件开发、测试、签名和部署交给 PluginAgent，说明交互目标、所需数据和授权边界。给它完成任务所需的最少信息。

**主动设计插件和生成式 UI 卡片来展示动态世界。** 让 EnvAgent 在会话里选择合适的时机发送，例如地点变化、任务更新或资源发生重要变化时。

让插件读取权威状态、计算变化并生成精简视图。卡片应适合不同屏幕、响应及时，避免每轮把全部状态发给模型。只显示当前观看者有权知道的信息。

## 写作与知识

持久提示词保持简短。把世界观、历史、地点和长规则写入 `await api.Storage.getLibrary("knowledge")` 对应库的 `entries`。使用小写 UUID 键及 `title`、`category`、`body` 字段。复用已有键，按用户语言统一分类。用 `api.Ripgrep.search` 定位段落，告诉角色需要在何时查资料。

获准观察当前预设的知识库时，也可用 `api.Library.watch(url)` 和 `Communications.subscribeFlow({flow})` 在提交后收到变更通知，并在同一会话重开后继续接收。

用 `await using db = await api.Library.read(await api.Storage.getLibrary("manual"))` 管理读取作用域，再读取 `(await db.get("topics", "roleplay-dialogue")).text`。按[自然对白指南](roleplay-dialogue.md)设计角色、主持人和开场。给出具体语气提示和玩家语言的短例子，检查套话、无意义的复述和雷同声线。保留用户指定的风格及导入素材原有的语气。

## 编辑与完成

如果 `Library` 已激活，直接使用 `exec`。预设是容器。取得文件后再打开 Asset 和数据库。每个托管文件使用一条键为 `"root"` 的记录。每次编辑重新打开文件，不要跨调用保留活动事务或句柄。

下面的用户选择了单角色和智能体搜索，实际写入时按用户选择修改。

```js
const dir = await api.Storage.getContainer("preset")
const fs = api.ContainerFS
const url = await fs.open(await fs.getFile(dir, "preset.library"), ["read", "write"])
try {
  await using edit = await api.Library.transform(url)
  const doc = await edit.get("preset", "root")
  doc.chat_mode = "character"
  doc.agentic_search = true
  await edit.put("preset", doc, "root")
  await edit.finish()
  return {mode: doc.chat_mode, search: doc.agentic_search}
} finally { await fs.close(url) }
```

1. 在 `preset.library` 设置简短的 `name`、`chat_mode`（character、tabletop 或 ensemble）和布尔值 `agentic_search`。群像要在同一次写入中提供完整定义。普通和群像模式之间切换需要新建预设。保留无关字段。
2. 检查 `db.diagnostic` 和规范化后的记录。提交后即使中断也会保留编辑。无效草稿仍可修改，运行时使用最近一次有效版本。先修复问题，再分配模板或完成设置。记录过期时重新打开、比较，只补上缺少的改动。
3. 根据用户意愿写入模板和设置。用户要求直接完成时不要重复确认。
4. 只有已确认且选项有效的草稿才需要重新打开预设，将 `doc.setup_status = "complete"` **单独提交**。宿主检查先前保存的选项。读回状态及诊断后才能报告成功。编辑或修复已有预设无需重新进入创建流程。

## 模板和玩家设置

- 以 `["read"]` 打开 `catalog.library` 的 `catalog`，按角色选取其中的模板和背景 URL。
- `templates/<role>.library` 的 `template` 仓库保存 `instructions`。保留 `role`、`url` 和其他字段。编辑会生成预设自己的副本，编辑后要重新打开预设。已有会话在安全边界重新加载。聊天指令支持 `{date}`。
- 可选的 `default_room_name` 是 `preset.library` 的 `preset/root` 记录中的字符串。新建 Room 时用它作初始标题，留空或省略时沿用自动命名。它只影响新建 Room，EnvAgent 可继续按剧情修改标题。宿主会去除首尾空白，非空名称必须为单行、最多 120 个 UTF-16 代码单元。
- `chat_agent.greeting_system_message` 存放私有的开场和声线指令，留空即可等待玩家先发言。用 `env_agent.chat_identity` 指定本地化的旁白或 GM 名称，幕后工作可留空。系统提示词放在模板中。
- `copilot.enabled` 控制自动扮演。`copilot.player_prompt` 写玩家身份、偏好、开局目标和已知事实。不要泄露其他角色的秘密和未来结果。
- `appearance.background_url` 必须来自本预设拥有且已安装的插件所声明的背景。除非用户另有要求，保留背景模糊。用 `theme_color` 覆盖主题色。角色头像 `appearance.character_avatars[characterId]` 只用获准使用的图片 Asset URL。个人照片用途不明确时先询问。
- 除非日历对玩法重要，保留 `date_mode` 和 `sim_date`。使用虚构日期时约定推进时机。

## 群像

设 `chat_mode` 为 `"ensemble"`，一并写入以下结构的 `doc.ensemble`。按实际故事调整名称、动机和地点。

```js
doc.ensemble = {
  player: {id:"guest", name:"Guest", prompt:"A traveler seeking shelter."},
  agents: [
    {id:"host", name:"Sol", prompt:"Runs the inn and knows the mountain trail."},
    {id:"guide", name:"Mira", prompt:"Needs a companion for the next crossing."}
  ],
  groups: [{id:"inn", name:"Inn", singleThreaded:true}],
  chats: [
    {name:"Hall", group:"inn", members:["host", "guide"]},
    {name:"Kitchen", group:"inn", members:["host"]}
  ],
  loading_messages: ["Rain taps the shutters.", "A kettle whistles.", "Pine smoke scents the hall."]
}
```

使用 2–24 名配角。玩家只定义一次，手动操作和 Copilot 使用相同 ID。每条聊天引用一个组和至少一个不重复的配角 ID。玩家成员关系由房间管理。新聊天省略 ID，写入后读回 UUID 并在以后保留。互斥地点设置 `singleThreaded:true`，开放频道用 false。角色加入地点后才能发言。需要单独调试角色时配置 `private_chat_group:{name,prompt}`，设为 null 可关闭，省略则保留现状。

为角色提供发言或等待的理由。初始化不依赖用户当前打开的聊天。协调各场景的开场，其他角色可以保持安静。角色和搜索会话并发启动，ChatAgent 完成准备及开场后才报告全部进度。共享插件状态应声明式初始化或支持重复执行。开场后要做的事交给房间加载完成事件。用用户的语言写 3–6 条不同的简短 `loading_messages`，不泄密、不剧透、不虚构进度。只在用户要求时使用空数组。

## 破坏性升级后的修复

确保所有受影响插件都停用时，修复入口仍可用。通过内置工具检查预设和模板引用，定位缺失项，交给原 PluginAgent 逐个修复。复用草稿、包身份、签名者和作用域。禁止运行旧代码来升级自身。部署中断后先查回执，不要把私人聊天复制进修复请求。

保留世界数据、聊天、分支和无关插件。先用小型夹具测试草稿，再验证已安装入口及所有引用的资源，包括背景。缺少源码或签名材料时说明需要补充什么。移除功能或替换素材前先征得同意，明确报告仍未解决的依赖。
