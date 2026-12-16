# Libraries and container files

Each Library is a separate SQLite file. Documentation and templates in signed packages use `application/vnd.sqlite3`. A plugin can pass a readable AssetURL to `api.Library.openDB(url)` to open a readonly snapshot. Package templates are stored as the `root` record of the `template` store. Call `await db.close()` after reading. Version upgrades and write transactions require a writable file handle.

The example stores a record in the plugin's private directory. Object stores and indexes can only be created or deleted during a version upgrade through `upgrade`. `db.transaction` synchronously returns a transaction; await `tx.done` after the operations to confirm automatic commit. Call `tx.abort()` to roll back explicitly.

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
            await notes.put({ id: "today", title: "Night sky", body: "The first star" })
            const results = await notes.search("first")
            await tx.done
            return results
        } finally { await db.close() }
    } finally { await api.ContainerFS.close(asset) }
}
```

- A `ContainerURL` identifies a storage container and a `PathURL` identifies a file or directory. Both remain with the original owner. The package name and signing certificate together identify a plugin.
- `getDirectory(container, "")` returns the root PathURL; `stat(path)` inspects a file or directory. `rename(path, newName)` renames within the same parent and follows the locking and conflict rules of `move`. Roots and managed files cannot be renamed.
- `api.ContainerFS.open` defaults to read access. While a write handle is open, no other read or write handle can open the same file. At the end of the call, the host releases remaining handles and aborts uncommitted transactions.
- `api.Assets.open` provides a byte stream. `api.Assets.write` accepts a Blob, ArrayBuffer, Uint8Array or byte stream and replaces the file atomically on completion. Do not write the file directly while a database connection is open.
- To share an Asset with another plugin, use the URL returned by `api.Assets.grant(asset, packageName, ["read"])`. A grant is valid only in the preset in which it was issued. For each access, the host verifies the signing identities, enabled status and preset scopes of the original owner, intermediate grantors and recipient. To delegate access you need `ownership` and each right you grant. Revoking a grant also revokes downstream grants. Close a write handle before notifying the recipient.
- `store.iterate(range, direction)` returns an async iterator. Indexes support `unique` and `multiEntry`. String fields are automatically indexed with FTS5. Queries shorter than three characters use short-text matching. Declare `dimensions` explicitly for a vector index and use `index.nearest(vector, limit)` for exact cosine search.
- To delete rows in a single read/write transaction, use `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. An index cursor resumes from the pair of index key and primary key. Deleting the current row does not skip its successor. Changing an index key can move a row ahead of the cursor and make it appear again.

## Text embeddings and vector indexes

In model settings, choose a separate OpenAI-compatible provider and model for text embeddings. Embeddings are disabled by default and the setting is shared by both assignment modes. The host sends the given text to the provider only on an explicit call. Plugins must declare the `model` permission. Agents use `await api.Library.embed(text)`.

```ts
const vector = await api.Library.embed("Tides in the harbor")
const tx = db.transaction("notes", "readonly")
const results = await tx.store.index("similarity").nearest(vector, 5)
await tx.done
```

Create the index in an upgrade transaction using `store.createIndex("similarity", "vector", {dimensions: vector.length})` and write the `vector` field on each record. Await network requests for embeddings outside the transaction. When switching embedding models, re-embed existing records and use the same model for searches.

## Linux workspace container

A signed plugin declaring `workspace.execute` can access a Linux workspace during an Action invocation from an agent with a workspace. That access covers the entire workspace and command execution. Grant it only to trusted plugins. Previews, ordinary background notifications and sessions without a workspace cannot execute commands. A plugin's private storage ContainerURL cannot be used to execute commands.

The host selects the workspace for the current invocation. Plugins and agents pass one object with `command` and optional `seconds`, `memoryMiB` and `async`. Synchronous results include `exitCode` and `output`. Background jobs return `status`, `dbKey` and `assetUrl`. Obtain a ContainerURL only for file operations. Use `await api.Workspace.waitShell({dbKey: job.dbKey})` to wait for the job in the same session and read its terminal status and output Asset URL.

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

ContainerFS accesses regular files and directories under `/workspace` by relative path. It rejects paths outside the workspace and symbolic links. An open file is read from a snapshot of the version at open time. The shell sees a successful write or committed Library transaction. If the shell changes a file, close the old handle, reopen it, merge the changes and retry. Multiple readers can coexist. Writing requires exclusive access. A single file transfer is limited to 128 MiB. Workspace files do not support `ownership` and cannot be delegated directly.

The workspace URL is scoped to the current invocation. Saving it in plugin data does not extend execution access. Each service invoked must declare its own execution permission.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · **English** · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
