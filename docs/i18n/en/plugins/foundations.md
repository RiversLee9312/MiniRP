# Plugins and Skills

Every public capability uses the standard Skill model. Skill names use PascalCase. Actions, Hooks and parameters use camelCase. Whenever a Skill capability is unclear, use `api.Skills.list()` and then `inspect(url)` after activation to check the current contract. Use `open(url)` to call an available Skill. Agents pass a listed SkillURL to the `activateSkill` model tool. Plugins discover their authorized Skills directly. Assets is active by default for eligible agents.

## Public names

- Plugin package names contain 1 to 150 ASCII lowercase letters, digits, or dots. The first and last characters must be letters or digits. Valid examples include `example.reports2`, `7tools`, and `example..reports`. The host reserves `base`, `minirp`, `minichat`, and the dotted namespaces under the latter two.
- Skills, declared types, imported types, and their local aliases use PascalCase (`[A-Z][A-Za-z0-9]*`), such as `RoomReports` and `SavedLine2`. Actions, Hooks, methods, parameters, and fields use camelCase (`[a-z][A-Za-z0-9]*`), such as `readReport`, `onReport`, and `roomId`. Use only ASCII letters and digits after the first letter. `room_reports`, `Saved_Line`, and `room-id` are invalid.
- In `api.Library`, `Library` is a Skill name. `Selector` names a type and its constructor. `constructor`, `[Symbol.asyncIterator]`, and TypeScript index signatures are language constructs.
- The host can still identify packages signed under a legacy name. Publishing a package whose old name contains an underscore requires a compliant new name. The package name is part of the signed identity, so update URLs and dependency declarations to use the new name.

## Ripgrep: search and edit

Search patterns and `find` must contain 1 to 1,048,576 units: UTF-16 code units for text or bytes for binary.

Use `await api.Ripgrep.search(options)` and `await api.Ripgrep.replace(options)` with exactly one of `string`, `blob`, `asset`, or `path`. String offsets use UTF-16 code units; binary offsets use bytes. Blob results preserve MIME. Asset and PathURL access is authorized by the host.

For large ordinary files, search for a literal and pass the returned `start`, `end` and `version` to replace. ContainerFS streams range-only edits and checks the source version before publishing. Regex searches and `find` replacements buffer ordinary files up to 128 MiB. Use record keys and JSON Pointers for `.library` files. Corrupt libraries cannot be edited as text.

Search accepts `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset`, and `mode`. Matches include `start`, `end`, and captures. `mode: "files"` returns a paged `files` list and `fileCount`.

Each edit targets the original input: `{start,end,replace?,expect?}` replaces a half-open range; equal offsets insert and omitted replacement deletes. `{find,replace?,all?}` requires exactly one match by default. Regex edits use `{find,regex:true,replace,all?}` and support `$1`, `$<name>`, `$&`, and `$$`. Invalid, overlapping, or conflicting edits fail validation. `dryRun` validates without publishing. Directory edits preflight all targets and then commit each file atomically; concurrent changes or interruption may leave earlier files committed. Errors identify the failed PathURL.

## Start with one call

Write plugins in TypeScript and compile them to JavaScript for publication. In Code Mode, agents use PsychoScript to invoke activated Skills. Both callers use the same Skill contract.

Export public capabilities exclusively through standard Skill declarations. Use PascalCase for Skill names and camelCase for Actions, Hooks and parameters. Keep detailed signatures and examples in the documentation Library. Use `Skills.inspect` for the contract available to the current caller.

Every public capability is exported through a Skill. Plugins can register internal handlers and event sources. Another plugin can call or subscribe only if it passes the exporting Skill's access check. Knowing the URL grants no access by itself.

Harness and built-in plugins follow the same contract. Register public C# Actions and read-only `SkillHook<T>` fields through their owning Skill. Discovery, binding, dispatch, reads and subscriptions must use that registered contract and recheck the current caller's access. Internal addresses, custom dispatch paths and privileged shortcuts must never bypass registration or authorization. A shortcut must use the same authorized Skill client.

