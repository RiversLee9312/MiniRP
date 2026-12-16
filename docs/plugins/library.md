# Library 与容器文件

## 从 URL 读取一条记录

`await api.Storage.getLibrary(kind)` 返回 AssetURL。把它交给 `await api.Library.openDB(url)`，再用 `await db.get(仓库名, 键)` 读取值。不要把 URL 当成数据库对象，也不要把 SQLite 字节流当成文档正文。

在 Agent 的 Code Mode 中，先用 `activateSkill` 激活 `library`。下面的 `exec` 示例从目录中读取开发指南的章节标题。需要正文时再用 `await manual.get("topics", key)` 读取对应记录。

```js
const manual = await api.Library.openDB(await api.Storage.getLibrary("manual"))
try {
    const topics = await manual.get("index", "root")
    return topics.find(t => t.key === "development").sections
} finally { await manual.close() }
```

| 使用场景 | 入口 | 数据位置 |
| --- | --- | --- |
| Agent 阅读手册 | `getLibrary("manual")` | `topics` 仓库，键如 `preset-creation`、`roleplay-dialogue`、`sdk`，记录的 `text` 字段是正文 |
| Agent 查插件知识目录 | `getLibrary("catalog")` | `entries` 仓库，记录含 `asset_url` 和 `writable` |
| Agent 查看房间或聊天 | `getLibrary("world")` 或 `getLibrary("chats", scope)` | 依角色与房间授权开放 |
| PluginAgent 编辑项目 | `getContainer("pluginDraft")` | 通过 ContainerFS 打开 `manifest.library`，仓库 `manifest`，键 `root` |
| 插件访问业务数据 | `getContainer("plugin", scope)` | 通过 ContainerFS 打开自己的文件 |
| 插件读取会话视图 | `getLibrary("sessions", {view:"rooms"})` | `records` 仓库，受清单权限和预设范围限制 |

表中定位方法均属于 `api.Storage`。插件允许的 Library 类型为 `state` 和 `sessions`。Agent 的 `manual`、`history`、`research` 等入口按当前会话授权。用 `db.objectStoreNames` 检查仓库，用 `await db.getAll(store, undefined, 3)` 查看少量样本。遇到缺失记录先检查键和作用域。

## 创建和修改

每个 Library 是单独的 SQLite 文件。签名包中的文档和模板使用 `application/vnd.sqlite3`。插件可将有读取权限的 AssetURL 传给 `api.Library.openDB(url)` 打开只读快照。包内模板保存在 `template` 仓库的 `root` 记录中。读取后调用 `await db.close()`。版本升级和写事务需要可写的文件句柄。

