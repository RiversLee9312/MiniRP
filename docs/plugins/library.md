# Library 与容器文件

使用 `api.Storage.listLibraries()` 查询授权库。返回值包含 `libraries` 和 `queries`。普通条目带 `kind`、`title`、`scope`、`modes`，查询条目带 `kind`、`title`、`scopeSchema`、`modes`。`kind` 是传给 API 的稳定标识，`title` 是给人读的名称。把普通条目的 `kind` 和 `scope` 原样传给 `api.Storage.getLibraryAssetURL(kind, scope)`。查询按 `scopeSchema` 填参数后调用同一方法。必须显式传入 scope，无参数时传 `{}`。聊天库的 `directory`、`manage`、`history` 各有自己的 `view` 值。

`api.Storage.listContainers()` 返回带 `kind`、`title` 和 `scope` 的容器条目。将对应的 `kind` 和 `scope` 传给 `api.Storage.getContainerAssetURL(kind, scope)`，取得可交给 ContainerFS 的 ContainerURL。提供者支持观察时，`Library.watch(url)` 发出已提交的变更。收到后用 `read` 重新读取。可恢复的 Flow 可通过 `Communications.subscribeFlow({flow})` 投递到 Inbox。

## 从 URL 读取一条记录

在 Agent 的 Code Mode 中，如果 `Library` 尚未激活，将目录提供的 SkillURL 传给 `activateSkill`。以下示例从只读手册中读取一章。

```js
await using manual = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))
const [chapter] = await Selector.where(Selector.key().eq("development")).select(manual.tables.knowledge).result()
return chapter.content
```

| 使用场景 | 入口 | 数据位置 |
| --- | --- | --- |
| Agent 阅读手册 | `getLibraryAssetURL("manual", {})` | `knowledge` 表按章节 ID 查询正文 `content` |
| Agent 查插件知识目录 | `getLibraryAssetURL("catalog", {})` | `entries` 仓库以 AssetURL 对象为键 |
| Agent 查看房间或聊天 | `getLibraryAssetURL("world", {})` 或 `getLibraryAssetURL("chats", scope)` | 依角色与房间授权开放 |
| PresetAgent 编辑当前插件项目 | `getContainerAssetURL("pluginDraft", {})` | 用 `PluginDev.projectOpen` 打开已有草稿，或用 `projectCreate` 新建；通过 ContainerFS 打开 `manifest.library`，仓库 `manifest`，键 `root` |
| 插件访问业务数据 | `getContainerAssetURL("plugin", scope)` | 通过 ContainerFS 打开自己的文件 |
| 插件读取会话视图 | `getLibraryAssetURL("sessions", {view:"rooms"})` | `records` 仓库，受清单权限和预设范围限制 |

`await api.Storage.getLibraryAssetURL("flows", {})` 返回只读通知库，仅包含当前执行可见的通知。

表中定位方法均属于 `api.Storage`。插件允许的 Library 类型为 `state` 和 `sessions`。Agent 的 `manual`、`history`、`searchCache` 等入口按当前会话授权。用 `Object.keys(db.tables)` 列出表名，用 `db.schema()` 检查版本及表定义，用 `await Selector.all().limit(3).select(db.tables[table]).result()` 查看少量样本。遇到缺失记录先检查键和作用域。

当前会话 History Library 的只读 `attachments` 仓库按 AssetURL 的 `href` 查询用户发送的文件。记录包含 `assetUrl`、`name`、`mimeType` 和字节 `length`。文件原始字节以 BLOB 保存在会话库中，通过 Assets 流式读取。

```js
await using history = await api.Library.read(await api.Storage.getLibraryAssetURL("history", {}))
const attachment = (await Selector.where(Selector.key().eq(assetUrl.href)).select(history.tables.attachments).result())[0]
await using file = await api.Assets.openRead(attachment.assetUrl)
// 用 file.body 读取或复制文件的字节流。
```

手册只有 `knowledge` 表。按 `id` 查询，每行包括 `id`、`title`、`summary`、`content` 和可选的 `order`。