## Declare a Skill for plugin callers

Register one AssetURL per Skill in `manifest/root` of `manifest.library`. This excerpt uses package `example.reports`.

```json
{
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{"type": "asset", "href": "minirp://assets/example.reports/guide"}]
}
```

Use a distinct public, read-only SQLite Library in this package for each Skill. Create all six stores even when some are empty.

| Store | Key | Value |
| --- | --- | --- |
| `metadata` | `root` | `name`, `version`, `title`, `summary`, `access` and optional `important`, `stateEntries`, `guide` |
| `exportedTypes` | Type Identifier | An `alias`, `interface` or `class` declared by this Skill, with `id` equal to the key |
| `importedTypes` | Type Identifier | `{id}` for the SDK and this package, `{id, signer, version, digest}` for third-party packages |
| `actions` | Method name | `name`, `title`, `arguments`, `result`, `desc`, `example` and optional metadata |
| `hooks` | Field name | `name`, event value `type`, `summary` and `desc` |
| `cards` | Card ID | `id`, `title`, `desc`, `showable`, `program` and optional state and labels |

Declare and reference named types as `package.Skill.Type`, for example `example.reports.Reports.ShiftReport`. Package names use lowercase ASCII letters, digits and dots, and cannot start or end with a dot. Skill and type names use PascalCase. Action, Hook, method, field and parameter names use camelCase. These names use ASCII letters and digits. Aliases for qualified names are local to TypeScript source. Action inputs and results and Hook values can use serializable imported types. Field types and default generic arguments resolve in the declaring Skill. Explicit generic arguments resolve in the referencing Skill. Recursive data types cannot cross the call boundary.

Run `dotnet run --project sdk/MiniRP.Plugin.Tool -- type identify <provider.plugin> <package.Skill.Type>` to get a third-party import record. Add it to `importedTypes` keyed by `id`, then put the original signed archive at `type-dependencies/<package>.plugin` in your project. `signer` is the signing certificate’s SHA-256 fingerprint, `version` is the positive integer from the provider Skill’s `metadata.version`, and `digest` binds the signed Skill documents and transitive type dependencies. Packaging and loading both check these values and the provider Skill’s access policy before compiling RPC validation from the external types. Type-only imports work offline without installing the provider or running its code. To call the provider too, list it in `dependencies` and enable an installed package with the matching signer and contract. Each call still requires authorization.

This `metadata/root` record allows calls from plugins in the same trusted group.

```json
{
  "name": "Reports", "version": 1, "title": "Reports", "summary": "Save and refresh reports.",
  "important": "Keep credentials out of reports.",
  "access": { "plugins": ["protected"] }
}
```

Each entry of `arguments` declares one field of the input object. Use the resolved value type for `result.type`. For streaming Actions use `kind:"stream"` and the type of one item. `availableIn` can restrict a member to `plugin` or `codemode`. Include code in `example` for each supported environment. See `SkillLibraryRows` in the SDK and the [walkthrough](getting-started.md).

Use a separate public, read-only Library for longer guides. In `metadata.guide` set `library` to its AssetURL and `table` to the article store. Each record is keyed by `id` and contains `id`, `title`, `summary`, `content` and an optional integer `order`.

## Migrate from an older version

Create a separate Library for each Skill. Move the name, summary and access policy to `metadata/root` and split operations and events by member name. Register implementations under `globalThis.skills[name]`. Callers use a SkillURL or a unique short name.

When upgrading an installed signed package, keep its short ID, package name, and signing certificate. Old packages stay disabled until upgraded. After upgrading, the first `api.Storage.getContainerAssetURL("plugin", {scope:scope})` call for a scope that used the old `db` API migrates that scope's data. Open `data.library` through `api.ContainerFS` and read or update the `entries` store through `api.Library` with the original keys. Migrated records contain `content`, `revision` and `updatedAt`. The host verifies the migration before switching and keeps the old database for rollback. The current invocation determines the `session`, `chat`, `room` and `preset` scopes. You can still open an existing `state.library` separately.

