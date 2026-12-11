<a id="topic-1"></a>

# Skills and settings

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · **English** · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

Skills declare `{name, title?, description, agents, instructions?, tools?, hooks?}`. A Skill can contain multiple tools or just instructions. Every tool belongs in its Skill’s `tools`. `agents` may include `chat`, `env`, `preset`, `search`, `fetch` and `temporary`. The built-in base plugin also provides skills for `plugin`. Tools declare `{name, title?, description, parameters, handler, returnType?, presentation?}`: `parameters` is a JSON Schema with top-level `type:"object"`, and `handler` is a Hook URL in this package. The model sees the tool name `plugin_<id>_<name>`, up to 64 characters. Tool names are unique across the entire plugin.

Skills and tools may provide a user-facing `title`. Translate titles under `i18n.locales` using `/skills/0/title` or `/skills/0/tools/0/title`. Model calls, plugin Actions and archives continue to use the stable `name`.

The agent sees the Skill description first. After activation with `activate_skill`, its tools are available on the next model request. A call invokes the declared Action with `event.name = "skill.tool"` and `skill`, `tool`, `arguments`. Plugins can call the same Action URL through `actions.invoke`. The handler then receives a `actions.invoke` event under ordinary Action authorization. `skills[].hooks` can bind `skill.activated`, `turn.started`, `turn.finished`, `tool.started` and `tool.finished`. All callback values are package-local Actions Hook URLs.

Code Mode is active by default. The base system prompt includes usage instructions, and `exec` runs JavaScript in a fresh V8 isolate from the first request. Call `activate_skill({names: ["skill-id"]})` to load instructions for multiple Skills and use their tools inside `exec` on the next request. `skills[skillId][toolName](args)` and `inspect_skill(skillId)` return Promises. The built-in Code Mode library contains the full guide.

`returnType` defaults to `"json"`. With `"asset-url"`, the handler returns an Asset URL string or an array of strings directly, for example `return [api.assets.url("report"), api.assets.url("cover")]`. The host verifies access to each resource, grants access to the agent session that called the tool and rechecks signature, visibility and preset scope on every read.

Agents receive message attachments and tool resources as Asset URLs. Message attachment URIs look like `minirp://assets/minirp.attachments/<id>`. The model can activate `assets` or pass the unchanged URL to another Skill tool. The receiving tool reads the resource using `api.assets.open(url)` or `api.assets.read(url)`. Authorization for workspace attachments and agent-forwarded resources is limited to the current tool invocation. A tool can declare `returnType: "asset-url"` and return a received URL to the same agent.

The host exposes tools according to session capabilities. Tools returning Asset URLs appear in sessions allowed to read Assets. Card tools appear in Chat, Env and Preset sessions capable of displaying cards. Each call rechecks that the plugin is installed and available to the current preset.

- `view_url_metadata` reports the URL’s package name, resource ID, origin, MIME type, known size in bytes and watchability.
- `watch_asset({url})` subscribes to an Asset the session may read and that declares `listenable: true`. It returns the declared event source. Use `unwatch_asset({url})` to unsubscribe.
- `grep` searches raw text or text extracted by the attachment handler. `pattern` uses ripgrep regular expressions by default. `literal: true` matches literal text. Results include line numbers, matching columns and context. `from_line` starts at 1. Use `next_line` to continue.
- `raw_grep` searches raw bytes. Each line shows up to 32 bytes separated by spaces and grouped every eight bytes with ` | `. Regex matches one rendered HEX line. `literal: true` interprets input such as `50 4B 03 04` as contiguous bytes, across lines and stream chunks. `from_offset`, `next_offset` and `match_offset` count raw bytes starting at zero.
- `view_image` displays images. `view_video` and `view_audio` view complete audio and video. Full video is sent through Gemini media input.
- `view_video_frame` extracts a video frame using `start_ms`. `view_video_audio_clip` extracts a video soundtrack segment using `start_ms` and `duration_ms`, defaulting to 10 seconds from the beginning, at most 30 seconds per call. `view_pdf_page` renders a specified `page`, with pages numbered from 1.
- `view_pdf_metadata`, `view_image_metadata` and `view_video_metadata` inspect PDF, image and video properties respectively. Fields vary with platform and available file properties.