公开知识目录 `getLibraryAssetURL("catalog", {})` 的 `entries` 仓库使用 AssetURL 对象作为键，每条记录包括 `assetUrl: AssetURL`、`library: AssetURL`、`title`、`description` 和 `writable`。将条目的 `assetUrl` 对象直接作为读取、搜索或获得授权后的编辑入口；`library` 指向所属库的索引 Asset。

## 创建和修改

每个 Library 对应一个 SQLite 文件。签名包中的文档和模板使用 `application/vnd.sqlite3`。把有读取权限的 AssetURL 传给 `api.Library.read(url)` 即可读取记录。包内模板保存在 `template` 仓库的 `root` 记录中。读取后推荐用 `await using` 自动释放作用域。

`Library.init(url, schema)` 初始化空库，对已初始化的库调用会报错。`Library.read(url)` 和 `Library.modify(url)` 分别取得 `LibraryRead` 和 `LibraryEdit`。通过 `db.schema()` 同步查看当前版本、表结构和访问规则。用 `Library.upgrade(url)` 打开 `LibraryUpgrade`，直接编辑 `mutableSchema()` 返回的对象。每次变更在当前事务中按顺序生效。提交结构变更时由宿主递增版本。

`primaryKey` 指定的字段必填且唯一，声明为 `optional:false, unique:true`。每个字段都必须显式声明 `optional` 和 `unique`。普通字段通常设 `unique:false` 以允许重复。字段 `type` 可以是 `string`、`number`、`integer`、`boolean`、`object`、`array` 或 `json`。普通索引用 `kind:"key"`，必须声明 `unique` 和 `multiEntry`。`multiEntry:true` 为数组元素分别建立索引项。向量索引用 `kind:"vector"` 和 `dimensions`，维度必须与向量分量数一致。

`Selector` 的 `where` 可连用，满足所有条件的项目才会被选中。`select` 同步返回惰性的 `Selection`，`await selection.result()` 执行查询。`await selector.eligible(item)` 可单独判断一项是否满足谓词。`Transform` 的 `set` 也可连用。`await transform.apply(target)` 立即执行写入并返回影响项数，事务在 `await db.finish()` 或退出 `await using` 时提交。更新或删除整个集合需显式传 `{all:true}`。

```js
const rows = [{name:"R1", ohms:100, count:3}, {name:"R2", ohms:220, count:0}]
const r = Selector.itemTemplate(rows)
const inStock = Selector.where(r.ohms.gte(100)).where(r.count.gt(0))
const selected = inStock.orderBy(r.ohms, "asc").offset(0).limit(10).select(rows)
const before = await selected.result()
await Transform.set(r.count, r.count.sub(1)).apply(selected)
await Transform.insert({name:"R3", ohms:330, count:5}).apply(rows)
await Transform.delete().apply(Selector.where(r.count.eq(0)).select(rows))
```

同一个选择器也能用于 `db.tables.resistors`。在普通对象上选择时按属性值筛选，结果保留原键。动态表缺少字段声明时，用 `Selector.field("name")` 指明字段。`Selector.key()` 表示当前键，`Selector.value()` 表示整条记录。下面的插件在私有目录保存一条记录。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainerAssetURL("plugin", {})
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const view = await api.Library.read(asset)
        const version = view.schema().version
        await view.finish()
        const allowed = {status:"allowed"} as const
        const text = (unique = false) => ({
            type:"string" as const, optional:false, unique, constraints:null,
            access:{read:allowed, insert:allowed, update:allowed}
        })
        const schema = {version:1, access:{read:allowed, modify:allowed, upgrade:allowed, watch:allowed},
            tables:{notes:{
                primaryKey:"id", fields:{id:text(true), title:text(), body:text()},
                access:{read:allowed, insert:allowed, update:allowed, remove:allowed,
                    removeAll:allowed, rows:Selector.all()},
                indexes:{title:{kind:"key" as const, keyPath:"title", unique:true, multiEntry:false}}
            }}}
        await using edit = version === 0
            ? await api.Library.init(asset, schema)
            : await api.Library.modify(asset)
        const notes = edit.tables.notes
        const today = Selector.where(Selector.key().eq("today")).select(notes)
        const note = {id:"today", title:"Night sky", body:"The first star"}
        if ((await today.result()).length)
            await Transform.set(Selector.value(), note).apply(today)
        else
            await Transform.insert(note).apply(notes)
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

