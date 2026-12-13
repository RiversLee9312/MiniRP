# Library 与容器文件

每个 Library 是单独的 SQLite 文件。签名包中的文档和模板使用 `application/vnd.sqlite3`。插件可将有读取权限的 AssetURL 传给 `api.library.open(url)` 打开只读快照。包内模板保存在 `template` 仓库的 `root` 记录中。读取后调用 `await db.close()`。版本升级和写事务需要可写的文件句柄。

以下示例在插件自己的私有目录中保存一条记录，使用 Promise 和事务回调。只有通过 `upgrade` 升级版本时，才能增删对象仓库和索引。事务回调抛出异常时回滚，正常返回时提交。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.storage.plugin()
    const file = await api.containerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.containerFS.open(file, ["read", "write"])
    try {
        const db = await api.library.open(asset, {
            version: 1,
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            return await db.transaction("notes", "readwrite", async tx => {
                const notes = tx.objectStore("notes")
                await notes.put({ id: "today", title: "夜空", body: "第一颗星" })
                return await notes.search("第一颗")
            })
        } finally { await db.close() }
    } finally { await api.containerFS.close(asset) }
}
```

- `ContainerURL` 标识存储区，`FileURL` 标识文件。二者都属于原所有者。插件身份由包名和签名共同确定。
- `containerFS.open` 默认只读。持有写句柄期间其他读写句柄无法打开同一文件。调用结束时宿主释放剩余句柄并中止未提交事务。
- `assets.open` 提供字节流，`assets.write` 接受 Blob、ArrayBuffer、Uint8Array 和字节流，写入完成后原子替换。打开数据库期间不可直接改写文件。
- 跨插件传递资源使用 `assets.grant(asset, packageName, ["read"])` 返回的 URL。授权只在签发时所在的预设中生效。每次使用都校验原所有者、中间转授方和接收方的签名身份、启用状态及预设范围。转授要求拥有 `ownership` 和每一项所授权限，撤销会同时撤销下级授权。打开写句柄的所有者应先关闭句柄再通知接收方。
- `store.openCursor(range, direction)` 返回异步迭代器。索引可选 `unique`、`multiEntry`。字符串字段自动进入 FTS5，长度不足三个字符的查询使用短词匹配。向量索引需显式声明 `dimensions`，通过 `index.nearest(vector, limit)` 做精确余弦检索。

## 文本嵌入与向量索引

在模型设置中为文本嵌入单独选择 OpenAI 兼容的提供商和模型。默认关闭，两种分配模式共用这一项。仅在显式调用时才把指定文本发送到该提供商。插件必须声明 `model` 权限。Agent 使用 `await skills.library.embed({text})`。

```ts
const vector = await api.library.embed("港口的潮汐")
const results = await db.transaction("notes", "readonly", tx =>
    tx.objectStore("notes").index("similarity").nearest(vector, 5))
```

先在升级事务中用 `store.createIndex("similarity", "vector", {dimensions: vector.length})` 创建索引，并为每条记录写入 `vector` 字段。生成向量时应在事务外等待网络请求。更换嵌入模型后，重新生成已有记录的向量，再用相同模型检索。

## Linux 工作容器

签名插件声明 `workspace.execute` 后，可在具有工作容器的 Agent 调用 Action 期间访问该容器。授权涵盖整个 Linux 工作目录和命令执行。只给信任的插件启用该权限。预览、普通后台通知和没有工作容器的会话无法执行。插件私有存储的 ContainerURL 也不能用于执行命令。

```ts
const workspace = await api.storage.workspace()
await api.workspace.shell(workspace, "printf ready > status", { seconds: 10 })
const file = await api.containerFS.getFile(workspace, "status")
const asset = await api.containerFS.open(file, ["read", "write"])
try {
    const {text} = await api.text.read(asset)
    if (text === "ready") await api.assets.write(asset, await api.text.encode("done"))
} finally {
    await api.containerFS.close(asset)
}
```

ContainerFS 按 `/workspace` 下的相对路径访问普通文件和目录，拒绝路径越界和符号链接。打开文件时获取当前版本，读取使用这份快照，写入成功或 Library 写事务提交后 Shell 即可看到结果。如果 Shell 修改了文件，关闭旧句柄、重新打开并合并改动，再重试。多个读取句柄可以并存，写入需要独占。单次文件传输上限为 128 MiB。工作容器文件不能申请 ownership，也不能直接转授。

工作容器 URL 随当前调用上下文传递。将它保存在插件数据中不能延长执行权限。每个被调用的服务都要单独声明执行权限。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/library.md) · [English](../i18n/en/plugins/library.md) · [日本語](../i18n/ja/plugins/library.md) · [한국어](../i18n/ko/plugins/library.md) · [Español](../i18n/es/plugins/library.md) · [Français](../i18n/fr/plugins/library.md) · [Deutsch](../i18n/de/plugins/library.md)
<!-- /doc-languages -->
