# Library 与容器文件

使用 `api.Storage.listLibraries()` 查询可用库与参数化查询。把对应的 `kind`、`scope` 传给 `getLibrary`，返回 AssetURL。提供者支持观察时，`Library.watch(url)` 发出已提交的变更。收到后用 `read` 重新读取。可恢复的 Flow 可通过 `Communications.subscribeFlow({flow})` 投递到 Inbox。

## 从 URL 读取一条记录

用 `await api.Storage.listLibraries()` 查看当前获准的 Library、查询范围和可用操作。`await api.Storage.getLibrary(kind, scope)` 返回 AssetURL。把它交给 `await api.Library.read(url)`，再用 `await scope.get(仓库名, 键)` 读取值。

在 Agent 的 Code Mode 中，如果 `Library` 尚未激活，把目录返回的 Skill URL 传给 `activateSkill`。下面的 `exec` 示例从目录中读取开发指南的章节标题。需要正文时再用 `await manual.get("topics", key)` 读取对应记录。

```js
await using manual = await api.Library.read(await api.Storage.getLibrary("manual"))
  const topics = await manual.get("index", "root")
  return topics.find(t => t.key === "development").sections
```

| 使用场景 | 入口 | 数据位置 |
| --- | --- | --- |
| Agent 阅读手册 | `getLibrary("manual")` | `topics` 仓库以主题文本为键，含 `text` 和 `assetUrl` |
| Agent 查插件知识目录 | `getLibrary("catalog")` | `entries` 仓库以 AssetURL 对象为键 |
| Agent 查看房间或聊天 | `getLibrary("world")` 或 `getLibrary("chats", scope)` | 依角色与房间授权开放 |
| PresetAgent 编辑当前插件项目 | `getContainer("pluginDraft")` | 用 `PluginDev.projectOpen` 打开已有草稿，或用 `projectCreate` 新建；通过 ContainerFS 打开 `manifest.library`，仓库 `manifest`，键 `root` |
| 插件访问业务数据 | `getContainer("plugin", scope)` | 通过 ContainerFS 打开自己的文件 |
| 插件读取会话视图 | `getLibrary("sessions", {view:"rooms"})` | `records` 仓库，受清单权限和预设范围限制 |

表中定位方法均属于 `api.Storage`。插件允许的 Library 类型为 `state` 和 `sessions`。Agent 的 `manual`、`history`、`searchCache` 等入口按当前会话授权；旧 `research` 地址继续只读兼容。用 `db.objectStoreNames` 检查仓库，用 `await db.getAll(store, undefined, 3)` 查看少量样本。遇到缺失记录先检查键和作用域。

当前会话 History Library 的只读 `attachments` 仓库按 AssetURL 的 `href` 查询用户发送的文件。记录包含 `assetUrl`、`name`、`mimeType` 和字节 `length`。文件原始字节以 BLOB 保存在会话库中，通过 Assets 流式读取。

```js
await using history = await api.Library.read(await api.Storage.getLibrary("history"))
const attachment = await history.get("attachments", assetUrl.href)
await using file = await api.Assets.openRead(attachment.assetUrl)
// 用 file.body 读取或复制文件的字节流。
```

手册的 `index` 仓库中 `root` 记录包含每个主题的 `key`、`title`、`sections` 和 `assetUrl: AssetURL`。`topics` 仓库仍以主题文本键索引，记录包含 `text` 和 `assetUrl: AssetURL`。

公开知识目录 `getLibrary("catalog")` 的 `entries` 仓库使用 AssetURL 对象作为键，每条记录包括 `assetUrl: AssetURL`、`library: AssetURL`、`title`、`description` 和 `writable`。将条目的 `assetUrl` 对象直接作为读取、搜索或获得授权后的编辑入口；`library` 指向所属库的索引 Asset。

## 创建和修改

每个 Library 对应一个 SQLite 文件。签名包中的文档和模板使用 `application/vnd.sqlite3`。把有读取权限的 AssetURL 传给 `api.Library.read(url)` 即可读取记录。包内模板保存在 `template` 仓库的 `root` 记录中。读取后推荐用 `await using` 自动释放作用域。