### 在升级事务中迁移记录

打开升级前先关闭手上的同库作用域。可变 Schema 支持直接赋值和 `delete`，作用在当前事务。新表可立即通过 `edit.tables` 使用。索引和字段变更在后续读写或提交前校验，因此应先修正不符合新约束的记录，再设置约束。这里沿用上例的字段定义和键，迁移后显式删除旧表。

```js
await using edit = await api.Library.upgrade(url)
try {
    const schema = edit.mutableSchema()
    schema.tables.archivedNotes = {...schema.tables.notes}
    const notes = await Selector.all().select(edit.tables.notes).result()
    for (const note of notes) await Transform.insert(note).apply(edit.tables.archivedNotes)
    delete schema.tables.notes
} catch (error) {
    await edit.cancel()
    throw error
}
await edit.finish()
```

`finish()` 提交记录和结构。有结构变化时版本随提交递增一次。`cancel()` 撤销本次事务中的记录及结构变更并释放作用域。普通 JavaScript 抛错后，`await using` 仍可能提交已经成功的写入。需要撤回时，在离开作用域前调用 `cancel()`。宿主持有的 Library 可能限定可改字段、操作或记录形状。

### 用 Schema 查看访问和数据约束

- `LibrarySchema.access` 管理整个库的 `read`、`modify`、`upgrade` 和 `watch`。
- `LibraryTableSchema.access` 管理 `read`、`insert`、`update`、`remove` 和 `removeAll`。其中 `rows` 用 Selector 检查记录本身。允许全部行时写 `Selector.all()`。更新前后都必须满足行规则。
- `LibraryFieldSchema.access` 管理 `read`、`insert` 和 `update`。`constraints` 可以是作用于字段值的 Selector，例如 `Selector.where(Selector.value().gte(0))`，或 `null`。读取时未获准的字段不会出现在结果里。

每项操作的 Access 为 `{status:"allowed"}`、`{status:"denied", reason?}` 或 `{status:"conditional", condition}`。宿主用可信权限上下文判断 `condition.eligible(context)`，同时检查资源本身的授权。上下文带 `actorKind`、`actorId`、`scopeKind`、`operation` 和 `targetKind`。Agent 有 `actorRole`，插件有 `packageName`，在 session、chat、room 或 preset 作用域中有 `scopeId`。

| 上下文 | 与操作相关的字段 |
| --- | --- |
| `LibraryAccessContext` | `targetKind:"library"`，操作是 read、modify、upgrade 或 watch |
| `TableAccessContext` | `tableName`。单行操作带 `key`，read/remove 带 `beforeRow`，insert 带 `afterRow`，update 带两份。removeAll 判定整表操作，另对每行检查 remove |
| `FieldAccessContext` | `tableName`、`fieldName`、`key`，并带对应操作的记录快照和 `beforeValue` 或 `afterValue`。值用 `{present:false}` 表示缺省，或 `{present:true,value}` 表示存在，包括值为 null |

对访问上下文使用和普通对象相同的模板。例如，用下面的表达式比较更新后的 `owner` 和调用者 ID。

```js
const context = Selector.itemTemplate([{actorId:"", afterRow:{owner:""}}])
const row = context.afterRow.itemTemplate()
const ownedByCaller = Selector.where(row.owner.eq(context.actorId))
```

## 范围、全文和向量查询

在 Library 表上调用 `result()` 会返回记录数组。按主键精确查询时，匹配到的记录在第一项，找不到时返回空数组。以下示例按键分页，并通过投影同时返回各行的键和值。下一页将最后一行的键作为新的 `afterKey`。

```js
await using db = await api.Library.read(url)
const papers = db.tables.papers
const key = Selector.key()
const value = Selector.value()
const page = await Selector.where(key.gt(afterKey))
    .orderBy(key).limit(20).select(papers).result({key, value})
const matches = await Selector.where(value.matchesText("电子元件"))
    .limit(20).select(papers).result({key, value})
```

`matchesText` 在记录的文本值中匹配短语。要限定某个字符串字段，可用 `Selector.field("title").matchesText(phrase)`。