Both search tools accept `context` for up to five lines before and after each match. `limit` defaults to 20 matching lines. Output length also limits results. Use `pattern: "^"` to browse text or HEX continuously.

Images, frames, PDF pages and OpenUI screenshots have a maximum longest edge of 4096 pixels. View tools accept optional `viewport: {x, y, width, height}` measured from the source’s top left. Images, video frames and cards use source pixels, PDFs use page points. Crop or render the region directly before limiting output dimensions. `source_width` and `source_height` give the uncropped coordinate bounds. Whole PDF pages retain a 1400-pixel preview size, selections can render up to 4096 pixels. Default card screenshots retain the smaller preview size.

`assets` can edit writable Assets authorized for the current session. Third-party plugins declare `writable: true` in the signed manifest. Edits go to the current preset’s copy. Editing a research Asset updates the current branch’s version.

All sessions with `assets` can subscribe, including temporary ones. Subscriptions persist per session. Changes follow the [Asset change event](actions-assets.md#topic-5) mechanism and attach a notice before that session’s next model request. Multiple changes between requests are coalesced to the latest. The host rechecks authorization and preset scope on delivery. Idle sessions receive notices at their next request.

`search` offers `search` and `open_url` to ChatAgent with delegated search enabled and to EnvAgent, PresetAgent and PluginAgent. `search-full` additionally offers `real_search`, `real_fetch`, `virtual_search`, `cache_page` and `cache_search_results` to ChatAgent with delegated search off, SearchAgent and BrowserAgent. Only one of these Skills is assigned per turn. SearchAgent uses `search-workflow` to submit to the caller. A directly searching ChatAgent may cache results before continuing its reply.

BrowserAgent uses `browser` to navigate, inspect the accessibility tree, interact with pages and collect Markdown. Fetch tasks use `browser-fetch-workflow` and its `finish_fetch`. Results-page tasks use `browser-search-workflow` and its `finish_search`. Both workflows provide `fail_request`.

Persistent sessions can manage their own files after activating `assets`. Create a writable file with `create_asset`, a filename and optional MIME type, using UTF-8 text, an authorized Asset URL or empty content. Manage session files with `list_assets`, `rename_asset` and `delete_asset`. Rewrite contents with `text_edit`, `bin_patch` or `container.import_asset`. Share the actual URL returned by the creation tool in a reply using `[下载报告](minirp://assets/minirp.agent/<uuid>)`. Reply links retain the filename and version at publication.

`text_edit` replaces an exact `old_string`. Duplicate matches need more context or explicit `replace_all`. `bin_patch` checks `old_hex` at `offset` before writing `new_hex`, using the spaces and `|` grouping of `raw_grep`. The corresponding versions of both types of writable Assets can be restored from a save.

Each view tool accepts `url`. Compatible models receive media content. The returned `sample_url` remains usable as a tool argument. The host honors model input modality declarations and protocol restrictions. Without advertised modalities, protocol-supported types apply. Android uses system components for sampling. Desktop samples and inspects metadata using Poppler’s `pdftoppm` and `pdfinfo` and FFmpeg’s `ffmpeg` and `ffprobe` on PATH.

If the current model lacks image or audio input and a corresponding description model is selected in settings, the view tool returns `source_url` and a textual `description`.

<a id="topic-3"></a>

## Tool trace presentation

Add `presentation` to `skills[].tools[]` to display read-only OpenUI cards in Android and WebUI tool traces. `arguments` and `result` specify the argument and result cards respectively. Either may be omitted. Their values are `id` from the same signed manifest’s top-level `cards`. Trace cards may be declared separately from reply cards and omit the `state` field.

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
- `$tool` is the full tool name supplied by the host, for example `plugin_room-status_report`. `$phase` is `arguments` or `result`.
- `$title` is the localized card title, available for direct display. `$locale` is the locale tag for this presentation request or an empty string if omitted.
- When the card declares `labels`, read translated field titles and hints through `$labels.<key>`. Ordinary reply cards use the same [card localization contract](state.md#topic-4).
- Trace components include `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title` and `ToolFacts`. Read-only pages disable actions. Content security policy blocks network, image and Asset loads and Workers. Pure expressions can compute display values. Pass arguments and results as card data and keep the signed OpenUI program fixed.
- The model receives the original tool definition and result. The trace retains raw argument and result text for copying. The host shows the original text or JSON if no presentation is declared, a card is unavailable, rendering fails, the tool returns an error or the data exceeds presentation limits.

Test by invoking the tool in a real chat. Expand the trace and check arguments, results and copying raw data. Trigger an error or use an unrenderable card and confirm that the raw text remains readable and copyable. Test long fields on a phone or in a narrow window. See the [terminal status example](../../../../examples/room-status/plugin/manifest.json) for a complete manifest.

`ToolFacts(rows, status, note, more, less)` is for read-only traces. Provide up to 18 fields shaped as `{label, value, mono?}`. Titles and values are plain strings. `mono` uses a monospace font for values. Text is selectable and each long field can expand separately. Empty `status` and `note` are hidden. `more` and `less` label expansion and collapse. Supply translations for these texts in the card’s `$labels`.

<a id="topic-4"></a>

## Settings

`settings.get({key})` requires `settings` permission. It reads a declared value-bearing node from this package and returns a string, boolean or the default `null`. The host handles user writes. Changes trigger the package’s `settings.changed`.

<a id="topic-5"></a>

### Secret Storage

Declare `secrets` under the signed manifest’s `permissions`. Store key IDs in ordinary settings and read secret text at runtime through `api.secretStorage`. IDs contain 1–128 lowercase ASCII letters, digits or hyphens.

- `getSecret(id)` returns a string or `null` if the ID is absent.
- `setSecret(id, secret)` writes or replaces a string, up to 16 KiB UTF-8.
- `listSecrets()` lists names of keys stored by this plugin, sorted by ID.
- `deleteSecret(id)` deletes the specified key. Repeated deletion is safe.

Calls are asynchronous. Secrets are isolated by workspace, package name and signing identity and obey preset scope. Draft previews cannot read installed plugin secrets. Secrets remain local and are excluded from preset and conversation archives. Read secret text only when authentication requires it. Tool results, Action results and routine logs should contain only the nonsensitive information required for the operation.

```js
const id = await api.settings.get({ key: "credential" });
const token = typeof id === "string" && id ? await api.secretStorage.getSecret(id) : null;
```

Base search and web retrieval settings use the same storage, with service names as key IDs. Windows uses the current user’s DPAPI, Android uses Android Keystore, and Linux encrypts with a key in the user’s private configuration directory.

Android and desktop share the same `minirp.base` settings declaration built into HarnessCore. It provides grouping, page order, retrieval options and open-source license pages. Links in the declaration open host editors for models, providers and platform-specific settings.

| Node `type` | Fields and behavior |
| --- | --- |
| `group` | Use `items` to declare children under one title. |
| `page` | Use `items` to declare a separate page that opens independently. |
| `boolean` | `default` is a boolean displayed as a switch. |
| `choice` | `options:[{value,title}]`, 1–20 entries. `default` may specify the default option value. |
| `text` | `default` is a string. `multiline:true` enables multiline input, maximum 16,000 characters. |
| `link` | `url` is an Actions Hook URL. Clicking dispatches the corresponding Action. |
| `markdown` | `content` refers to an Asset ID with MIME type `text/markdown`. Use `markdown` for inline text instead. Android loads up to 256 KiB per page. |
| `openui` | `assetUrl` refers to a `text/plain` Asset declared by this package. The host reads the static or dynamic resource and renders OpenUI in place within the list. The manifest stores only the resource address. |

Nodes use a package-wide unique `key` and, except for Markdown, require `title`. Translate titles, descriptions, inline Markdown and option titles through [manifest localization](runtime.md#topic-6). Existing `titles` language maps remain supported. Up to 50 entries per group, with nesting up to five levels. Internal host settings bindings are limited to built-in plugins.

On Android the optional `icon` field displays a settings icon, e.g. `"icon": "minirp://assets/example.minichat.roomstatus/settings-icon"`. Its URL references a PNG, JPEG or WebP resource declared in the package’s `assets` and may use a private Asset. Both static files and dynamic Assets go through the host’s Asset stream and preset scope checks. Android reads up to 256 KiB.

OpenUI settings entries use the Asset’s preset scope and visibility. The host passes string state `$appPlatform` and `$appVersion` to the card to display the app platform and version.
