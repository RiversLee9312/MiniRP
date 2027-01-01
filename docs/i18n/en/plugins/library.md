# Libraries and container files

Use `api.Storage.listLibraries()` to discover authorized Libraries. Each entry in `libraries` has `kind`, `title`, `scope` and `modes`. Pass the stable `kind` and the listed `scope` to `api.Storage.getLibraryAssetURL(kind, scope)`. Use `title` as the display label. Entries in `queries` have `scopeSchema` in place of `scope`. Use that schema to construct the query scope. Every lookup requires an explicit scope. Pass `{}` when a resource takes no scope fields. Chat views use `view:"directory"`, `view:"manage"` or `view:"history"`.

`api.Storage.listContainers()` returns entries with `kind`, `title` and `scope`. Pass the chosen `kind` and `scope` to `api.Storage.getContainerAssetURL(kind, scope)` and use the returned ContainerURL with ContainerFS. Where the provider supports observation, `Library.watch(url)` yields changes after commit. Use `read` for the latest records. Restorable sources can deliver to the Inbox with `Communications.subscribeFlow({flow})`.

A Library is a SQLite file. Documentation and templates in signed packages use `application/vnd.sqlite3`. Read package AgentTemplate records from `template/root`. Prefer `await using` to release each scope.

If the Agent’s `Library` Skill is inactive, pass its SkillURL to `activateSkill`. This example reads a chapter in the manual.

```js
await using manual = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))
const [chapter] = await Selector.where(Selector.key().eq("development")).select(manual.tables.knowledge).result()
return chapter.content
```

The manual contains a single `knowledge` table keyed by `id`. Each row contains `id`, `title`, `summary`, `content` and optional `order`.

Use `Library.init(url, schema)` to initialize an empty Library. `Library.read(url)` opens a `LibraryRead` and `Library.modify(url)` opens a `LibraryEdit`. Inspect the current version, definitions and access rules through `db.schema()`. `Library.upgrade(url)` opens a `LibraryUpgrade`. Edit the object returned by `mutableSchema()` in program order. The host advances the version when the schema change commits.

Declare `optional` and `unique` for each field. The field named by `primaryKey` must have `optional:false, unique:true`. Use `unique:false` for fields that allow duplicates. Field types are `string`, `number`, `integer`, `boolean`, `object`, `array` and `json`. A `kind:"key"` index requires `unique` and `multiEntry`. With `multiEntry:true`, array elements generate separate index entries. A `kind:"vector"` index requires `dimensions`, the number of components in each vector.

Chain `where` to require every predicate. `select` returns a lazy `Selection` synchronously. Call `await selection.result()` to fetch rows, or `await selector.eligible(item)` to check the predicates for one item. Chain `set` to update multiple fields. `await transform.apply(target)` executes the write and returns the count. Commit the transaction with `await db.finish()` or by leaving the `await using` scope. A whole-collection update or deletion requires `{all:true}`.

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

Use the same selector with `db.tables.resistors`. Selecting over a plain object tests its property values and preserves their keys. Use `Selector.field("name")` on a dynamic table without field declarations. `Selector.key()` references the current key and `Selector.value()` the whole item. This plugin example saves a record in private storage.

The public knowledge catalog from `getLibraryAssetURL("catalog", {})` uses AssetURL objects as keys in its `entries` store. Each record contains `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` and `writable`. Pass an entry's `assetUrl` object directly to read, search or edit authorized content. The `library` field identifies the owning Library's index Asset.

`await api.Storage.getLibraryAssetURL("flows", {})` returns a read-only Library containing only notifications visible to the current execution.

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

- A `ContainerURL` identifies a storage container and a `PathURL` identifies a file or directory. Both remain with the original owner. The package name and signing certificate together identify a plugin.
- PresetAgent opens an existing draft with `PluginDev.projectOpen({id})` or creates one with `projectCreate({name})`. `api.Storage.getContainerAssetURL("pluginDraft", {})` returns the current project’s container. Open `manifest.library` with ContainerFS and read the `root` key in the `manifest` store.
- `getDirectory(container, "")` returns the root PathURL; `stat(path)` inspects a file or directory. `rename(path, newName)` renames within the same parent and follows the locking and conflict rules of `move`. Roots and managed files cannot be renamed.
- `api.ContainerFS.open` defaults to read access. While a write handle is open, no other read or write handle can open the same file. At the end of the call, the host releases remaining handles and aborts uncommitted transactions.
- `api.Assets.openRead` provides a readable byte stream and `api.Assets.openWrite` returns a writable byte stream that commits an atomic replacement on close. Do not write a file directly while a database connection is open.
- To share an Asset with another plugin, use the URL returned by `api.Assets.grant(asset, packageName, ["read"])`. A grant is valid only in the preset in which it was issued. For each access, the host verifies the signing identities, enabled status and preset scopes of the original owner, intermediate grantors and recipient. To delegate access you need `ownership` and each right you grant. Revoking a grant also revokes downstream grants. Close a write handle before notifying the recipient.

