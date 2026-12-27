<a id="topic-1"></a>

# Runtime, manifest and events

Await and settle promises within one Execution in plugin Actions and Code Mode. The host owns the `AbortController` and supplies its `AbortSignal` as read-only `api.Harness.signal`. C# receives `CancellationToken`. A regular Action returns `Promise<Result>`. A progress Action uses an `async *` implementation and an `AsyncIterable<Progress>` service signature. The host pulls and validates each item on demand. Standard lifecycle Hooks are read-only `onXxx` fields. Package-local callbacks use a `{handler}` binding.

Structured URLs in manifests and APIs use `{type, href}`. Prefer the URL object returned by the API. SDK code can validate text with `parseURL(text, type)`. Chat content, Markdown links and command text stay textual. The host independently verifies resource access. The packager writes `skillContractVersion: 3` in the signed manifest.

<!-- doc-languages -->
[简体中文](../../../plugins/runtime.md) · [繁體中文](../../zh-TW/plugins/runtime.md) · **English** · [日本語](../../ja/plugins/runtime.md) · [한국어](../../ko/plugins/runtime.md) · [Español](../../es/plugins/runtime.md) · [Français](../../fr/plugins/runtime.md) · [Deutsch](../../de/plugins/runtime.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Lifecycle and execution

The built-in `base` plugin ships with MiniRP and provides app settings, preset creation guidance and the open-source licenses page.

- At startup the host loads installed packages, verifies signatures and delivers `app.ready` to enabled plugins. Built-in plugins ship with the app and have reserved identities. Enabled plugins receive `plugin.enabled` after manual installation, an update or publication by PresetAgent through `PluginDev`, and on re-enabling. The event uses the current preset if permitted, or an allowed preset if a scoped plugin lacks matching context. With an empty scope the enable event can run without workspace access. Disabling, updating or uninstalling cancels calls on the old instance, closes its Asset handles and rejects pending Harness writes. Committed data is retained by package name and certificate fingerprint. The host persists the disabled state. Signed packages can still be exported. There is currently no uninstall Hook.
- Each loaded plugin creates a V8 isolate on demand. Its entry script runs once per isolate initialization and defines `globalThis.handlers`. Global caches and in-memory state are reusable in that isolate and disappear on upgrade, uninstall, app exit or isolate recovery after failure.
- Each plugin has an independent bounded event queue. Ordinary Hooks and Actions run in enqueue order. Skill tools, attachment processing and dynamic resources are awaited by their callers and can interleave with ordinary Hooks in the same isolate. Each call has its own arguments, environment and pending Promises. V8 executes one step at a time on one thread. Calls can interleave at `await` boundaries.
- V8 steps and host I/O run in the background. Other plugins receive events while one waits for a model, picker or network. Dynamic resources execute on first pull. Open Asset handles expire after five minutes. Each V8 step and JS cleanup has a two-second execution limit. Canceling host I/O cleans up the corresponding call. If execution in an isolate is interrupted, times out or fails cleanup, the host closes it and reloads the entry script on the next call. Other isolates keep running. Queue capacity is 128. Static Hook subscriptions reserve queue space before publishing and publishing fails instead of silently skipping when a queue is full; host streaming events may still be dropped when the queue is full, and Actions have an explicit acceptance receipt.
- The JavaScript baseline is ECMAScript 2022. The host provides WHATWG Streams and supports native `Uint8Array`, `ArrayBuffer`, `DataView` and Promise. The runtime is embedded V8 with the capabilities documented here. Use the corresponding host APIs for HTTP, file selection, models and persistence.

<a id="topic-3"></a>

### Web Crypto

Plugins can use global `crypto` directly, even during synchronous entry-script initialization. Randomness and cryptographic operations require no additional manifest permission.

- `crypto.getRandomValues(view)` synchronously fills an integer TypedArray from the platform’s secure random source and returns the same view. Limit: 65,536 bytes per call.
- `crypto.randomUUID()` synchronously returns a random version 4 UUID.
- `crypto.subtle` supports async digests, key generation, import and export, encryption and decryption, signing and verification, key derivation, wrapping and unwrapping. Desktop uses the bundled Node.js provider, Android the system WebView’s native Web Crypto. Algorithms and experimental extensions depend on the provider. See the [Web Crypto specification](https://www.w3.org/TR/webcrypto/) and [Node.js Web Crypto algorithm table](https://nodejs.org/dist/latest-v24.x/docs/api/webcrypto.html).

`CryptoKey` remains usable across calls in the same plugin isolate. Only extractable keys can be exported with `exportKey` for persistence. Uninstalling, disabling or rebuilding the runtime releases in-memory keys with the isolate. TypeScript projects can use the `DOM` type library for standard `Crypto` and `CryptoKey` types.

```js
const bytes = Uint8Array.of(97, 98, 99);
const digest = await crypto.subtle.digest("SHA-256", bytes);
const nonce = crypto.getRandomValues(new Uint8Array(12));
```

<a id="topic-4"></a>

## Manifest

`manifest.library` is read-only UTF-8 at the ZIP root and is covered by the package signature. See the [example manifest](../../../../examples/stream-assets/plugin/manifest.jsonl).

| Field | Type and meaning |
| --- | --- |
| `id` | Short ID used by the host UI, plugin commands and Skill tool prefixes. Starts with a lowercase letter. Allows lowercase letters, digits, hyphens and underscores, up to 48 characters. |
| `packageName` | Reverse-domain name used in URLs and signing identity, for example `com.example.notes`. Each segment starts with a lowercase letter and allows lowercase letters, digits and underscores. Maximum total length 150 characters. `minirp.*` and legacy prefix `minichat.*` are reserved. |
| `name` | Name shown during installation, 1–120 characters. |
| `apiVersion` | Host contract version, currently `2`. |
| `entry` | UTF-8 entry point path inside the ZIP. `.js` is one script up to 2 MiB. `.mjs` is an ES module entry. All packaged `.js` and `.mjs` files together may total at most 2 MiB. |
| `permissions` | `harness.read`, `harness.write`, `http`, `model`, `picker`, `secrets`, `workspace.execute` |
| `network` | List exact HTTP(S) origins for HTTP access, e.g. `{type:"web", href:"https://example.com/"}`. Paths, wildcards and automatic redirects do not grant access. |
| `actions` | `services` registers the typed services exported by Skills. `subscriptions` maps Hook subscription URLs to a local Action specified as `{service, method}`. Legacy manifests use `handlers` for handler bindings and `events` for event sources. |
| `hooks` | Legacy host-event handler bindings. Read Skill Hooks through fields on the owning service Stub. |
| `roomLoading` | Optional. Declares maximum preparation progress for ensemble characters. |
| `assets` | Array of resource declarations. See Assets. |
| `skills` | Array of agent Skill declarations. See Skills. |
| `stateEntries` | Plugin-maintained structured state declarations, projectable into the session DB as read-only items by role Skill. |
| `cards` | OpenUI cards that agents can reference. |
| `attachments` | Array of attachment type declarations. |
| `settings` | Array of settings nodes. |
| `i18n` | Optional. Override declared translatable manifest text by language. |

The host invokes local callbacks as `handlers[exportName](event, api)`. They may return a Promise. Local registrations include attachment and dynamic Asset handlers. Static subscriptions call a typed Action exported by a Skill in the receiving package.

Legacy `actions.handlers` maps a handler ID such as `show-count` to its JavaScript name in `globalThis.handlers`, for example `showCount`. Use up to 64 ASCII letters, digits, `_` or `$`. The handler receives `api` as its second argument. See [Plugins and Skills](foundations.md) for typed services and Hook fields.

Modules load by package path in their respective isolates. A file is evaluated once per isolate. The entry point registers callbacks in `globalThis.handlers`. Use static `import` and `export`, referencing `.js` or `.mjs` files in the same signed package via `./` or `../`, preserving case and extensions. External dependencies may be bundled locally into the output. Use module top level for synchronous initialization. Call async host APIs inside callbacks. See [multi-file JavaScript](getting-started.md#topic-4).

`api.environment` is a read-only snapshot at invocation time. It can contain `locale`, `session`, `room`, `chat`, `preset`, `agent` and ensemble character `participant`. Fields without context may be `null` or absent. For example `app.ready` has no session. Ordinary Chat and Room share a UUID. In ensembles the Env session belongs to the Room. Each character’s Chat and Search sessions are stored in that Room, while the event’s `chat` identifies the Chat where the interaction occurs. Preset sessions are shared by preset. Fetch and temporary agent sessions are created per task. See [database and state](state.md) for scope details.

Users set preset scope in plugin management. Third-party plugins default to all presets and can be limited to selected presets or exclude selected presets. Inclusion mode skips events without preset context. Exclusion mode still receives them. Built-in plugins are always global. The host stores scope configuration. Signed packages and their `manifest.library` stay read-only.

Scope covers events, skills, attachments, settings, and Hooks and Assets accessed by URL. Explicit preset targets in Harness calls are also checked. `api.Storage.getLibrary("sessions", {view: "presets"})` paginates within scope. Removing a preset does not automatically broaden plugin scope.

<a id="topic-5"></a>

### Ensemble preparation progress

Put the following configuration in the signed manifest. Keys are preset character IDs. Each value is an integer upper bound for that character’s progress, starting at zero.

```json
{
  "roomLoading": {
    "progress": { "ada": 7, "bryn": 10 }
  }
}
```

On opening an ensemble room, the host reads enabled plugin manifests applicable to the preset. Only characters present in the room count. Limits declared by multiple plugins for one character are added. Each character reports only its own progress this turn through `api.RoomLoading.roomProgress({progress})`. Values may stay equal or increase. Reporting the maximum completes preparation. Characters without a declared limit use `api.RoomLoading.roomProgress({percent})` with a maximum of 100. Characters decide when to report progress. When the preset specifies an opening, they finish it before reporting the maximum. Room progress is the sum of reported values divided by the sum of the characters’ limits. In the example, Ada reporting 3 and Bryn 5 gives room progress `(3 + 5) / 17`.

When valid declarations exist, undeclared characters still confirm readiness. The room opens after all characters are ready and openings finish. Without matching declarations, characters and openings retain equal weight in progress calculations.

<a id="topic-6"></a>

## Localization

Keep source text in the manifest and put translations in `i18n.locales`. Each entry uses a case-sensitive RFC 6901 JSON Pointer with zero-based array indexes. Escape slashes as `~1` and tildes as `~0` within path segments. The following excerpt comes from the [room duty status example](../../../../examples/room-status/plugin/manifest.jsonl).

```json
{
  "i18n": {
    "defaultLocale": "en",
    "locales": {
      "zh-Hans": {
        "/name": "房间值班状态",
        "/settings/0/title": "房间值班状态",
        "/settings/0/items/0/markdown": "记录每个房间最近一次核实的值班状态。",
        "/cards/0/title": "值班状态"
      }
    }
  }
}
```

The host accepts pointers only to existing string fields. `i18n.locales` must contain at least one nonempty dictionary. Every translation must contain non-whitespace text and satisfy the target field’s length limit. The following fields are supported.

- Top-level `name` and `description`.
- Attachment type `name` and `description`, card `title` and individual strings in `labels`, and the state entry’s `description`.
- Settings node `title`, `description` and inline `markdown` at any depth, and option `title`.
- Skill `title`, `description` and `instructions`, tool `title` and `description`, and `title`, `description` and `markdownDescription` in nested tool-argument JSON schemas at every level. For example, `/skills/0/display/report/title` translates the first tool’s display name.

Identifiers, permissions, URLs, option values, schema constraints, programs and external Asset content keep their manifest values. Reference `$title` and `$labels` in [OpenUI cards](state.md#topic-4) or include runtime translations in card data.

Language tags use BCP 47 (up to 128 characters) and match case-insensitively. For each field try the requested full tag and its parents, MiniRP UI language aliases, `defaultLocale` and its parents, then the manifest source text. For example, `zh-TW`, `zh-HK` and `zh-MO` can fall back to `zh-Hant`, `zh-CN` and `zh` to `zh-Hans`, and `pt-PT` and `pt` to `pt-BR`. An explicit Simplified or Traditional script in a Chinese tag takes precedence. With extensions, `en-US-u-ca-gregory` tries `en-US-u-ca`, `en-US` and `en` in order. A missing or invalid requested language starts at the default. For older nodes with a `titles` mapping, the host first uses a settings title found in the new dictionary, then checks `titles` and the source title as before. Changing the UI language resolves all these texts again without modifying the signed manifest.

<a id="topic-7"></a>

### Translate text in handlers

Read the locale from `api.environment.locale` on each callback. Settings and Actions use the host UI language. Agent calls prefer the current turn’s language, then the most recently saved session or UI language, then English. Startup events and older hosts may omit the locale or leave it empty. Cache dictionaries in the isolate if useful, but select a translation each time text is needed.

Use the JavaScript SDK’s `defineI18n` for runtime-generated notifications, errors and card text. Bundle the SDK with your application code before calling it. `getLocale(api, fallback?)` reads the callback’s current language, using the supplied fallback or English when it is missing or invalid. Use `localePointer("cards", 0, "labels", "status")` when generating a manifest to build translation paths with proper escaping.

```js
import { defineI18n, getLocale } from "@minirp/plugin-sdk";

const t = defineI18n({
    defaultLocale: "en",
    locales: {
        en: { progress: "{1} of {2} rooms checked" },
        "zh-Hans": { progress: "共 {2} 个房间，已检查 {1} 个" },
    },
});

globalThis.handlers = {
    async report(event, api) {
        return { message: t(getLocale(api), "progress", 2, 5) };
    },
};
```

At runtime the same language order applies independently to each key. Missing or blank translations fall through to the optional `source` source dictionary or the key itself. Empty or whitespace-only keys return an empty string. Numbered placeholders start at `{1}` and may be reordered or repeated. Missing, `null` or `undefined` arguments leave their placeholders intact. Numbers and booleans are inserted as strings. Inserted text is unchanged. Apply appropriate escaping before embedding the result in HTML, Markdown or OpenUI code.

<a id="topic-8"></a>

## Host events

All host events include `name`. Detailed chat, tool and similar payloads require `harness.read`. Without permission, the name and environment remain available. Reserved app permissions and events are used by built-in extensions.

| Name | Trigger and main payload |
| --- | --- |
| `onAppReady` | Plugin loaded. No chat context. |
| `onPluginEnabled` | Enabled package installed or updated successfully, or user re-enabled it. |
| `onPluginCommand` | The user selects Run in the plugin details on Android or in the desktop WebUI. |
| `onChatLoaded` | An ordinary chat or one Chat in an ensemble Room opens. Ensembles supply `room`, `chat` and `preset`. |
| `onRoomLoaded` | The ensemble Room is ready and its scenes can be entered. Supplies `room`, `preset`, `chats` and `config`. |
| `onChatChanged` | Home opened or preset changed, `preset` and `config`. |
| `onChatTitle` | Title generated or updated, `id` and `name`. |
| `onRoomTitle` | Ensemble Room title generated or updated, `id`, `preset` and `name`. |
| `onLibraryChanged` | Session or preset catalog changed. May include `preset`. |
| `onPresetChanged` | Current preset configuration changed, `config`. |
| `onPresetCreated` | After preset creation. The environment includes the new preset ID. With `harness.read`, callers can also read `preset` and `title`. |
| `onMessageUser` | User message written, `agent`, `block` and `text`. May include a checkpoint or attachments. |
| `onMessageSystem` | System message written, `agent`, `block` and `text`. |
| `onMessageCompleted` | Agent finished a reply, `agent` and `text`. |
| `onTurnStarted` | Model request started, `agent` and `block`. |
| `onTurnDelta` | Streaming text delta, `block` and `text`. |
| `onTurnFinished` | Model request ended, `agent`, `block` and `interrupted`. |
| `onTurnCancelled` | Workspace operation canceled. May include `request`. |
| `onToolStarted` | Tool execution started, `agent`, `block`, `name` (event name replaces original field) and `arguments`. |
| `onToolFinished` | Tool execution ended, `agent`, `block` and `text`. |
| `onContextCompacted` | Agent history compaction completed. |
| `onWorldChanged` | Room world state saved, `calendar` is `{mode,date}`. When caused by a Harness date write, `request` corresponds to the queue receipt. |
| `onSkillActivated` | The model explicitly activates a Skill for the first time with `activateSkill`. With `harness.read`, the payload includes `agent` and a SkillURL in `skill`. |
| `onSettingsChanged` | Settings for this package saved, `key` and `value`. |

The model turn and tool lifecycle, along with Skill activation, use the standard `Hooks` publication path. Default activations and activations restored from a session do not repeat `onSkillActivated`. If OpenUI is already active by default for cards, its first explicit streaming-mode activation also triggers this Hook.

Attachment processing and dynamic resources use their respective package-local callback declarations. Their event names are `attachment.process` and `asset.requested`.

A watchable Asset’s `asset.changed` is delivered through Actions subscription routing. See [watch for Asset changes](actions-assets.md#topic-5).