To return authorized resources, set `assetResult: true` on the Action and declare its result as `AssetURL` or an array of Asset URLs. Reference cards from the same Library’s `cards` store in the Action’s `presentation`.

## Choose who can access the Skill

- `access.plugins` accepts `private`, `protected`, `public`, and explicit `{packageName, signer}`. The signer is a 64-digit hexadecimal SHA-256 certificate fingerprint. Legacy `*` means public. `same-signer` uses certificate matching only when neither side specifies a group; otherwise both must also belong to the same group.
- `access.visibility` adds a further restriction: `private` is self only, `protected` requires the same trusted group, and `public` still requires role or plugin authorization, preset scope, and resource rights.
- A plugin `groupId` uses reverse-domain notation and defaults to its package name. The host verifies certificate fingerprints and rejects the same group with a different signer. A preset may declare a group in the same format, trusted only within that preset; by default its UUID isolates it. Copying a preset or matching a plugin name does not grant its group rights. `base` is reserved.
- Skill methods receive `(input, api)`. `api.Harness.selfUUID` and `callerUUID` identify the current subject and immediate caller; `execution` and `callerExecution` identify their executions. Use `await api.Harness.getCaller()` or `await api.Harness.getExecution(id)` for the current or immediate upstream execution. Nested calls do not inherit earlier callers’ permissions. UUIDs are not credentials.
- `access.agents` lists agent roles. Without this field, agents cannot see the Skill. An agent must match a listed role and activate the Skill to use it.
- You can combine both groups. The runtime also checks signature, installation status and preset scope. Passing an AssetURL still requires permission to access the Asset itself.

## Discover and use a Skill in a plugin

Callers can type their client with a TypeScript interface. The publisher reads the Action and Hook declarations from the Skill Library.

