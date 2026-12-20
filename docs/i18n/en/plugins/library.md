# Libraries and container files

Use `api.Storage.listLibraries()` to list available Libraries and parameterized queries. Pass the chosen `kind` and `scope` to `getLibrary` for its AssetURL. Where the provider supports observation, `Library.watch(url)` yields changes after commit. Use `read` for the latest records. Restorable sources can deliver to the Inbox with `Communications.subscribeFlow({flow})`.

Use `api.Storage.listLibraries()` to discover authorized Libraries and their query scopes. Pass the AssetURL from `api.Storage.getLibrary(kind, scope)` to `api.Library.read(url)`. A Library is a SQLite file. Documentation and templates in signed packages use `application/vnd.sqlite3`. Read package templates from `template/root`. Prefer `await using` (Explicit Resource Management) to release each scope.

Use `api.Library.transform(url)` for editing and `upgrade(version)` for authorized schema changes. Leaving an `await using` scope calls `finish()` and commits successful edits. A failed Library operation rolls back the transaction. The example stores a record in the plugin's private directory.

In the manual, the `root` record in the `index` store lists each topic's `key`, `title`, `sections` and `assetUrl: AssetURL`. The `topics` store uses text topic keys and holds `text` and `assetUrl: AssetURL`.

The public knowledge catalog from `getLibrary("catalog")` uses AssetURL objects as keys in its `entries` store. Each record contains `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` and `writable`. Pass an entry's `assetUrl` object directly to read, search or edit authorized content. The `library` field identifies the owning Library's index Asset.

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

