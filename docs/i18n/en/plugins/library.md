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
- PresetAgent opens an existing draft with `PluginDev.projectOpen({id})` or creates one with `projectCreate({name})`. `api.Storage.getContainer("pluginDraft")` returns the current project’s container. Open `manifest.library` with ContainerFS and read the `root` key in the `manifest` store.
- `getDirectory(container, "")` returns the root PathURL; `stat(path)` inspects a file or directory. `rename(path, newName)` renames within the same parent and follows the locking and conflict rules of `move`. Roots and managed files cannot be renamed.
- `api.ContainerFS.open` defaults to read access. While a write handle is open, no other read or write handle can open the same file. At the end of the call, the host releases remaining handles and aborts uncommitted transactions.
- `api.Assets.openRead` provides a readable byte stream and `api.Assets.openWrite` returns a writable byte stream that commits an atomic replacement on close. Do not write a file directly while a database connection is open.
- To share an Asset with another plugin, use the URL returned by `api.Assets.grant(asset, packageName, ["read"])`. A grant is valid only in the preset in which it was issued. For each access, the host verifies the signing identities, enabled status and preset scopes of the original owner, intermediate grantors and recipient. To delegate access you need `ownership` and each right you grant. Revoking a grant also revokes downstream grants. Close a write handle before notifying the recipient.
- `store.iterate(range, direction)` returns an async iterator. Indexes support `unique` and `multiEntry`. String fields are automatically indexed with FTS5. Queries shorter than three characters use short-text matching. Declare `dimensions` explicitly for a vector index and use `index.nearest(vector, limit)` for exact cosine search.
- `db.getAllKeys(store, range?, count?)`, `store.getAllKeys(range?, count?)` and `index.getAllKeys(range?, count?)` return primary keys only, do not return record values and do not relax permissions. They use the same range, order and `count` limit as `getAll`; ordinary key-range scans project keys only, while authorization filtering still runs on the host.
- `LibraryKey` supports strings, numbers, standard `TypedURL<URLType>` objects and compound array keys containing these values, such as `["entry", assetUrl]`. Reads, writes, range bounds (`only`, `lower`, `upper`) and cursors use the same key types. Pass URL keys as objects and reuse the `key` and `primaryKey` returned by a cursor in later lookups. Individual Libraries can restrict key types.
- To delete rows in a single read/write transaction, use `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. An index cursor resumes from the pair of index key and primary key. Deleting the current row does not skip its successor. Changing an index key can move a row ahead of the cursor and make it appear again.

## Preset and template editing (PresetEditing)

`PresetEditing` obtains the current preset's container with `api.Storage.getContainer("preset")`. The container lists only `preset.library`, `templates/<role>.library` and `catalog.library`. These are host-managed real SQLite Libraries: ownership, filenames and renames stay with the host, and raw bytes are not exposed through Assets or LibraryFile. Read and edit them through standard `api.Library.transform(url)` or `api.Library.read(url)` and close file handles after every edit. In `preset.library`, the `preset` store and in `templates/<role>.library` the `template` store keep the editable working record under key `"root"`; a host-only `runnable` store keeps the last validated runnable record. Editors cannot see or modify that store. `catalog.library` has a single read-only `catalog` store with key `"root"`, and the host derives its `templates` and `backgrounds` lists from available templates and installed backgrounds.

Open `preset.library` or a template file with `api.Library.transform(url)`, read the record with `db.get(store, "root")`, update it, write it with `db.put(store, record, "root")` and call `finish()`. The commit goes directly to the real working store, without a legacy projection or whole-file replacement; a schema-valid change that cannot run yet also stays in the working store. `db.diagnostic` (or `diagnostic` in the commit result) reports `Unpublished working version:` or `Unpublished template working version:`, and the host keeps running the last valid version. Keep the root record and unrelated fields, follow the diagnostic and keep editing and committing the same record; once repaired it is promoted to `runnable` and the host configuration and takes effect in the next turn. Schema, permission or store-creation/upgrade failures reject and roll back the whole write. While a preset has an unresolved diagnostic, a template edit returns a diagnostic requiring the preset to be repaired first; after the preset is fixed, waiting template working versions reconcile and publish.

Preset and template Libraries apply combined host-selected permissions: file handle access, `LibraryPolicy` store read/write rules, field read/write rules and the record schema are enforced together. The `preset` store lets the editor change declared preset fields, while identity and host fields such as `id` and `agentTemplateAssets` are not writable by the editor. The `template` store lets the editor change `name` and `instructions`; the host manages `role`, `url` and identity fields. The first edit creates a preset-owned template copy and updates `agentTemplates[role]`. Callers cannot choose another role, create or delete stores, delete or clear the `root` record, or read/write `runnable`. The `catalog` store is read-only for the editor and rejects writes. The catalog file itself remains host-managed by original bytes: if corrupt, the host preserves `.before-catalog-repair` and rebuilds it from currently available resources.

The first read of a legacy `.json` preset creates `preset.library` while the original JSON stays unchanged. An older preset or template Library without `runnable` migrates to the two-store structure on first open and preserves the original bytes as `preset.library.before-preset-editing` or `templates/<role>.library.before-template-editing`. Pending edits in an older session migrate into the working record while original stage records are archived. Before embedded legacy `agentTemplateAssets` move into `templates/<role>.library`, an existing preset Library preserves `preset.library.before-template-assets`; an existing template file wins and is never overwritten. Template structure migration, damage repair and reassignment keep original copies as `templates/<role>.library.before-template-editing`, `.before-template-repair` or `.before-template-reassignment`; preset damage repair keeps `preset.library.before-repair`. Existing backups are not overwritten, damaged files are isolated and other presets remain usable.

Built-in templates remain available through the public template API: each role has a public `application/vnd.sqlite3` template Library at `minirp://assets/minirp.base/agent-<role>` (for example `agent-temporary` for `subagentSpawn`), with the same `template/root` fields `url`, `role`, `name` and `instructions`. A plugin manifest's `agentTemplates` can also list the package's public template Libraries for the same template resolution entry point.