- A `LibraryKey` can be a string, number, typed URL or compound key such as `["entry", assetUrl]`. Pass the full URL object to `Selector.key().eq(assetUrl)`. Individual Libraries may restrict key types.

## Migrate records in an upgrade

Close any scope you already hold for the Library before upgrading. Add a new table to the mutable schema, migrate the records through `edit.tables`, and explicitly delete the old table. Write constraints after repairing affected records. Schema edits take effect in program order within the upgrade, before the next awaited Library operation or commit.

```js
await using edit = await api.Library.upgrade(url)
try {
    const draft = edit.mutableSchema()
    draft.tables.archivedNotes = {...draft.tables.notes}
    const rows = await Selector.all().select(edit.tables.notes).result()
    for (const row of rows) await Transform.insert(row).apply(edit.tables.archivedNotes)
    delete draft.tables.notes
} catch (error) {
    await edit.cancel()
    throw error
}
await edit.finish()
```

`finish()` commits the schema and records together. The host advances the schema version once for a changed schema. `cancel()` closes the edit and rolls back every pending change. If a script throws after a successful write, call `cancel()` before leaving the scope to undo that write.

## Access and constraints

`db.schema().access` has rules for read, modify, upgrade and watch. A table has rules for read, insert, update, remove and removeAll, and an `access.rows` Selector over the record itself. Updates must satisfy the row rule before and after the change. A field has rules for read, insert and update. Its `constraints` is a Selector over the value or `null`.

An Access rule has `status: "allowed"`, `"denied"` with an optional reason, or `"conditional"` with a `condition` Selector. The host evaluates eligible against an authenticated context for the operation. It also checks the resource grant and any provider policy. Each context includes `actorKind`, `actorId`, `scopeKind`, `operation` and `targetKind`. An Agent adds `actorRole`, a plugin adds `packageName`, and a scoped resource has `scopeId`.

| Context | Operation details |
| --- | --- |
| `LibraryAccessContext` | Library operations read, modify, upgrade and watch |
| `TableAccessContext` | `tableName`. Record operations include `key` and a `beforeRow` for read/remove, an `afterRow` for insert, or both for update. removeAll checks the collection as a whole, then remove for each row |
| `FieldAccessContext` | `tableName`, `fieldName`, `key` and the applicable snapshots. `beforeValue` and `afterValue` distinguish `{present:false}` from `{present:true,value}` |

Use the ordinary Selector template to describe a nested expression.

```js
const context = Selector.itemTemplate([{actorId:"", afterRow:{owner:""}}])
const row = context.afterRow.itemTemplate()
const ownedByCaller = Selector.where(row.owner.eq(context.actorId))
```

The type for an Agent creation template is `minirp.api.CodeMode.AgentTemplate`. The `minirp.api.CodeMode.Template` type describes Selector field expressions.

## Key ranges, full-text search and vector queries

On a Library table, `result()` returns an array of records. An exact key lookup returns the match as its first item or an empty array. For a page in key order, project the keys alongside the records. Pass the last key on the page as `afterKey` for the next page.

```js
await using db = await api.Library.read(url)
const papers = db.tables.papers
const key = Selector.key()
const value = Selector.value()
const page = await Selector.where(key.gt(afterKey))
    .orderBy(key).limit(20).select(papers).result({key, value})
const matches = await Selector.where(value.matchesText("electronic components"))
    .limit(20).select(papers).result({key, value})
```

`matchesText` looks for a phrase in the text values of the record. Use `Selector.field("title").matchesText(phrase)` to search a single string field.

To enable vector queries, add an index such as `semantic: {kind: "vector", keyPath: "embedding", dimensions: 3}` to the table schema and declare `embedding` as an `array` field. Use the cosine similarity expression to filter, sort and project the score. Vectors must have the declared dimension, finite components and a nonzero norm. The index definition is included in `db.schema()`.

```js
const score = Selector.field("embedding").cosineSimilarity([1, 0, 0])
const ranked = await Selector.where(score.ne(null))
    .orderBy(score, "desc").limit(10).select(papers).result({key, value, score})
```

Applying another Selector to a Selection only considers the results of the earlier step. Filtering a page narrows that page for both reads and writes.

## Preset and template editing (PresetEditing)

