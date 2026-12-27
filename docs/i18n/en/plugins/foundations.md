# Plugins and Skills

Every public capability uses the standard Skill model. Skill names use PascalCase. Actions, Hooks and parameters use camelCase. Whenever a Skill capability is unclear, use `api.Skills.list()` and then `inspect(url)` after activation to check the current contract. Use `open(url)` to call an available service. Agents pass a listed SkillURL to the `activateSkill` model tool. Plugins discover their authorized Skills directly. Assets is active by default for eligible agents.

## Ripgrep: search and edit

Search patterns and `find` must contain 1 to 1,048,576 units: UTF-16 code units for text or bytes for binary.

Use `await api.Ripgrep.search(options)` and `await api.Ripgrep.replace(options)` with exactly one of `string`, `blob`, `asset`, or `path`. String offsets use UTF-16 code units; binary offsets use bytes. Blob results preserve MIME. Asset and PathURL access is authorized by the host.

For large ordinary files, search for a literal and pass the returned `start`, `end` and `version` to replace. ContainerFS streams range-only edits and checks the source version before publishing. Regex searches and `find` replacements buffer ordinary files up to 128 MiB. Use record keys and JSON Pointers for `.library` files. Corrupt libraries cannot be edited as text.

Search accepts `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset`, and `mode`. Matches include `start`, `end`, and captures. `mode: "files"` returns a paged `files` list and `fileCount`.

Each edit targets the original input: `{start,end,replace?,expect?}` replaces a half-open range; equal offsets insert and omitted replacement deletes. `{find,replace?,all?}` requires exactly one match by default. Regex edits use `{find,regex:true,replace,all?}` and support `$1`, `$<name>`, `$&`, and `$$`. Invalid, overlapping, or conflicting edits fail validation. `dryRun` validates without publishing. Directory edits preflight all targets and then commit each file atomically; concurrent changes or interruption may leave earlier files committed. Errors identify the failed PathURL.

## Start with one call

Write plugins in TypeScript and compile them to JavaScript for publication. In Code Mode, agents use PsychoScript to invoke activated Skills. Both callers use the same service contract.

Export public capabilities exclusively through standard Skill declarations. Use PascalCase for Skill names and camelCase for Actions, Hooks and parameters. Keep detailed signatures and examples in the documentation Library. Use `Skills.inspect` for the contract available to the current caller.

Every public capability is exported through a Skill. Plugins can register internal handlers and event sources. Another plugin can call or subscribe only if it passes the exporting Skill's access check. Knowing the URL grants no access by itself.

Harness and built-in plugins follow the same contract. Register public C# Actions and read-only `SkillHook<T>` fields through their owning Skill. Discovery, binding, dispatch, reads and subscriptions must use that registered contract and recheck the current caller's access. Internal addresses, custom dispatch paths and privileged shortcuts must never bypass registration or authorization. A shortcut must use the same authorized service Stub.

## Declare a Skill for plugin callers

Edit the `root` record in the `manifest` store of `manifest.library`. The fragment below omits the plugin's identity and entry point. The sample package is `example.reports`.

```json
{
  "actions": {
    "services": { "reports": { "source": "index.ts", "interface": "Reports" } }
  },
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{
    "name": "Reports",
    "description": "Save and refresh reports.",
    "important": "Keep credentials out of reports.",
    "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" },
    "access": { "plugins": ["protected"] },
    "service": { "type": "action", "href": "minirp://actions/example.reports/reports" }
  }]
}
```

Each public service belongs to one Skill. A service that provides only events needs only readonly event fields in its interface. The Skill's `access` sets the service's access rules. The documentation Library is public, so keep private content out of it.

## Migrate from an older version

The publisher rejects the old `skills[].exports`, `skills[].tools`, `agents` and `instructions` fields. Convert business operations to TypeScript service methods, move roles to `access.agents`, and put procedures and parameter descriptions in the documentation Library. Call methods directly by name, for example `(await api.Skills.open({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })).report({line:"Handover complete"})`. Method names resolve within the current Skill.

When upgrading an installed signed package, keep its short ID, package name, and signing certificate. Old packages stay disabled until upgraded. After upgrading, the first `api.Storage.getContainer("plugin", scope)` call for a scope that used the old `db` API migrates that scope's data. Open `data.library` through `api.ContainerFS` and read or update the `entries` store through `api.Library` with the original keys. Migrated records contain `content`, `revision` and `updatedAt`. The host verifies the migration before switching and keeps the old database for rollback. The current invocation determines the `session`, `chat`, `room` and `preset` scopes. You can still open an existing `state.library` separately.

For authorized output, list the methods returning an AssetURL or an array of AssetURLs in `assetResults`. The host checks the actual returned resources and exposes input resources only for the current call. To return an open plugin storage file, its handle must have both `read` and `ownership`. Before the call ends, the host copies the contents to a read-only snapshot that the current agent can read for seven days. Temporary Media and Network outputs can also be returned this way. Workspace and host-managed files cannot be delegated this way.

For cards, use method names as keys in `display` to configure localized titles and `presentation` references to readonly cards. Both `assetResults` and `display` must refer to methods defined in the service contract. Existing `stateEntries` and `cards` still limit which state projections and cards are available.

## Choose who can access the Skill