向量索引由 Schema 显式启用。在表的 `indexes` 中声明 `semantic: {kind: "vector", keyPath: "embedding", dimensions: 3}`，并将 `embedding` 声明为 `array` 字段。用余弦相似度表达式筛选、排序和投影。向量要求维数匹配、分量有限且长度非零。索引定义随 `db.schema()` 返回。

```js
const score = Selector.field("embedding").cosineSimilarity([1, 0, 0])
const ranked = await Selector.where(score.ne(null))
    .orderBy(score, "desc").limit(10).select(papers).result({key, value, score})
```

把另一个 Selector 用在已有的 Selection 上时，后一步只处理前一步的结果。先取一页再加筛选时，查询和写入都不会越过那一页的边界。

- `ContainerURL` 标识存储区，`PathURL` 标识文件或目录。二者都属于原所有者。插件身份由包名和签名共同确定。
- `getDirectory(container, "")` 返回根目录 PathURL；`stat(path)` 可查看文件或目录。`rename(path, newName)` 在原目录内改名，遵循 `move` 的锁和冲突规则；根目录及托管文件不可改名。
- `api.ContainerFS.open` 默认只读。持有写句柄期间其他读写句柄无法打开同一文件。调用结束时宿主释放剩余句柄并中止未提交事务。
- `api.Assets.openRead` 提供可读字节流，`api.Assets.openWrite` 返回可写字节流，关闭时原子替换。数据库打开期间禁止直接改写文件。
- 跨插件传递资源使用 `api.Assets.grant(asset, packageName, ["read"])` 返回的 URL。授权只在签发时所在的预设中生效。每次使用都校验原所有者、中间转授方和接收方的签名身份、启用状态及预设范围。转授要求拥有 `ownership` 和每一项所授权限，撤销会同时撤销下级授权。打开写句柄的所有者应先关闭句柄再通知接收方。

- `LibraryKey` 支持字符串、数字、类型化 URL 和复合键，例如 `["entry", assetUrl]`。将完整 URL 对象传给 `Selector.key().eq(assetUrl)`。库可以限制键的类型。

## 预设和模板编辑（PresetEditing）

`PresetEditing` 通过 `api.Storage.getContainerAssetURL("preset", {})` 取得当前预设的容器。容器只列出 `preset.library`、`templates/<role>.library` 和 `catalog.library`。它们都是宿主管理的真实 SQLite Library：归属、文件名和改名由宿主管理，原始字节不通过 Assets 或 LibraryFile 直接暴露，而是统一用标准 `api.Library.modify(url)` 或 `api.Library.read(url)` 读写，并在每次编辑后关闭文件句柄。`preset.library` 的 `preset` 仓库和 `templates/<role>.library` 的 `template` 仓库都以 `"root"` 为键保存可编辑工作版，另有宿主私有的 `runnable` 仓库保存最近一次验证通过的运行版；编辑角色看不到也不能修改 `runnable`。`catalog.library` 只有一个只读 `catalog` 仓库（键 `"root"`），宿主根据可用模板和已安装背景生成其中的 `templates` 和 `backgrounds` 列表。

对 `preset.library` 或模板文件调用 `api.Library.modify(url)` 后，用 `const root = Selector.where(Selector.key().eq("root")).select(db.tables[store])` 和 `const [record] = await root.result()` 读取记录，修改后用 `await Transform.set(Selector.value(), record).apply(root)` 写回并调用 `finish()`。提交直接写入真实工作版，不需要旧式投影或整文件替换；通过记录模式但暂不能成为运行版的修改也会保留在工作版中。`db.diagnostic`（或提交结果中的 `diagnostic`）会给出 `Unpublished working version:` 或 `Unpublished template working version:` 诊断，宿主继续运行最近一次有效版本。保持根记录和无关字段，按诊断继续编辑并提交同一记录即可修复；修复后自动发布到 `runnable` 和宿主配置，从下一回合生效。记录模式、权限或建库/升级操作失败会拒绝本次写入并回滚。预设存在未解决诊断时，模板编辑会返回要求先修复预设的诊断；修复预设后，等待中的模板工作版会继续协调发布。