通过 `api.Library.transform(asset)` 获取编辑作用域。用 `upgrade(version)` 在权限允许时升级仓库和索引，离开 `await using` 作用域时自动调用 `finish()`，提交成功的编辑。Library 操作失败时回滚事务。已提交的修改在 Agent 停止、重置或回复失败后仍保留。已知文件路径可以先用 ContainerFS 获得 AssetURL，宿主在 Library 作用域内管理数据库连接。以下示例在插件私有目录中保存一条记录。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        await using edit = await api.Library.transform(asset)
        if (edit.version === 0) {
            const schema = await edit.upgrade(1)
            await schema.createStore("notes", { keyPath: "id" })
            await schema.createIndex("notes", "title", "title", { unique: true })
        }
        const notes = edit.store("notes")
        await notes.put({ id: "today", title: "Night sky", body: "The first star" })
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL` 标识存储区，`PathURL` 标识文件或目录。二者都属于原所有者。插件身份由包名和签名共同确定。
- `getDirectory(container, "")` 返回根目录 PathURL；`stat(path)` 可查看文件或目录。`rename(path, newName)` 在原目录内改名，遵循 `move` 的锁和冲突规则；根目录及托管文件不可改名。
- `api.ContainerFS.open` 默认只读。持有写句柄期间其他读写句柄无法打开同一文件。调用结束时宿主释放剩余句柄并中止未提交事务。
- `api.Assets.openRead` 提供可读字节流，`api.Assets.openWrite` 返回可写字节流，关闭时原子替换。数据库打开期间禁止直接改写文件。
- 跨插件传递资源使用 `api.Assets.grant(asset, packageName, ["read"])` 返回的 URL。授权只在签发时所在的预设中生效。每次使用都校验原所有者、中间转授方和接收方的签名身份、启用状态及预设范围。转授要求拥有 `ownership` 和每一项所授权限，撤销会同时撤销下级授权。打开写句柄的所有者应先关闭句柄再通知接收方。
- `store.iterate(range, direction)` 返回异步迭代器。索引可选 `unique`、`multiEntry`。字符串字段自动进入 FTS5，长度不足三个字符的查询使用短词匹配。向量索引需显式声明 `dimensions`，通过 `index.nearest(vector, limit)` 做精确余弦检索。
- `db.getAllKeys(store, range?, count?)`、`store.getAllKeys(range?, count?)` 和 `index.getAllKeys(range?, count?)` 只返回主键，不返回记录值，也不放宽权限。范围、顺序和 `count` 与 `getAll` 一致；普通键范围扫描仅投影键，权限过滤仍由宿主执行。
- `LibraryKey` 支持字符串、数字、标准 `TypedURL<URLType>` 对象及其复合数组键，例如 `["entry", assetUrl]`。读取、写入、范围过滤（`only`、`lower`、`upper`）和游标使用同一套键类型。URL 键直接传入对象，游标返回的 `key` 和 `primaryKey` 可继续用于查询。具体库可限制键类型。
- 在同一读写事务中逐条删除时，使用 `for await (const row of store.iterate()) await store.delete(row.primaryKey)`。索引游标按索引键与主键的组合续读，删除当前行不会跳过下一行。若更新索引键使记录移到游标前方尚未遍历的位置，它可能再次出现。

## 预设和模板编辑（PresetEditing）

`PresetEditing` 通过 `api.Storage.getContainer("preset")` 取得当前预设的容器。容器只列出 `preset.library`、`templates/<role>.library` 和 `catalog.library`。它们都是宿主管理的真实 SQLite Library：归属、文件名和改名由宿主管理，原始字节不通过 Assets 或 LibraryFile 直接暴露，而是统一用标准 `api.Library.transform(url)` 或 `api.Library.read(url)` 读写，并在每次编辑后关闭文件句柄。`preset.library` 的 `preset` 仓库和 `templates/<role>.library` 的 `template` 仓库都以 `"root"` 为键保存可编辑工作版，另有宿主私有的 `runnable` 仓库保存最近一次验证通过的运行版；编辑角色看不到也不能修改 `runnable`。`catalog.library` 只有一个只读 `catalog` 仓库（键 `"root"`），宿主根据可用模板和已安装背景生成其中的 `templates` 和 `backgrounds` 列表。

对 `preset.library` 或模板文件调用 `api.Library.transform(url)` 后，用 `db.get(store, "root")` 读取记录，修改后用 `db.put(store, record, "root")` 写回并调用 `finish()`。提交直接写入真实工作版，不需要旧式投影或整文件替换；通过记录模式但暂不能成为运行版的修改也会保留在工作版中。`db.diagnostic`（或提交结果中的 `diagnostic`）会给出 `Unpublished working version:` 或 `Unpublished template working version:` 诊断，宿主继续运行最近一次有效版本。保持根记录和无关字段，按诊断继续编辑并提交同一记录即可修复；修复后自动发布到 `runnable` 和宿主配置，从下一回合生效。记录模式、权限或建库/升级操作失败会拒绝本次写入并回滚。预设存在未解决诊断时，模板编辑会返回要求先修复预设的诊断；修复预设后，等待中的模板工作版会继续协调发布。

预设和模板 Library 使用宿主固定的联合权限：文件句柄访问、`LibraryPolicy` 的仓库读写规则、字段读写规则和记录模式一起校验。`preset` 仓库允许编辑已声明的预设字段，`id`、`agentTemplateAssets` 等身份和宿主字段不能由编辑角色改写。`template` 仓库只允许编辑 `name` 和 `instructions`，`role`、`url` 及身份字段由宿主管理；首次编辑会生成预设自己的模板副本并更新 `agentTemplates[role]`。调用方不能自选角色、创建或删除仓库、删除或清空 `root` 记录，也不能读写 `runnable`。`catalog` 对编辑角色只读，写入会被拒绝；目录文件仍由宿主按原字节受管，损坏时宿主保留 `.before-catalog-repair` 备份并从当前可用资源重建。

旧 `.json` 预设首次读取会生成 `preset.library`，原 JSON 保持不变。缺少 `runnable` 的旧预设或模板 Library 首次打开时会迁移为双仓库结构，并把原始字节分别保存为 `preset.library.before-preset-editing` 或 `templates/<role>.library.before-template-editing`。旧会话中的暂存编辑会迁入工作版，原阶段记录归档保留。内嵌旧 `agentTemplateAssets` 迁入 `templates/<role>.library` 时，已存在的预设 Library 会保留 `preset.library.before-template-assets` 备份；已存在的模板文件优先，不会被覆盖。模板结构迁移、损坏修复和重新分配会保留 `templates/<role>.library.before-template-editing`、`.before-template-repair` 或 `.before-template-reassignment` 原始副本，预设损坏修复保留 `preset.library.before-repair`。已有备份不覆盖，损坏文件被隔离，其他预设仍可使用。

内置模板继续通过公开模板 API 提供：每个角色对应 `minirp://assets/minirp.base/agent-<role>` 的公开 `application/vnd.sqlite3` 模板 Library（例如 `agent-temporary` 可用于 `subagentSpawn`），记录仍是 `template/root` 的 `url`、`role`、`name` 和 `instructions`。插件清单的 `agentTemplates` 也可继续列出本包的公开模板 Library，供同一模板解析入口使用。