`PresetEditing` obtains the current preset's container with `api.Storage.getContainerAssetURL("preset", {})`. The container lists only `preset.library`, `templates/<role>.library` and `catalog.library`. These are host-managed real SQLite Libraries: ownership, filenames and renames stay with the host, and raw bytes are not exposed through Assets or LibraryFile. Read and edit them through standard `api.Library.modify(url)` or `api.Library.read(url)` and close file handles after every edit. In `preset.library`, the `preset` store and in `templates/<role>.library` the `template` store keep the editable working record under key `"root"`; a host-only `runnable` store keeps the last validated runnable record. Editors cannot see or modify that store. `catalog.library` has a single read-only `catalog` store with key `"root"`, and the host derives its `templates` and `backgrounds` lists from available templates and installed backgrounds.

Open `preset.library` or a template file with `api.Library.modify(url)`, read the record with `const root = Selector.where(Selector.key().eq("root")).select(db.tables[store])` and `const [record] = await root.result()`, update it, write it with `await Transform.set(Selector.value(), record).apply(root)` and call `finish()`. The commit goes directly to the real working store, without a legacy projection or whole-file replacement; a schema-valid change that cannot run yet also stays in the working store. `db.diagnostic` (or `diagnostic` in the commit result) reports `Unpublished working version:` or `Unpublished template working version:`, and the host keeps running the last valid version. Keep the root record and unrelated fields, follow the diagnostic and keep editing and committing the same record; once repaired it is promoted to `runnable` and the host configuration and takes effect in the next turn. Schema, permission or store-creation/upgrade failures reject and roll back the whole write. While a preset has an unresolved diagnostic, a template edit returns a diagnostic requiring the preset to be repaired first; after the preset is fixed, waiting template working versions reconcile and publish.

Preset and template Libraries apply combined host-selected permissions: file handle access, `LibraryPolicy` store read/write rules, field read/write rules and the record schema are enforced together. The `preset` store lets the editor change declared preset fields, while identity and host fields such as `id` and `agentTemplateAssets` are not writable by the editor. The `template` store lets the editor change `name` and `instructions`; the host manages `role`, `url` and identity fields. The first edit creates a preset-owned template copy and updates `agentTemplates[role]`. Callers cannot choose another role, create or delete stores, delete or clear the `root` record, or read/write `runnable`. The `catalog` store is read-only for the editor and rejects writes. The catalog file itself remains host-managed by original bytes: if corrupt, the host preserves `.before-catalog-repair` and rebuilds it from currently available resources.

The first read of a legacy `.json` preset creates `preset.library` while the original JSON stays unchanged. An older preset or template Library without `runnable` migrates to the two-store structure on first open and preserves the original bytes as `preset.library.before-preset-editing` or `templates/<role>.library.before-template-editing`. Pending edits in an older session migrate into the working record while original stage records are archived. Before embedded legacy `agentTemplateAssets` move into `templates/<role>.library`, an existing preset Library preserves `preset.library.before-template-assets`; an existing template file wins and is never overwritten. Template structure migration, damage repair and reassignment keep original copies as `templates/<role>.library.before-template-editing`, `.before-template-repair` or `.before-template-reassignment`; preset damage repair keeps `preset.library.before-repair`. Existing backups are not overwritten, damaged files are isolated and other presets remain usable.

Built-in templates remain available through the public template API: each role has a public `application/vnd.sqlite3` template Library at `minirp://assets/minirp.base/agent-<role>` (for example `agent-temporary` for `subagentSpawn`), with the same `template/root` fields `url`, `role`, `name` and `instructions`. A plugin manifest's `agentTemplates` can also list the package's public template Libraries for the same template resolution entry point.

## Subscribe to committed changes

For authorized `memory` and the current session’s `history`, changes and their Inbox notifications are saved in the same transaction. Subscriptions can wake the agent and continue delivering after the same session reopens.

