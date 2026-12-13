# Libraries and container files

Each Library is a separate SQLite file. Documentation and templates in signed packages use `application/vnd.sqlite3`. A plugin can pass a readable AssetURL to `api.library.open(url)` to open a readonly snapshot. Package templates are stored as the `root` record of the `template` store. Call `await db.close()` after reading. Version upgrades and write transactions require a writable file handle.

The example stores one record in the plugin's private directory using Promises and a transaction callback. Object stores and indexes can only be created or deleted during a version upgrade through `upgrade`. Throwing in the transaction callback rolls back the transaction and returning normally commits it.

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
                await notes.put({ id: "today", title: "Night sky", body: "The first star" })
                return await notes.search("first")
            })
        } finally { await db.close() }
    } finally { await api.containerFS.close(asset) }
}
```

- A `ContainerURL` identifies a storage container and a `FileURL` identifies a file. Both remain with the original owner. The package name and signing certificate together identify a plugin.
- `containerFS.open` defaults to read access. While a write handle is open, no other read or write handle can open the same file. At the end of the call, the host releases remaining handles and aborts uncommitted transactions.
- `assets.open` provides a byte stream. `assets.write` accepts a Blob, ArrayBuffer, Uint8Array or byte stream and replaces the file atomically on completion. Do not write the file directly while a database connection is open.
- To share an Asset with another plugin, use the URL returned by `assets.grant(asset, packageName, ["read"])`. A grant is valid only in the preset in which it was issued. For each access, the host verifies the signing identities, enabled status and preset scopes of the original owner, intermediate grantors and recipient. To delegate access you need `ownership` and each right you grant. Revoking a grant also revokes downstream grants. Close a write handle before notifying the recipient.
- `store.openCursor(range, direction)` returns an async iterator. Indexes support `unique` and `multiEntry`. String fields are automatically indexed with FTS5. Queries shorter than three characters use short-text matching. Declare `dimensions` explicitly for a vector index and use `index.nearest(vector, limit)` for exact cosine search.

## Text embeddings and vector indexes

In model settings, choose a separate OpenAI-compatible provider and model for text embeddings. Embeddings are disabled by default and the setting is shared by both assignment modes. The host sends the given text to the provider only on an explicit call. Plugins must declare the `model` permission. Agents use `await skills.library.embed({text})`.

```ts
const vector = await api.library.embed("Tides in the harbor")
const results = await db.transaction("notes", "readonly", tx =>
    tx.objectStore("notes").index("similarity").nearest(vector, 5))
```

Create the index in an upgrade transaction using `store.createIndex("similarity", "vector", {dimensions: vector.length})` and write the `vector` field on each record. Await network requests for embeddings outside the transaction. When switching embedding models, re-embed existing records and use the same model for searches.

## Linux workspace container

A signed plugin declaring `workspace.execute` can access a Linux workspace during an Action invocation from an agent with a workspace. That access covers the entire workspace and command execution. Grant it only to trusted plugins. Previews, ordinary background notifications and sessions without a workspace cannot execute commands. A plugin's private storage ContainerURL cannot be used to execute commands.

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

ContainerFS accesses regular files and directories under `/workspace` by relative path. It rejects paths outside the workspace and symbolic links. An open file is read from a snapshot of the version at open time. The shell sees a successful write or committed Library transaction. If the shell changes a file, close the old handle, reopen it, merge the changes and retry. Multiple readers can coexist. Writing requires exclusive access. A single file transfer is limited to 128 MiB. Workspace files do not support `ownership` and cannot be delegated directly.

The workspace URL is scoped to the current invocation. Saving it in plugin data does not extend execution access. Each service invoked must declare its own execution permission.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · **English** · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