## 订阅已提交的变更

对获准的 `memory` 和当前会话的 `history`，已提交的变更与对应的 Inbox 通知在同一事务中保存。订阅可以主动唤醒 Agent，同一会话重开后继续交付。

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 通知及 `api.Communications.inboxStatus()` 的订阅项都用 `{type:"library", url:AssetURL}` 表示 Library 来源。确认 `source.type === "library"` 后，直接把 `source.url` 传给 `api.Library.read`。订阅列表属于 Inbox，不是 Outbox 任务；完整订阅负载由脚本通过 `Library.read` 或 `Library.watch` Flow 读取。

Flow 通知在 Inbox 中只携带通知 ID、来源、修订号或状态等定位信息。收到通知后，用 `await api.Storage.getLibrary("flows")` 和 `api.Library.read` 读取原值：`values` 仓库以通知 ID 为键保存完整原值，`notifications` 仓库保存 `{id,source,mode,revision,status,value}`。读取时重新检查当前权限；撤销、签名身份变化或分支截点之后不可读取。

Room 和 Preset Library 的 `Library.watch(url)` Shared 订阅在观察历史超出保留窗口、epoch 重置或历史不连续时，会收到一条仅含定位信息的缺口通知：`kind: "gap"`、`needsResync: true`，`reason` 为 `"retention"`、`"epoch"` 或 `"discontinuity"`。它不带业务负载，`flows` Library 的 `values` 和 `notifications` 也不会为这个缺口生成假值。缺口通知发出后，该订阅游标推进到当前修订；先重新读取当前 Library，再消费之后的事件。Hook journal 的全局 `seq` 在不同来源之间跳号很正常，不会仅因数字不连续而误报缺口。

导入旧历史不会补发通知。因历史通知而生成的回复仍可从历史读取，也可由实时 Flow 观察，但不会再次投递到该历史订阅，避免 Agent 反复唤醒自己。

`world`、房间范围的 `knowledge` 和房间范围的 `searchCache`（旧 `research` 地址同样适用）观察当前获准的房间。预设范围的 `searchCache` 与预设编辑上下文中的 `knowledge` 种子观察当前获准的预设资源。每个房间的 `knowledge` 是独立快照，预设种子之后的修改不会修改该房间或通知它的订阅。订阅在同一会话重开后恢复，相关变更提交后会发出 `invalidate`。只有宿主提交缓存记录后才会发出变更通知。房间和预设的每个观察源保留最近 64 个变更修订供补取。收到通知后，用 `await using` 和 `Library.read` 读取当前记录。