```js
const url = await api.Storage.getLibraryAssetURL("memory", {})
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox notifications and subscriptions from `api.Communications.inboxStatus()` both describe a Library source as `{type:"library", url:AssetURL}`. When `source.type === "library"`, pass `source.url` directly to `api.Library.read`. The subscription list belongs to the Inbox, not Outbox tasks; the full subscription payload is read in the script through `Library.read` or the `Library.watch` Flow.

Flow notifications in the Inbox carry only locator information such as the notification ID, source, revision or status. After receiving one, read the original value with `await api.Storage.getLibraryAssetURL("flows", {})` and `api.Library.read`: the `values` store keeps the complete original value keyed by notification ID, and the `notifications` store keeps `{id,source,mode,revision,status,value}`. Reads recheck current permissions; values are unavailable after revocation, a signing identity change or a branch cut.

When a Room or Preset Library `Library.watch(url)` Shared subscription encounters observation history beyond the retention window, an epoch reset or a history discontinuity, it receives a locator-only gap notification with `kind: "gap"`, `needsResync: true` and `reason` set to `"retention"`, `"epoch"` or `"discontinuity"`. It carries no business payload, and neither `values` nor `notifications` in the `flows` Library generates a fake value for that gap. After the gap notification is emitted, the subscription cursor advances to the current revision; reread the current Library first, then consume later events. Skipping numbers in the Hook journal's global `seq` across different sources is normal and does not report a gap based only on non-contiguous numbers.

Importing history sends no retrospective notifications. An agent reply triggered by a history notification remains readable in history and observable in the live Flow. That reply does not notify the same history subscription again, preventing a wake-up loop.

`world`, room-scoped `knowledge` and room-scoped `searchCache` observe the current authorized room. Preset-scoped `searchCache` and the `knowledge` seed in the preset editing context observe the current authorized preset resources. Each room's `knowledge` is an independent snapshot; later changes to the preset seed do not modify that room or notify its subscriptions. Subscriptions resume after reopening the same session and emit `invalidate` after relevant changes commit. Notifications are emitted only after the host commits cache records. Each room or preset observation source retains its latest 64 change revisions for catch-up. After a notification, use `await using` with `Library.read` to read the current records.

The `chats` Library also supports persistent `Library.watch(url)` subscriptions. Directory and management views observe changes to chats and memberships visible to the caller. A `history` view also observes the authorized history of a specific Chat UUID. With `current:true` the returned URL still refers to the Chat selected at that time. The `query`, `before` and `limit` filters affect reads only. Notifications report committed revisions of the permitted projection, preserving the boundaries of other people's private chats and messages the caller could not read before joining. Losing permission, a membership grant or an eligible role invalidates the subscription. Rejoining requires a new subscription. A still-authorized subscription catches up when the same session reopens. Branches do not inherit observation registrations.

For other projections, check the `watch` mode in `Storage.listLibraries()`, the provider’s capabilities and current permissions. Inbox subscriptions require a restorable source.

## Text embeddings and vector indexes

Call `embed(text)` or `embed(asset, modality)`. An AssetURL requires one of `text`, `image`, `video` and `audio`. Its media type must match. The current text embedding path rejects non-text modalities. Finish the network request before taking an edit scope.

In model settings, choose a separate OpenAI-compatible provider and model for text embeddings. Embeddings are disabled by default and the setting is shared by both assignment modes. The host sends the given text to the provider only on an explicit call. Plugins must declare the `model` permission. Agents use `await api.Library.embed(text)`.

Get a text vector with `const vector = await api.Library.embed("Tides in the harbor")`. Complete network calls before starting a write transaction. When switching embedding models, re-embed existing records and use the same model for searches.

## Linux workspace container

The workspace runs Alpine Linux 3.25 ARM64 (`aarch64`). The upgrade preserves existing files, checkpoints and branches. Rebuild legacy x86-64 ELF binaries, Python native extensions and npm native dependencies for Linux ARM64 as needed.

A signed plugin declaring `workspace.execute` can access a Linux workspace during an Action invocation from an agent with a workspace. That access covers the entire workspace and command execution. Grant it only to trusted plugins. Previews, ordinary background notifications and sessions without a workspace cannot execute commands. A plugin's private storage ContainerURL cannot be used to execute commands.

`Workspace.shell(input)` waits within the current execution, merging stdout and stderr and delivering the complete output up to the guest limit; exceeding the limit fails clearly. `Workspace.startShell(input)` returns `ValueTask<ShellController,ShellOutput>`. The Shell job is managed by the originating session's Outbox; ending the `exec` that created it does not cancel the job. Use `task.watch()` for `SharedFlow<ShellOutput>`, `task.readHistory({cursor?,limit?})` for history (omit arguments for the default history), and `task.controller.cancel()` to request cancellation; with `const outbox = await api.Skills.open("Outbox")`, `outbox.listTasks()` and `outbox.getTask({id})` return the same task reference. The terminal result keeps the fixed inherent AssetURL created at start with the complete output, subject to resource permissions; output values are not replaced by an Asset based on size. The former `waitShell`, `watchShell` and `cancelShell` APIs are removed, and `startShell` no longer exposes a `StateFlow`.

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

ContainerFS accesses regular files and directories under `/workspace` by relative path. It rejects paths outside the workspace and symbolic links. An open file is read from a snapshot of the version at open time. The shell sees a successful write or committed Library transaction. If the shell changes a file, close the old handle, reopen it, merge the changes and retry. Multiple readers can coexist. Writing requires exclusive access. A single file transfer is limited to 128 MiB. Workspace files do not support `ownership` and cannot be delegated directly.

The workspace URL is scoped to the current invocation. Saving it in plugin data does not extend execution access. Each plugin invoked must declare its own execution permission.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · **English** · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