Host searches stream text literals with case, context and pagination options; very long context lines still require memory. Regex searches and replacements remain subject to the per-resource size limit. Regex uses JavaScript-style syntax; some edge expressions can differ between the host and local runtime.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** Save a report and return the saved value. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Emit the latest report after saving it. */
    readonly ready: HookField<{ line: string }>
}
```

The publisher implements `report` on `globalThis.skills.Reports`. Pass its SkillURL to obtain write-only Hook fields. `emit` completes when the host accepts the event.

```ts
const skillUrl = {type:"skill", href:"minirp://skills/example.reports/Reports"} as const
const output = api.Hooks.source<Reports>(skillUrl)
await output.ready.emit({ line: "Handover complete" })
```

A consumer calls `await api.Skills.open<Reports>(skillUrl)` to get a client.

Read a Hook through its field on that Skill client, such as `reports.ready`. Pass the field to a Flow adapter or call `current()` or `next()` on it. Hook URLs identify subscription and documentation targets. For a background task, match the receipt's task ID in the owning Skill's status field.

```ts
const reports = await api.Skills.open<Reports>(skillUrl)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "Handover complete" })
const after = await update
```

`current()` reads the current value or returns `undefined` before the first emission. `next()` waits for a value emitted after the call. State is isolated by preset, plugin installation and field, and lives only in memory. Reloading or restarting clears it. Write persistent state to a Library.

## Choose a consumption model

```ts
for await (const report of api.Hooks.stateFlow(reports.ready)) {
    if (report.line === "Handover complete") break
}
```

- `stateFlow(field)` offers `current()`. Its first iteration reads existing state and later iterations conflate equal values. Slow consumers only see the latest state.
- `sharedFlow(field)` starts receiving new values when its next item is first requested. It retains duplicates and does not replay current state. Each iterator buffers its own 64 values, preserving their original order and prefix; if new values arrive after the buffer is full, consuming the buffered prefix then throws `FlowGapError` (`code: "flow_gap"`, `needsResync: true`, `skipped` is the number of skipped values) and closes that iterator instead of yielding the gap as a business value. `stateFlow` still conflates to the latest state.
- End consumption with `break` or the iterator's `return()`. The host releases remaining readers when a plugin call or a single `exec` ends. A hot stream does not end on its own.

Agents use the same Skill client and fields after activating the Skill. In Code Mode, use `api.Hooks.stateFlow` or `api.Hooks.sharedFlow`. To receive notifications across turns, explicitly subscribe and unsubscribe through the `api.Hooks` Skill. Notifications and current state are kept separately.

```ts
const reports = await api.Skills.open({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const flow = api.Hooks.sharedFlow(reports.ready)
const {id} = await api.Communications.subscribeFlow({flow})
return id
```

When a Room or Preset Library `Library.watch` Shared subscription encounters observation history beyond the retention window, an epoch reset or a history discontinuity, the Inbox receives a locator-only gap notification with `kind: "gap"`, `needsResync: true` and `reason` set to `"retention"`, `"epoch"` or `"discontinuity"`. It carries no business payload, and the `flows` Library has no fake value for that gap. After emitting the notification, the host advances the subscription cursor to the current revision; the caller rereads the current Library and then consumes later events. Skipping numbers in the Hook journal's global `seq` across different sources is normal and does not alone report a gap.

## Distinguish input and result variants

Use 2 to 32 object variants in one method signature. Give each variant an exclusive required field, or use a shared required field with a different literal value in each variant.

```ts
type Source = { string: string } | { blob: Blob } | { asset: AssetURL } | { path: PathURL }
type Result = { kind: "ok", size: number } | { kind: "error", message: string }
interface Inspector {
  inspect(input: Source): Promise<Result>
}
```

Plugins and Code Mode share the same contract. Missing required fields, mixed variants and extra fields are rejected. URLs identify resource types without granting access. Pass binary data directly as Blob, Uint8Array or ArrayBuffer.

## Static subscriptions

Read the HookURL from `hooks.ready.url` in `api.Skills.inspect(skillUrl)`. Map it in `actions.subscriptions` to an Action in the receiving package that returns `Promise<void>`.

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"skill":{"type":"skill","href":"minirp://skills/example.reader/Archive"},"method":"save"}
}]
```

The runtime manages delivery queues, deadlines and exceptions separately for each plugin. Before publishing a static Hook notification, it reserves queue space for every pending listener; if any queue is full, the publish fails before producing effects so the caller can retry, and a notification is no longer accepted while skipping a static subscription. A subscription grants no RPC permission to the publisher and adds no Asset permissions.

Host lifecycle events also map through `actions.subscriptions` to an Action in the receiving package that returns `Promise<void>`. For example, map `minirp://hooks/minirp.app/chat-loaded` to `observe(input: {name: string})`. The host chooses accessible fields based on the current preset scope and permissions, then delivers the fields declared by the handler's parameter. The original manifest `hooks` bindings still serve local callbacks. A typed subscription takes precedence when both are present for the same event.

## Read documentation as needed

Use `api.Skills.inspect` for the authorized members and `documentation` reference. Read `metadata/root` for the summary, then fetch individual Actions, Hooks, types or cards.

```ts
const skill = await api.Skills.inspect("Reports")
await using doc = await api.Library.read(skill.documentation)
return (await Selector.where(Selector.key().eq("report")).select(doc.tables.actions).result())[0]
```

Use `await using` for a Library scope. Call `api.Library.read(url)` to read or `api.Library.modify(url)` to edit. Leaving the scope calls `finish()` automatically and commits successful edits. A failed Library operation rolls back the transaction. Get the URL from `api.Storage.getLibraryAssetURL(kind, scope)` or a documentation reference. The host rechecks access on use and filters documentation records to the active, authorized Skill members.

See the [built-in Skill index](host-skills.md), [Files and Libraries](library.md), and [Packaging and signature verification](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · **English** · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