以下示例在插件私有目录中保存一条记录。只有通过 `upgrade` 升级版本时才能增删对象仓库和索引。`db.transaction` 同步返回事务；操作完成后等待 `tx.done` 确认自动提交。需要主动回滚时调用 `tx.abort()`。多仓库事务用 `db.transaction(["a", "b"], "readwrite")` 和 `tx.objectStore("a")`。先准备网络或模型输入，再开启事务，避免等待外部操作时事务自动提交。已提交的修改在 Agent 停止、重置或回复失败后仍保留。编辑工作版本后若 `db.diagnostic` 有内容，按提示修复并重新校验。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const db = await api.Library.openDB(asset, 1, {
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            const tx = db.transaction("notes", "readwrite")
            const notes = tx.store
            await notes.put({ id: "today", title: "夜空", body: "第一颗星" })
            const results = await notes.search("第一颗")
            await tx.done
            return results
        } finally { await db.close() }
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL` 标识存储区，`PathURL` 标识文件或目录。二者都属于原所有者。插件身份由包名和签名共同确定。
- `getDirectory(container, "")` 返回根目录 PathURL；`stat(path)` 可查看文件或目录。`rename(path, newName)` 在原目录内改名，遵循 `move` 的锁和冲突规则；根目录及托管文件不可改名。
- `api.ContainerFS.open` 默认只读。持有写句柄期间其他读写句柄无法打开同一文件。调用结束时宿主释放剩余句柄并中止未提交事务。
- `api.Assets.open` 提供字节流，`api.Assets.write` 接受 Blob、ArrayBuffer、Uint8Array 和字节流，写入完成后原子替换。打开数据库期间不可直接改写文件。
- 跨插件传递资源使用 `api.Assets.grant(asset, packageName, ["read"])` 返回的 URL。授权只在签发时所在的预设中生效。每次使用都校验原所有者、中间转授方和接收方的签名身份、启用状态及预设范围。转授要求拥有 `ownership` 和每一项所授权限，撤销会同时撤销下级授权。打开写句柄的所有者应先关闭句柄再通知接收方。
- `store.iterate(range, direction)` 返回异步迭代器。索引可选 `unique`、`multiEntry`。字符串字段自动进入 FTS5，长度不足三个字符的查询使用短词匹配。向量索引需显式声明 `dimensions`，通过 `index.nearest(vector, limit)` 做精确余弦检索。
- 在同一读写事务中逐条删除时，使用 `for await (const row of store.iterate()) await store.delete(row.primaryKey)`。索引游标按索引键与主键的组合续读，删除当前行不会跳过下一行。若更新索引键使记录移到游标前方尚未遍历的位置，它可能再次出现。

## 文本嵌入与向量索引

在模型设置中为文本嵌入单独选择 OpenAI 兼容的提供商和模型。默认关闭，两种分配模式共用这一项。仅在显式调用时才把指定文本发送到该提供商。插件必须声明 `model` 权限。Agent 使用 `await api.Library.embed(text)`。

```ts
const vector = await api.Library.embed("港口的潮汐")
const tx = db.transaction("notes", "readonly")
const results = await tx.store.index("similarity").nearest(vector, 5)
await tx.done
```

先在升级事务中用 `store.createIndex("similarity", "vector", {dimensions: vector.length})` 创建索引，并为每条记录写入 `vector` 字段。生成向量时应在事务外等待网络请求。更换嵌入模型后，重新生成已有记录的向量，再用相同模型检索。

## Linux 工作容器

签名插件声明 `workspace.execute` 后，可在具有工作容器的 Agent 调用 Action 期间访问该容器。授权涵盖整个 Linux 工作目录和命令执行。只给信任的插件启用该权限。预览、普通后台通知和没有工作容器的会话无法执行。插件私有存储的 ContainerURL 也不能用于执行命令。

宿主按当前调用选择工作区。和 Agent 一样，插件用一个对象传入 `command`，可选 `seconds`、`memoryMiB` 和 `async`。同步结果可读取 `exitCode` 和 `output`，后台任务返回 `status`、`dbKey` 和 `assetUrl`。只有文件操作需要获取 ContainerURL。用 `await api.Workspace.waitShell({dbKey: job.dbKey})` 等待本会话的任务结束，读取最终状态和输出 Asset URL。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await api.Assets.write(asset, await api.Text.encode("done"))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS 按 `/workspace` 下的相对路径访问普通文件和目录，拒绝路径越界和符号链接。打开文件时获取当前版本，读取使用这份快照，写入成功或 Library 写事务提交后 Shell 即可看到结果。如果 Shell 修改了文件，关闭旧句柄、重新打开并合并改动，再重试。多个读取句柄可以并存，写入需要独占。单次文件传输上限为 128 MiB。工作容器文件不能申请 ownership，也不能直接转授。

工作容器 URL 随当前调用上下文传递。将它保存在插件数据中不能延长执行权限。每个被调用的服务都要单独声明执行权限。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/library.md) · [English](../i18n/en/plugins/library.md) · [日本語](../i18n/ja/plugins/library.md) · [한국어](../i18n/ko/plugins/library.md) · [Español](../i18n/es/plugins/library.md) · [Français](../i18n/fr/plugins/library.md) · [Deutsch](../i18n/de/plugins/library.md)
<!-- /doc-languages -->