预设和模板 Library 使用宿主固定的联合权限：文件句柄访问、`LibraryPolicy` 的仓库读写规则、字段读写规则和记录模式一起校验。`preset` 仓库允许编辑已声明的预设字段，`id`、`agentTemplateAssets` 等身份和宿主字段不能由编辑角色改写。`template` 仓库只允许编辑 `name` 和 `instructions`，`role`、`url` 及身份字段由宿主管理；首次编辑会生成预设自己的模板副本并更新 `agentTemplates[role]`。调用方不能自选角色、创建或删除仓库、删除或清空 `root` 记录，也不能读写 `runnable`。`catalog` 对编辑角色只读，写入会被拒绝；目录文件仍由宿主按原字节受管，损坏时宿主保留 `.before-catalog-repair` 备份并从当前可用资源重建。

旧 `.json` 预设首次读取会生成 `preset.library`，原 JSON 保持不变。缺少 `runnable` 的旧预设或模板 Library 首次打开时会迁移为双仓库结构，并把原始字节分别保存为 `preset.library.before-preset-editing` 或 `templates/<role>.library.before-template-editing`。旧会话中的暂存编辑会迁入工作版，原阶段记录归档保留。内嵌旧 `agentTemplateAssets` 迁入 `templates/<role>.library` 时，已存在的预设 Library 会保留 `preset.library.before-template-assets` 备份；已存在的模板文件优先，不会被覆盖。模板结构迁移、损坏修复和重新分配会保留 `templates/<role>.library.before-template-editing`、`.before-template-repair` 或 `.before-template-reassignment` 原始副本，预设损坏修复保留 `preset.library.before-repair`。已有备份不覆盖，损坏文件被隔离，其他预设仍可使用。

创建 Agent 使用 `AgentTemplate`（`minirp.api.CodeMode.AgentTemplate`）。`Template<T>` 是 Selector 的字段表达式模板。每个内置角色都有 `minirp://assets/minirp.base/agent-<role>` 的公开模板 Library，记录保存在 `template/root`。例如，`agent-temporary` 可用于 `subagentSpawn`。插件清单的 `agentTemplates` 可列出本包公开的模板 Library。

## 订阅已提交的变更

对获准的 `memory` 和当前会话的 `history`，已提交的变更与对应的 Inbox 通知在同一事务中保存。订阅可以主动唤醒 Agent，同一会话重开后继续交付。