## Subscribe to committed changes

For authorized `memory` and the current session’s `history`, changes and their Inbox notifications are saved in the same transaction. Subscriptions can wake the agent and continue delivering after the same session reopens.

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox notifications and subscriptions from `api.Communications.inboxStatus()` both describe a Library source as `{type:"library", url:AssetURL}`. When `source.type === "library"`, pass `source.url` directly to `api.Library.read`. The subscription list belongs to the Inbox, not Outbox tasks; the full subscription payload is read in the script through `Library.read` or the `Library.watch` Flow.

Flow notifications in the Inbox carry only locator information such as the notification ID, source, revision or status. After receiving one, read the original value with `await api.Storage.getLibrary("flows")` and `api.Library.read`: the `values` store keeps the complete original value keyed by notification ID, and the `notifications` store keeps `{id,source,mode,revision,status,value}`. Reads recheck current permissions; values are unavailable after revocation, a signing identity change or a branch cut.

When a Room or Preset Library `Library.watch(url)` Shared subscription encounters observation history beyond the retention window, an epoch reset or a history discontinuity, it receives a locator-only gap notification with `kind: "gap"`, `needsResync: true` and `reason` set to `"retention"`, `"epoch"` or `"discontinuity"`. It carries no business payload, and neither `values` nor `notifications` in the `flows` Library generates a fake value for that gap. After the gap notification is emitted, the subscription cursor advances to the current revision; reread the current Library first, then consume later events. Skipping numbers in the Hook journal's global `seq` across different sources is normal and does not report a gap based only on non-contiguous numbers.

Importing history sends no retrospective notifications. An agent reply triggered by a history notification remains readable in history and observable in the live Flow. That reply does not notify the same history subscription again, preventing a wake-up loop.

`world`, room-scoped `knowledge` and room-scoped `searchCache` (the legacy `research` address also works) observe the current authorized room. Preset-scoped `searchCache` and the `knowledge` seed in the preset editing context observe the current authorized preset resources. Each room's `knowledge` is an independent snapshot; later changes to the preset seed do not modify that room or notify its subscriptions. Subscriptions resume after reopening the same session and emit `invalidate` after relevant changes commit. Notifications are emitted only after the host commits cache records. Each room or preset observation source retains its latest 64 change revisions for catch-up. After a notification, use `await using` with `Library.read` to read the current records.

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

`Workspace.shell(input)` waits within the current execution, merging stdout and stderr and delivering the complete output up to the guest limit; exceeding the limit fails clearly. `Workspace.startShell(input)` returns `ValueTask<ShellController,ShellOutput>`. The Shell job is managed by the originating session's Outbox; ending the `exec` that created it does not cancel the job. Use `task.watch()` for `SharedFlow<ShellOutput>`, `task.readHistory({cursor?,limit?})` for history (omit arguments for the default history), and `task.controller.cancel()` to request cancellation; with `const outbox = await api.Skills.open("Outbox")`, `outbox.listTasks()` and `outbox.getTask({id})` return the same task reference. The terminal result keeps the fixed inherent AssetURL created at start with the complete output, subject to resource permissions; output values are not replaced by an Asset based on size. The former `waitShell`, `watchShell` and `cancelShell` APIs are removed, and `startShell` no longer exposes a `StateFlow`.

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