`chats` Library 同样支持持久的 `Library.watch(url)`。目录及管理视图观察调用方可见的聊天目录与成员变化；`history` 视图还观察指定 Chat UUID 的获准历史。即使使用 `current:true`，取得的 URL 也固定指向当时的 Chat。`query`、`before` 和 `limit` 仅影响读取结果。通知仅包含获准投影的提交修订，不暴露他人的私聊或加入前无权读取的消息。权限、成员范围或角色失效会使订阅失效，重新加入后须重新订阅。仍获准的订阅在同一会话重开后补取修订，分支不继承观察注册。

其他投影以 `Storage.listLibraries()` 显示的 `watch` 模式、提供者能力和当前权限为准。可进行实时观察的来源中，只有可恢复的来源支持 Inbox 订阅。

## 文本嵌入与向量索引

嵌入支持 `embed(text)` 或 `embed(asset, modality)`。传 AssetURL 时必填 `text`、`image`、`video`、`audio` 之一。媒体类型要与模态一致，当前配置的文本嵌入路径会拒绝非文本模态。先完成网络请求，再获取写入作用域。

在模型设置中为文本嵌入单独选择 OpenAI 兼容的提供商和模型。默认关闭，两种分配模式共用这一项。仅在显式调用时才把指定文本发送到该提供商。插件必须声明 `model` 权限。Agent 使用 `await api.Library.embed(text)`。

```ts
const vector = await api.Library.embed("港口的潮汐")
await using read = await api.Library.read(asset)
return await read.store("notes").index("similarity").nearest(vector, 5)
```

先在升级事务中用 `schema.createIndex("notes", "similarity", "vector", {dimensions: vector.length})` 创建索引，并为每条记录写入 `vector` 字段。生成向量时应在事务外等待网络请求。更换嵌入模型后，重新生成已有记录的向量，再用相同模型检索。

## Linux 工作容器

工作容器使用 Alpine Linux 3.25 ARM64（`aarch64`）。升级会保留旧工作区的文件、检查点和分支。旧的 x86-64 ELF、Python 原生扩展及 npm 原生依赖需要时可重新为 Linux ARM64 构建。

签名插件声明 `workspace.execute` 后，可在具有工作容器的 Agent 调用 Action 期间访问该容器。授权涵盖整个 Linux 工作目录和命令执行。只给信任的插件启用该权限。预览、普通后台通知和没有工作容器的会话无法执行。插件私有存储的 ContainerURL 也不能用于执行命令。

`Workspace.shell(input)` 在本次执行等待结果，stdout 和 stderr 合并并完整交付到 guest 输出上限；超限会明确失败。`Workspace.startShell(input)` 返回 `ValueTask<ShellController,ShellOutput>`。Shell 作业由发起会话的 Outbox 托管，创建它的 `exec` 结束不会取消该作业。用 `task.watch()` 取得 `SharedFlow<ShellOutput>`，用 `task.readHistory({cursor?,limit?})` 读取历史（省略参数读取默认历史），用 `task.controller.cancel()` 请求取消；用 `const outbox = await api.Skills.open("Outbox")` 后可通过 `outbox.listTasks()` 和 `outbox.getTask({id})` 取得同一任务引用。终态继续提供创建时确定、写入完整输出的固有 AssetURL，受资源授权限制；输出值不会按大小改为 Asset。旧的 `waitShell`、`watchShell` 和 `cancelShell` 已移除，`startShell` 不再公开 `StateFlow`。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await ReadableStream.from([await api.Text.encode("done")]).pipeTo(await api.Assets.openWrite(asset))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS 按 `/workspace` 下的相对路径访问普通文件和目录，拒绝路径越界和符号链接。打开文件时获取当前版本，读取使用这份快照，写入成功或 Library 写事务提交后 Shell 即可看到结果。如果 Shell 修改了文件，关闭旧句柄、重新打开并合并改动，再重试。多个读取句柄可以并存，写入需要独占。单次文件传输上限为 128 MiB。工作容器文件不能申请 ownership，也不能直接转授。

工作容器 URL 随当前调用上下文传递。将它保存在插件数据中不能延长执行权限。每个被调用的服务都要单独声明执行权限。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/library.md) · [English](../i18n/en/plugins/library.md) · [日本語](../i18n/ja/plugins/library.md) · [한국어](../i18n/ko/plugins/library.md) · [Español](../i18n/es/plugins/library.md) · [Français](../i18n/fr/plugins/library.md) · [Deutsch](../i18n/de/plugins/library.md)
<!-- /doc-languages -->