- `access.plugins` accepts `private`, `protected`, `public`, and explicit `{packageName, signer}`. The signer is a 64-digit hexadecimal SHA-256 certificate fingerprint. Legacy `*` means public. `same-signer` uses certificate matching only when neither side specifies a group; otherwise both must also belong to the same group.
- `access.visibility` adds a further restriction: `private` is self only, `protected` requires the same trusted group, and `public` still requires role or plugin authorization, preset scope, and resource rights.
- A plugin `groupId` uses reverse-domain notation and defaults to its package name. The host verifies certificate fingerprints and rejects the same group with a different signer. A preset may declare a group in the same format, trusted only within that preset; by default its UUID isolates it. Copying a preset or matching a plugin name does not grant its group rights. `base` is reserved.
- Service methods receive `(input, api)`. `api.Harness.selfUUID` and `callerUUID` identify the current subject and immediate caller; `execution` and `callerExecution` identify their executions. Use `await api.Harness.getCaller()` or `await api.Harness.getExecution(id)` for the current or immediate upstream execution. Nested calls do not inherit earlier callers’ permissions. UUIDs are not credentials.
- `access.agents` lists agent roles. Without this field, agents cannot see the Skill. An agent must match a listed role and activate the Skill to use it.
- You can combine both groups. The runtime also checks signature, installation status and preset scope. Passing an AssetURL still requires permission to access the Asset itself.

## Discover and use a Skill in a plugin

The service declares Actions as methods that return Promises and streams as readonly fields. Explicitly import `HookField` from the SDK. It has only `current()` and `next()`. The SDK's Flow adapters implement the standard async iteration protocol.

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

The publishing plugin implements `report` on `globalThis.services.reports`. The producer opens a write-only `StateSource<T>` through its own service URL. Each field can only `emit`. The Promise resolves when the host accepts the state, without waiting for consumers.

```ts
const service = {type:"action", href:"minirp://actions/example.reports/reports"} as const
const output = api.Hooks.source<Reports>(service)
await output.ready.emit({ line: "Handover complete" })
```

The consuming plugin gets the same Stub through `api.Actions.stub<Reports>(service)` or `await api.Skills.open<Reports>(skill.url)`. Use `async` and `await` to handle Action results and errors.

Read a Hook through its field on that Stub, such as `reports.ready`. Pass the field to a Flow adapter or call `current()` or `next()` on it. Hook URLs identify subscription and documentation targets. For a background task, match the receipt's task ID in the owning Skill's status field.

```ts
const reports = api.Actions.stub<Reports>(service)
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

Agents use the same Stub and fields after activating the Skill. In Code Mode, use `api.Hooks.stateFlow` or `api.Hooks.sharedFlow`. To receive notifications across turns, explicitly subscribe and unsubscribe through the `api.Hooks` Skill. Notifications and current state are kept separately.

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

In the receiving plugin's `actions.subscriptions`, map the field URL to an Action declared in that package. Read `hooks/<fieldName>` in the documentation Library for the field URL and its contract; this example uses `hooks/ready`. The example's `receive(input: {line: string}): Promise<void>` belongs to the receiver's `archive` service, which needs its own Skill, access rules and documentation. Primitive values and arrays are passed to the Action as `{value: T}`.

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"service":{ "type": "action", "href": "minirp://actions/example.reader/archive" },"method":"receive"}
}]
```

The runtime manages delivery queues, deadlines and exceptions separately for each plugin. Before publishing a static Hook notification, it reserves queue space for every pending listener; if any queue is full, the publish fails before producing effects so the caller can retry, and a notification is no longer accepted while skipping a static subscription. A subscription grants no RPC permission to the publisher and adds no Asset permissions.

Host lifecycle events also map through `actions.subscriptions` to an Action in the receiving package that returns `Promise<void>`. For example, map `minirp://hooks/minirp.app/chat-loaded` to `observe(input: {name: string})`. The host chooses accessible fields based on the current preset scope and permissions, then delivers the fields declared by the handler's parameter. The original manifest `hooks` bindings still serve local callbacks. A typed subscription takes precedence when both are present for the same event.

## Read documentation as needed

The documentation Library has four stores. `documentation/root` holds a nonempty guide, such as `{"description":"Save and report updates.","instructions":"Read the member record before calling it."}`. `actions/<actionName>` holds each Action record, `hooks/<fieldName>` holds each Hook record without an `event:` prefix, and `properties/<propertyName>` holds local readonly properties. Author the prose fields `description`, optional `usage` and a string array `examples`; at publication the packager fills the contract fields from the compiled TypeScript service and rejects missing, extra, renamed or mismatched records. Version 3 never exposes the legacy `methods` store.

```ts
await using doc = await api.Library.read(skill.documentation)
return await doc.get("actions", "report")
```

Use `await using` for a Library scope. Call `api.Library.read(url)` to read or `api.Library.transform(url)` to edit. Leaving the scope calls `finish()` automatically and commits successful edits. A failed Library operation rolls back the transaction. Get the URL from `api.Storage.getLibrary(kind, scope)` or a documentation reference. The host rechecks access on use and filters documentation records to the active, authorized Skill members.

See the [built-in Skill index](host-skills.md), [Files and Libraries](library.md), and [Packaging and signature verification](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · **English** · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