```js
const url = await api.Storage.getLibraryAssetURL("memory", {})
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 通知及 `api.Communications.inboxStatus()` 的订阅项都用 `{type:"library", url:AssetURL}` 表示 Library 来源。确认 `source.type === "library"` 后，直接把 `source.url` 传给 `api.Library.read`。订阅列表属于 Inbox，不是 Outbox 任务；完整订阅负载由脚本通过 `Library.read` 或 `Library.watch` Flow 读取。

Flow 通知在 Inbox 中只携带通知 ID、来源、修订号或状态等定位信息。收到通知后，用 `await api.Storage.getLibraryAssetURL("flows", {})` 和 `api.Library.read` 读取原值：`values` 仓库以通知 ID 为键保存完整原值，`notifications` 仓库保存 `{id,source,mode,revision,status,value}`。读取时重新检查当前权限；撤销、签名身份变化或分支截点之后不可读取。

Room 和 Preset Library 的 `Library.watch(url)` Shared 订阅在观察历史超出保留窗口、epoch 重置或历史不连续时，会收到一条仅含定位信息的缺口通知：`kind: "gap"`、`needsResync: true`，`reason` 为 `"retention"`、`"epoch"` 或 `"discontinuity"`。它不带业务负载，`flows` Library 的 `values` 和 `notifications` 也不会为这个缺口生成假值。缺口通知发出后，该订阅游标推进到当前修订；先重新读取当前 Library，再消费之后的事件。Hook journal 的全局 `seq` 在不同来源之间跳号很正常，不会仅因数字不连续而误报缺口。

导入旧历史不会补发通知。因历史通知而生成的回复仍可从历史读取，也可由实时 Flow 观察，但不会再次投递到该历史订阅，避免 Agent 反复唤醒自己。

`world`、房间范围的 `knowledge` 和房间范围的 `searchCache`观察当前获准的房间。预设范围的 `searchCache` 与预设编辑上下文中的 `knowledge` 种子观察当前获准的预设资源。每个房间的 `knowledge` 是独立快照，预设种子之后的修改不会修改该房间或通知它的订阅。订阅在同一会话重开后恢复，相关变更提交后会发出 `invalidate`。只有宿主提交缓存记录后才会发出变更通知。房间和预设的每个观察源保留最近 64 个变更修订供补取。收到通知后，用 `await using` 和 `Library.read` 读取当前记录。

`chats` Library 同样支持持久的 `Library.watch(url)`。目录及管理视图观察调用方可见的聊天目录与成员变化；`history` 视图还观察指定 Chat UUID 的获准历史。即使使用 `current:true`，取得的 URL 也固定指向当时的 Chat。`query`、`before` 和 `limit` 仅影响读取结果。通知仅包含获准投影的提交修订，不暴露他人的私聊或加入前无权读取的消息。权限、成员范围或角色失效会使订阅失效，重新加入后须重新订阅。仍获准的订阅在同一会话重开后补取修订，分支不继承观察注册。

其他投影以 `Storage.listLibraries()` 显示的 `watch` 模式、提供者能力和当前权限为准。可进行实时观察的来源中，只有可恢复的来源支持 Inbox 订阅。

## 文本嵌入与向量索引

嵌入支持 `embed(text)` 或 `embed(asset, modality)`。传 AssetURL 时必填 `text`、`image`、`video`、`audio` 之一。媒体类型要与模态一致，当前配置的文本嵌入路径会拒绝非文本模态。先完成网络请求，再获取写入作用域。

在模型设置中为文本嵌入单独选择 OpenAI 兼容的提供商和模型。默认关闭，两种分配模式共用这一项。仅在显式调用时才把指定文本发送到该提供商。插件必须声明 `model` 权限。Agent 使用 `await api.Library.embed(text)`。

`const vector = await api.Library.embed("港口的潮汐")` 取得文本向量。在写事务前完成网络请求。更换嵌入模型后需要为已有记录重新生成向量，并用同一模型检索。

## Linux 工作容器

工作容器使用 Alpine Linux 3.25 ARM64（`aarch64`）。升级会保留旧工作区的文件、检查点和分支。旧的 x86-64 ELF、Python 原生扩展及 npm 原生依赖需要时可重新为 Linux ARM64 构建。

签名插件声明 `workspace.execute` 后，可在具有工作容器的 Agent 调用 Action 期间访问该容器。授权涵盖整个 Linux 工作目录和命令执行。只给信任的插件启用该权限。预览、普通后台通知和没有工作容器的会话无法执行。插件私有存储的 ContainerURL 也不能用于执行命令。

`Workspace.shell(input)` 在本次执行等待结果，stdout 和 stderr 合并并完整交付到 guest 输出上限；超限会明确失败。`Workspace.startShell(input)` 返回 `ValueTask<ShellController,ShellOutput>`。Shell 作业由发起会话的 Outbox 托管，创建它的 `exec` 结束不会取消该作业。用 `task.watch()` 取得 `SharedFlow<ShellOutput>`，用 `task.readHistory({cursor?,limit?})` 读取历史（省略参数读取默认历史），用 `task.controller.cancel()` 请求取消；用 `const outbox = await api.Skills.open("Outbox")` 后可通过 `outbox.listTasks()` 和 `outbox.getTask({id})` 取得同一任务引用。终态继续提供创建时确定、写入完整输出的固有 AssetURL，受资源授权限制；输出值不会按大小改为 Asset。旧的 `waitShell`、`watchShell` 和 `cancelShell` 已移除，`startShell` 不再公开 `StateFlow`。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainerAssetURL("workspace", {})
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

工作容器 URL 随当前调用上下文传递。将它保存在插件数据中不能延长执行权限。每个被调用的插件都要单独声明执行权限。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/library.md) · [English](../i18n/en/plugins/library.md) · [日本語](../i18n/ja/plugins/library.md) · [한국어](../i18n/ko/plugins/library.md) · [Español](../i18n/es/plugins/library.md) · [Français](../i18n/fr/plugins/library.md) · [Deutsch](../i18n/de/plugins/library.md)
<!-- /doc-languages -->