- A `ContainerURL` identifies a storage container and a `PathURL` identifies a file or directory. Both remain with the original owner. The package name and signing certificate together identify a plugin.
- `getDirectory(container, "")` returns the root PathURL; `stat(path)` inspects a file or directory. `rename(path, newName)` renames within the same parent and follows the locking and conflict rules of `move`. Roots and managed files cannot be renamed.
- `api.ContainerFS.open` defaults to read access. While a write handle is open, no other read or write handle can open the same file. At the end of the call, the host releases remaining handles and aborts uncommitted transactions.
- `api.Assets.openRead` provides a readable byte stream and `api.Assets.openWrite` returns a writable byte stream that commits an atomic replacement on close. Do not write a file directly while a database connection is open.
- To share an Asset with another plugin, use the URL returned by `api.Assets.grant(asset, packageName, ["read"])`. A grant is valid only in the preset in which it was issued. For each access, the host verifies the signing identities, enabled status and preset scopes of the original owner, intermediate grantors and recipient. To delegate access you need `ownership` and each right you grant. Revoking a grant also revokes downstream grants. Close a write handle before notifying the recipient.
- `store.iterate(range, direction)` returns an async iterator. Indexes support `unique` and `multiEntry`. String fields are automatically indexed with FTS5. Queries shorter than three characters use short-text matching. Declare `dimensions` explicitly for a vector index and use `index.nearest(vector, limit)` for exact cosine search.
- `LibraryKey` supports strings, numbers, standard `TypedURL<URLType>` objects and compound array keys containing these values, such as `["entry", assetUrl]`. Reads, writes, range bounds (`only`, `lower`, `upper`) and cursors use the same key types. Pass URL keys as objects and reuse the `key` and `primaryKey` returned by a cursor in later lookups. Individual Libraries can restrict key types.
- To delete rows in a single read/write transaction, use `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. An index cursor resumes from the pair of index key and primary key. Deleting the current row does not skip its successor. Changing an index key can move a row ahead of the cursor and make it appear again.

## Subscribe to committed changes

For authorized `memory` and the current session’s `history`, changes and their Inbox notifications are saved in the same transaction. Subscriptions can wake the agent and continue delivering after the same session reopens.

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox notifications and subscriptions from `api.Communications.inboxStatus()` both describe a Library source as `{type:"library", url:AssetURL}`. When `source.type === "library"`, pass `source.url` directly to `api.Library.read`.

Importing history sends no retrospective notifications. An agent reply triggered by a history notification remains readable in history and observable in the live Flow. That reply does not notify the same history subscription again, preventing a wake-up loop.

`world`, `facts` and room-scoped `research` observe the current authorized room. Preset-scoped `research` and `knowledge` observe the current authorized preset resources. Subscriptions resume after reopening the same session and emit `invalidate` after relevant changes commit. Research drafts generate no notifications until they enter the cache. Each room or preset observation source retains its latest 64 change revisions for catch-up. After a notification, use `await using` with `Library.read` to read the current records.

The `chats` Library also supports persistent `Library.watch(url)` subscriptions. Directory and management views observe changes to chats and memberships visible to the caller. A `history` view also observes the authorized history of a specific Chat UUID. With `current:true` the returned URL still refers to the Chat selected at that time. The `query`, `before` and `limit` filters affect reads only. Notifications report committed revisions of the permitted projection, preserving the boundaries of other people's private chats and messages the caller could not read before joining. Losing permission, a membership grant or an eligible role invalidates the subscription. Rejoining requires a new subscription. A still-authorized subscription catches up when the same session reopens. Branches do not inherit observation registrations.

For other projections, check the `watch` mode in `Storage.listLibraries()`, the provider’s capabilities and current permissions. Inbox subscriptions require a restorable source.

## Text embeddings and vector indexes

Call `embed(text)` or `embed(asset, modality)`. An AssetURL requires one of `text`, `image`, `video` and `audio`. Its media type must match. The current text embedding path rejects non-text modalities. Finish the network request before taking an edit scope.

In model settings, choose a separate OpenAI-compatible provider and model for text embeddings. Embeddings are disabled by default and the setting is shared by both assignment modes. The host sends the given text to the provider only on an explicit call. Plugins must declare the `model` permission. Agents use `await api.Library.embed(text)`.

```ts
const vector = await api.Library.embed("Tides in the harbor")
await using read = await api.Library.read(asset)
return await read.store("notes").index("similarity").nearest(vector, 5)
```

Create the index in an upgrade transaction using `schema.createIndex("notes", "similarity", "vector", {dimensions: vector.length})` and write the `vector` field on each record. Await network requests for embeddings outside the transaction. When switching embedding models, re-embed existing records and use the same model for searches.

## Linux workspace container

The workspace runs Alpine Linux 3.25 ARM64 (`aarch64`). The upgrade preserves existing files, checkpoints and branches. Rebuild legacy x86-64 ELF binaries, Python native extensions and npm native dependencies for Linux ARM64 as needed.

A signed plugin declaring `workspace.execute` can access a Linux workspace during an Action invocation from an agent with a workspace. That access covers the entire workspace and command execution. Grant it only to trusted plugins. Previews, ordinary background notifications and sessions without a workspace cannot execute commands. A plugin's private storage ContainerURL cannot be used to execute commands.

`Workspace.shell(input)` waits within the current execution. `Workspace.startShell(input)` starts a background job and returns its `id`. Observe it with `watchShell({id})` or await its terminal result with `waitShell({id})`. An agent can subscribe to the job Flow with `Communications.subscribeFlow({flow})` for delivery to the session Inbox. Ending collection releases the reader. Call `cancelShell({id})` to cancel the job. Output AssetURLs remain subject to resource permissions.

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

ContainerFS accesses regular files and directories under `/workspace` by relative path. It rejects paths outside the workspace and symbolic links. An open file is read from a snapshot of the version at open time. The shell sees a successful write or committed Library transaction. If the shell changes a file, close the old handle, reopen it, merge the changes and retry. Multiple readers can coexist. Writing requires exclusive access. A single file transfer is limited to 128 MiB. Workspace files do not support `ownership` and cannot be delegated directly.

The workspace URL is scoped to the current invocation. Saving it in plugin data does not extend execution access. Each service invoked must declare its own execution permission.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · **English** · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
