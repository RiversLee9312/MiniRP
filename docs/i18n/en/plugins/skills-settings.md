<a id="topic-1"></a>

# Skills and settings

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · **English** · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

```js
return (await api.Skills.list()).map(({url, active}) => ({url, active}))
```

Pass the URL from `api.Skills.list()` in the model tool’s `names` array. Plugin handlers use the `api` supplied for their call and open authorized Skills directly with `api.Skills.open(url)`. In both contexts, `api.Skills.inspect(url)` returns the authorized Action and Hook entries by name. Action entries describe parameters and results, and Hook entries describe the state type and subscription URL. To read a Hook, use the field on the bound Stub with `current()`, `next()` or a Flow adapter. Shared documentation includes only the members the caller may read.

An unambiguous direct property such as `api.Ripgrep` refers to the same Stub as `await api.Skills.open("Ripgrep")` or opening its SkillURL. A Skill with a service also returns that Stub from `api.Actions.stub(service)`. Use the full SkillURL when short names conflict.

The reflected `kind` describes how a member is called. Ordinary RPC Actions return a Promise, streaming Actions return an AsyncIterable, and declared StateFlow or SharedFlow members follow their respective Flow contracts. A standard Action can also return a Flow: its result type records `format: "action-flow"` and `resultFlow`, and scripts receive a StateFlow or SharedFlow bound to the current execution; an ordinary AsyncIterable is not a Flow. A standard Action can also use the unified Task contract: `Task<Controller>` or `ValueTask<Controller, State>`; all tasks provide `task.controller.cancel()`, and only stateful tasks provide `task.watch()` and `task.readHistory({cursor?,limit?})`. `kind` is an open registered task type. The public Outbox operations are only `api.Outbox.listTasks()` and `api.Outbox.getTask({id})`: `listTasks()` returns the complete `Task[]` including extension-registered tasks, and `getTask({id})` returns the same callable Task reference without embedding state or history arrays. History `items` and the `SharedFlow` expose the same State type. Generic States are `ShellOutput`, `ExecOutput` and `SubagentOutput`. `Workspace.startShell()` returns `ValueTask<ShellController,ShellOutput>` and no longer exposes a `StateFlow`; the former `Communications.outboxStatus`/`cancelCall` and `Subagents` `watchRun`/`cancelRun` APIs are no longer public. Local SDK helpers such as `Actions.stub` are synchronous. The SDK marks capabilities that depend on role, activation, providers or permissions as optional. Check them through `Skills.open`, `Skills.inspect` or member presence before calling.

Harness and built-in plugins use the owning Skill to register and bind public Actions and Hooks. Discovery, documentation, binding, dispatch and subscriptions use the same registered contract. Host shortcuts must use the same authorized binding. See [Plugins and Skills](foundations.md).

<a id="skill-description"></a>

Skills that are active by default contribute their `description` to the system prompt on the first model request. Visible inactive Skills provide a summary. Use the separate `activateSkill` tool to enable them for the next model request.

Use one sentence in `description` to say when the Skill applies. Add a few short bullets when the caller needs them.

- The main call sequence, starting with the first Action and its next step.
- The behavior most likely to cause confusion, such as when an accepted request completes.
- Constraints that affect how to use it, such as scope, side effects or permissions. Use `important` for a critical reminder.

Put the public documentation Library?s AssetURL in `documentation`. The host supplies it with the active Skill. Document each Action, Hook and local property under `actions/<actionName>`, `hooks/<fieldName>` and `properties/<propertyName>`, with `description`, optional `usage` and `examples`; add the guide in `documentation/root`. Write member descriptions in TypeScript JSDoc. Publishing fills the contract fields from the TypeScript service and rejects missing, extra or mismatched records.

```json
{
  "name": "Reports",
  "description": "Record a shift handoff.\n- Submit it with report.\n- Read ready for the saved status. It starts empty.",
  "important": "Keep credentials out of reports.",
  "access": {"agents":["chat"]},
  "service": { "type": "action", "href": "minirp://actions/example.reports/reports" },
  "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" }
}
```

In Agent Code Mode, call `activateSkill` with `{"names":[{"type":"skill","href":"minirp://skills/example.reports/Reports"}]}`. Read the required entry in the next `exec`.

```js
const skill = { type: "skill", href: "minirp://skills/example.reports/Reports" }
const {documentation: url} = await api.Skills.inspect(skill)
await using db = await api.Library.read(url)
return await db.get("actions", "report")
```


[TypeScript → Skill](getting-started.md) · [SDK](README.md)

<a id="topic-3"></a>

## Tool trace presentation

Add `presentation` to `skills[].display.<method>` to display read-only OpenUI cards in Android and WebUI tool traces. `arguments` and `result` specify the argument and result cards respectively. Either may be omitted. Their values are `id` from the same signed manifest’s top-level `cards`. Trace cards may be declared separately from reply cards and omit the `state` field.

For example, a `report` tool declares `"presentation": {"arguments":"report-input", "result":"report-output"}`. Declare the corresponding cards in the same manifest.

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` holds this tool call’s arguments or result. After JSON parsing it is passed as an object, array, number, boolean, string or `null`. A tool returning plain text supplies a string. The example arguments include `line` and the result includes `value.line`.
- `$tool` is the full tool name supplied by the host, for example `report`. `$phase` is `arguments` or `result`.
- `$title` is the localized card title, available for direct display. `$locale` is the locale tag for this presentation request or an empty string if omitted.
- When the card declares `labels`, read translated field titles and hints through `$labels.<key>`. Ordinary reply cards use the same [card localization contract](state.md#topic-4).
- Trace components include `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title` and `ToolFacts`. Read-only pages disable actions. Content security policy blocks network, image and Asset loads and Workers. Pure expressions can compute display values. Pass arguments and results as card data and keep the signed OpenUI program fixed.
- The model receives the original tool definition and result. The trace retains raw argument and result text for copying. The host shows the original text or JSON if no presentation is declared, a card is unavailable, rendering fails, the tool returns an error or the data exceeds presentation limits.

Test by invoking the tool in a real chat. Expand the trace and check arguments, results and copying raw data. Trigger an error or use an unrenderable card and confirm that the raw text remains readable and copyable. Test long fields on a phone or in a narrow window. See the [terminal status example](../../../../examples/room-status/plugin/manifest.jsonl) for a complete manifest.

`ToolFacts(rows, status, note, more, less)` is for read-only traces. Provide up to 18 fields shaped as `{label, value, mono?}`. Titles and values are plain strings. `mono` uses a monospace font for values. Text is selectable and each long field can expand separately. Empty `status` and `note` are hidden. `more` and `less` label expansion and collapse. Supply translations for these texts in the card’s `$labels`.

<a id="topic-4"></a>

## Settings

[`api.Storage.getContainer("plugin")` → `settings.library` → `settings`](state.md) · `settings.changed`

<a id="topic-5"></a>

### Secrets API

Configure the credential ID, trusted HTTPS resource URL and HTTP method on the plugin details page. Declare secrets, http and each network origin. The host binds credentials to package and signer. Plugins cannot read or set keys or change destinations. Only authorize trusted services that do not echo request headers.

```ts
const id = "reports"
const status = await api.Secrets.status({ id })
if (status.authorized) {
  const { status, body } = await api.Secrets.request({ id })
}
```

[OAuth 2.0 Device Authorization Grant](https://www.rfc-editor.org/rfc/rfc8628) · `api.Secrets.authorize({id})` → `{ verificationUri, userCode, interval, expiresIn }` → `await api.Secrets.waitForAuthorization({id})` → `{ authorized: true }` · `api.Secrets.poll({id})` → `{ authorized, interval? }` · [`api.Secrets.refresh({id})`](https://www.rfc-editor.org/rfc/rfc6749#section-6) · [`api.Secrets.revoke({id})`](https://www.rfc-editor.org/rfc/rfc7009)

Base search and web retrieval settings use the same storage, with service names as key IDs. Windows uses the current user’s DPAPI, Android uses Android Keystore, and Linux encrypts with a key in the user’s private configuration directory.

Android and desktop share the same `minirp.base` settings declaration built into HarnessCore. It provides grouping, page order, retrieval options and open-source license pages. Links in the declaration open host editors for models, providers and platform-specific settings.

| Node `type` | Fields and behavior |
| --- | --- |
| `group` | Use `items` to declare children under one title. |
| `page` | Use `items` to declare a separate page that opens independently. |
| `boolean` | `default` is a boolean displayed as a switch. |
| `choice` | `options:[{value,title}]`, 1–20 entries. `default` may specify the default option value. |
| `text` | `default` is a string. `multiline:true` enables multiline input, maximum 16,000 characters. |
| `link` | `url: {handler:"open-report"}` binds a handler registered in this package’s `actions.handlers`. On click, the client sends the plugin ID and setting `key`. The host checks authorization before invoking the callback. |
| `markdown` | `content` refers to an Asset ID with MIME type `text/markdown`. Use `markdown` for inline text instead. Android loads up to 256 KiB per page. |
| `openui` | `assetUrl` is an AssetURL object for a `text/plain` Asset declared in this package. The host reads the static or dynamic resource and renders OpenUI inline. |

Third-party callback bindings stay inside their package. Clients receive the identifiers needed for the interaction. The host projects built-in settings links as HookURLs. The packager recognizes legacy string `icon` and `assetUrl` fields and legacy links during migration, then writes the current format to the new signed manifest.

Nodes use a package-wide unique `key` and, except for Markdown, require `title`. Translate titles, descriptions, inline Markdown and option titles through [manifest localization](runtime.md#topic-6). Existing `titles` language maps remain supported. Up to 50 entries per group, with nesting up to five levels. Internal host settings bindings are limited to built-in plugins.

On Android the optional `icon` field displays a settings icon, e.g. `"icon": {"type":"asset", "href":"minirp://assets/example.minichat.roomstatus/settings-icon"}`. Its URL references a PNG, JPEG or WebP resource declared in the package’s `Assets` and may use a private Asset. Both static files and dynamic Assets go through the host’s Asset stream and preset scope checks. Android reads up to 256 KiB.

OpenUI settings entries use the Asset’s preset scope and visibility. The host passes string state `$appPlatform` and `$appVersion` to the card to display the app platform and version.
