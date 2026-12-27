<a id="topic-1"></a>

# Actions, Assets and platform I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · **English** · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Actions & Hooks

Public results use camelCase. Pass `nextOffset` from `api.Text.read` as the next offset until it is `null`. `api.Pdf.renderPage` returns the original dimensions in `sourceWidth` and `sourceHeight`. `api.Actions.publishOutput` returns the complete text in `output` for every input without converting it to an Asset; only the `exec` projection to the model stores oversized results as an Asset. In Code Mode, `api.Skills.inspect` returns `displayName`.

A documented Skill exports a TypeScript service, including services for plugins alone. Its Stub contains Promise methods and readonly Hook event sources. Local handlers stay private. The host checks access for each call and event delivery.

Only the owner may publish a Hook. Subscribers map its HookURL to an Action in their own Skill in `actions.subscriptions`. A notification may carry up to 16 named Asset URLs. Use a method’s Promise for results and errors.

Use the service’s ActionURL to bind its Stub, then read a Hook from the Stub as a read-only field. A Hook’s URL identifies the subscription target. Harness and built-in plugins use the same registration and binding rules. Consumers bind their own typed Action in `actions.subscriptions`.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    refresh(): Promise<void>
    readonly ready: HookField<number>
}
const reports = api.Actions.stub<Reports>("minirp://actions/example.reports/reports")
await reports.refresh()
const latest = await reports.ready.current()
const state = api.Hooks.stateFlow(reports.ready)
const events = api.Hooks.sharedFlow(reports.ready)
```

[Skills](skills-settings.md) · [API](README.md) · [SDK](../../../../sdk/javascript/index.d.ts)

If the publisher or recipient loses access to a preset, the host cancels undelivered events queued for that preset. Restoring access does not replay them. Agents must subscribe again to affected plugin Hooks. Subscriptions in other authorized presets remain active.

<a id="topic-3"></a>

### Long tool output

Return page bodies or logs alongside titles, exit codes, or source URLs. Code Mode receives the full result and can filter or combine it. `api.Actions.publishOutput` likewise returns the complete text in `{output}` without converting it to an Asset by size. A final `exec` reply that exceeds the model’s budget returns a preview; sessions with Asset access also receive an Asset URL for the full result, searchable with `api.Ripgrep.search`. This model-facing result preview is separate from the durable `exec output`: ordered JSONL blocks (`log.verbose`, `log.err`, `err`, `result`) remain in the session database for 7 days. Long blocks or segments project to a short preview plus a read-only Asset URL from the same projection; read the complete content segment by segment with the existing read-only `api.Ripgrep.search` or authorized `api.Assets.openRead` methods. Reads check the owning session, committed range, permissions and expiry. See the [Code Mode guide](codemode.md).

```js
return {
  source: page.url,
  output: page.markdown,
};
```

A streaming Action returns progress as `AsyncIterable<T>`. Use `for await` to collect in this execution. A standard Action may also return a `StateFlow<T>` or `SharedFlow<T>` directly; the Flow is bound to the current execution and ending an iterator releases only its reader. An ordinary AsyncIterable is not a restorable Flow.

<a id="topic-4"></a>

## Assets

Choose exactly one source for `api.Ripgrep.search` and `api.Ripgrep.replace`. Use `string` for text, `blob` for bytes, `asset` for an authorized AssetURL or `path` for a file or directory PathURL. `before` and `after` count lines outside the entire match. Reuse the returned `path`, `version` and half-open range in `edits`. Offsets count UTF-16 units or bytes. For a `.library`, also keep `store`, `key` and `pointer`. Only edit authorized records. Preview with `dryRun: true`. Each file commits separately.

An Asset URL has the form `minirp://assets/<packageName>/<id>`. Each manifest entry specifies `id`, `type`, `mimeType` and optional `accessibility`.

- For `type: "file"`, specify `path` in the ZIP. The host reads the verified entry rather than interpreting the URL as a filesystem path. Paths allow ASCII letters, digits, periods, hyphens, underscores and the directory separator `/`. Every segment must be nonempty.
- For `type: "dynamic"`, bind a local handler with `handler: {handler: "name"}`. The handler receives `asset.requested` with `url`, `request` (read arguments), `sender` (calling package name or the host’s `null`), and `attachment` for attachment preview requests. Return `Uint8Array`, `ReadableStream<Uint8Array>` or a corresponding Promise.
- `private` is the default and permits only the owning plugin and host. `protected` requires both the same effective `groupId` and the same verified X.509 certificate fingerprint. `public` permits other plugins to read. Matching package names, certificate subjects, or public keys cannot replace the fingerprint check.

<a id="topic-5"></a>

### Watch for Asset changes

Set `listenable: true` in the Asset declaration and point `changeEvent` to a HookURL exported by a standard Skill in the package. Give each Asset its own Hook. In `actions.subscriptions`, bind that Hook to an Action returning `Promise<void>` in the subscribing package’s Skill.

```json
{
  "actions": {
    "services": { "notes": { "source": "index.ts", "interface": "Notes" } },
    "subscriptions": [{
      "source": {"type":"hook","href":"minirp://hooks/com.example.notes/notes-changed"},
      "target": {"service": { "type": "action", "href": "minirp://actions/com.example.notes/notes" },"method":"refresh"}
    }]
  },
  "skills": [{
    "name": "Notes",
    "description": "Watch note changes.",
    "access": {"plugins": ["same-signer"]},
    "service": {"type":"action","href":"minirp://actions/com.example.notes/notes"},
    "documentation": {"type":"asset","href":"minirp://assets/com.example.notes/guide"}
  }],
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "mimeType": "application/vnd.sqlite3", "accessibility": "public"
  }, {
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": { "type": "hook", "href": "minirp://hooks/com.example.notes/notes-changed" }
  }]
}
```

```ts
interface Notes {
    /** This Asset's committed revision changed. */
    readonly notesChanged: HookField<AssetChangedEvent>;
    /** Refresh the local notes view. */
    refresh(input: { name: string; url: AssetURL; source: HookURL; sender: string;
        reason: string; size?: number; assets: { asset: AssetURL } }): Promise<void>;
}
```

The host delivers `asset.changed` after a new version of a writable Asset has been committed. The owner of a dynamic Asset can call `await api.Assets.notifyChanged(api.Assets.url("summary"))` after updating the data. Only declared dynamic Assets support manual notification. The host generates events for this source.

The Action receives `url`, `source`, `sender`, `assets.asset` and `reason`. A write has reason `write` and includes the new content’s `size`. Dynamic notifications use reason `invalidate`. The event carries a resource URL. Opening it reads the current content for the corresponding preset. Delivery uses the preset and language at the time of the change and reaches only subscribers authorized to read the Asset in that preset. Before delivery, the host reserves queue space for every static subscriber to be notified; if any queue is full, the notification fails to publish instead of skipping only that subscriber. On success, `notifyChanged` returns the number of subscribers queued.

<a id="topic-6"></a>

### Publish and read dynamic text

Replace `com.example.notes` in the example with the manifest’s `packageName`. Declare `"summary": "summary"` in `actions.handlers` and add this `Assets` declaration.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler": {"handler":"summary"}}
```

Register the handler in the entry point. The host passes `api` as the handler’s second argument. Helper modules can accept `api` as an argument.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.Text.encode("Ready");
    },
};
```

After publishing, PresetAgent in the current plugin project opens `minirp://assets/com.example.notes/summary` using `api.Ripgrep.search` and checks for `Ready`. This executes the installed resource handler in the current preset. Assets is active by default for authorized Agents. The project self-test entry point exposes only that project’s installed public resources.

| API | Arguments and result |
| --- | --- |
| `api.Assets.url(id)` | Generate a URL synchronously for a resource in this package. Throws on invalid ID syntax. |
| `api.Assets.openRead(url, options?)` | Returns `{name, mimeType, length, body, close}`. An unknown length is `null`. `body` is a WHATWG readable byte stream supporting default and BYOB readers, async iteration and cancellation. The caller must consume, release or cancel it. |
| `api.Assets.openWrite(url)` | Returns a standard `WritableStream<Uint8Array>`. Closing commits an atomic replacement and abort discards it. Supports writer, pipeTo and await using. |
| `api.Assets.read(url, options?)` | Returns `{mimeType, bytes:Uint8Array}`. For small resources, reads up to 8 MiB. Use `openRead` for larger resources. |

An agent can pass an authorized Asset URL to a Skill tool. In this call, `api.Assets.openRead` and `api.Assets.read` can open resources passed in the arguments, including workspace attachments and resources from other tools. The host rechecks the original authorization on open. See [Skills](skills-settings.md) for agent tool handoffs.

Agents can link to authorized Assets in Markdown replies. Following a link opens the system save dialog. OpenUI’s `Link` supports the same downloads. `Image` loads raster images such as PNG, JPEG, GIF, WebP and AVIF. Read access is limited to the corresponding reply or card. Files created by the session and shared file versions are exported with the Room or save.

`Search` provides managed search cache Asset URLs for retrieved pages and search entries, both read-only. Page bodies use Markdown and entries use JSON. The cache lives in the current Room or preset `searchCache` read-only Library; the host writes complete records in standard Library transactions, and branches and archives retain the matching database snapshot. Historical `research` addresses and old research Assets remain readable. Cached resources are exported with the Room or preset save. The host stores bodies by content hash and verifies them on import.

<a id="topic-7"></a>

## Preset chat backgrounds

Declare an image, GIF or short video Asset in a signed plugin belonging to the preset. The manifest’s `presetId` must match the preset UUID and the plugin scope must include the preset. PresetAgent finds the resource through `PresetEditing` and its `catalog.library`, then sets the background with `appearance.background_url`. Common formats include PNG, JPEG, WebP, GIF, MP4 and WebM. Videos loop silently.

The preset stores these settings in `appearance`. `background_url` is the declared Asset URL. `background_blur` defaults to enabled. `theme_color` can override the theme color sampled from the background using `#RRGGBB`. Animated images and videos use a preview frame to keep the theme color stable during playback. Passing an empty string for `background_url` or `theme_color` clears the corresponding setting. Android 12 and later support background blur. The chat adjusts background brightness for light or dark mode. The background resource is exported with the owning plugin.

**HEIF → JPEG** This example is for plugins containing only a background. Ask PresetAgent to create a new project or open the intended background project. In that project, PresetAgent activates FFmpeg, PluginDev, Library and Assets and substitutes the actual attachment AssetURL. Debug before publishing with permission and verify the installed URL in the preset catalog.

```js
async function installBackgroundFile(src) {
  const fs = api.ContainerFS
  const root = await api.Storage.getContainer("pluginDraft")
  const file = await fs.getFile(root, "postcard.jpg", {create:true, mime:"image/jpeg"})
  const dst = await fs.open(file, ["read","write"])
  try {
    const r = await api.FFmpeg.run({readAssets:[src], assetUrl:dst,
      args:["-nostdin","-y","-v","error","-i",src.href,"-frames:v","1","-c:v","mjpeg","-q:v","2","-f","image2pipe","pipe:1"]})
    if (r.exitCode !== 0) throw new Error(r.stderr)
  } finally { await fs.close(dst) }
  const url = await fs.open(await fs.getFile(root,"manifest.library"), ["read","write"])
  try {
    await using db = await api.Library.transform(url)
    const m = await db.get("manifest","root")
    const asset = {id:"postcard",type:"file",path:"postcard.jpg",mimeType:"image/jpeg",accessibility:"public"}
    m.assets = [...(m.assets || []).filter(a => a.id !== asset.id), asset]
    await db.put("manifest",m,"root")
    await db.finish()
    return {type:"asset", href:"minirp://assets/" + m.packageName + "/" + asset.id}
  } finally { await fs.close(url) }
}
return await installBackgroundFile({type:"asset", href:"REPLACE_WITH_ATTACHMENT_ASSET_URL"})
```

Add `backgroundVariants` to the main background Asset and use `square`, `landscape` and `portrait` to reference Asset IDs in the same plugin. Supply any of the three aspect ratios as needed. The app chooses based on the available display area, preferring square when width and height are close. Missing matches fall back to the main Asset. `catalog.library` lists variant URLs in the main Asset’s `variants` field. `background_url` always stores the main Asset URL. The variant files are packaged with the plugin.

```json
{
  "assets": [
    {
      "id": "harbor",
      "type": "file",
      "path": "harbor-square.webp",
      "mimeType": "image/webp",
      "backgroundVariants": {
        "square": "harbor",
        "landscape": "harbor-wide",
        "portrait": "harbor-tall"
      }
    },
    {"id": "harbor-wide", "type": "file", "path": "harbor-wide.webp", "mimeType": "image/webp"},
    {"id": "harbor-tall", "type": "file", "path": "harbor-tall.webp", "mimeType": "image/webp"}
  ]
}
```

<a id="topic-8"></a>

## Inspect and convert resources

- `api.Assets.describe(url)` returns an authorized resource’s MIME type, origin, name and known size.
- `await api.Text.encode(text, {encoding?})` returns `Uint8Array` and `await api.Text.decode(bytes, {encoding?})` returns a string. Await the Promise before calling string methods such as `.trim()`. UTF-8, UTF-16LE and UTF-16BE are supported, up to 64 KiB per call. Invalid sequences report an error. `await api.Text.read(url, {encoding?, offset?, length?})` pages through text, preferring text extracted by the attachment handler. File reads can select encoding from the byte order mark.
- `api.FFmpeg.run(command)` · `api.FFprobe.run(command)` · `api.Curl.run(command)` — Run FFmpeg and ffprobe on the host without a Linux workspace. Use authorized Asset URLs in the arguments and declare each input and output.
- `{args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?}` → `{exitCode, stderr?, assetUrl?, writtenAssets, bytes, output?, timedOut?}`
- `api.Pdf.metadata(url)` reports page count and other document metadata. `api.Pdf.renderPage(url, {page?})` renders one page as PNG, numbered from 1. `api.Pdf.createPage(imageUrl)` turns an image into a single-page PDF.

Transfers across the language boundary carry up to 64 KiB of raw bytes per call and preserve the TypedArray view range. Dynamic output is limited to 128 MiB, serialized `options` to 8 KiB, open streams to 16 per call and Asset nesting to eight levels. Handles close automatically five minutes after opening, even if never read, freeing their slots. Updating or uninstalling the owning plugin revokes old handles opened by the app.
<a id="topic-9"></a>

## HTTP, pickers and attachments

| API | Permission | Arguments and result |
| --- | --- | --- |
| `api.Curl.run` | `http` | One declared HTTP(S) origin per request. No automatic redirects, proxy or local paths. Use Secrets for credentials. |
| `api.Picker.media` | `picker` | `{type?}`, type `image`, `video` or `both`. Android uses the system Photo Picker. |
| `api.Picker.file` | `picker` | `{mimeTypes?}` supports specific MIME types and wildcards. Android uses the system document picker and interactive desktop sessions use a file picker. |
| `api.Attachments.open` | File access granted for the current call | `{id}` → the same stream structure as `api.Assets.openRead`. Only files authorized by user selection or an attachment event can be opened. Stream MIME metadata comes from the picker or attachment event. |

Pickers return `{files:[{id,name,mime}]}`. When the user cancels, `files` is empty. File IDs are host references and can only be opened in a call that has received the corresponding authorization.

Attachment types declare `{id,name,mimeTypes,handler,thumbnail?}`. The handler gets the file from `event.attachment` and returns `{text}` for the model, limited to 64,000 characters. Converted attachments appear as text in the model request. The original file stays with the conversation. `thumbnail` is a private image Asset ID whose MIME type must be PNG, JPEG or WebP. The host binds the attachment reference to a dynamic resource and independently fetches and displays it by Asset URL when the UI needs it.

## Knowledge libraries

Signed plugins can declare public Libraries and entries. `access.read` and `access.write` authorize Agent roles; `"*"` means all roles and an empty list denies all. Omitted read access allows reading; omitted write access is read-only. Writes also require the plugin to be enabled for the current preset and the Asset to declare `"writable": true`. Discover authorized entries with `api.Storage.getLibrary("catalog")`.

The public knowledge catalog from `getLibrary("catalog")` uses AssetURL objects as keys in its `entries` store. Each record contains `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` and `writable`. Pass an entry's `assetUrl` object directly to read, search or edit authorized content. The `library` field identifies the owning Library's index Asset.

The `searchCache` retains the Room or preset scope used by search and is read-only to Agents and plugins. Open it with `await api.Library.read(await api.Storage.getLibrary("searchCache"))`; `queries` holds complete result records keyed by search text, and `pages` holds complete page records keyed by WebURL. Each record’s `assetUrl` identifies its research Asset. The old `getLibrary("research")` address remains as a read-only alias. The host writes new search results in standard Library transactions; Agents and plugins cannot write the cache directly.

Send follow-up instructions with `api.Communications.sendMessage` using the subagent ID as `to`. Publish chat messages with the currently authorized `chatSend`. The optional `attachments` parameter for `chatSend` and `sendMessage` is an authorized `AssetURL[]`, for example `[assetUrl]`, where each entry is a `{type:"asset",href:...}` object and grants recipients read access. The message body `text` stays textual. Use `assetUrl.href` for a Markdown link in that body.

Migration converts string `asset_urls` in older Room archives. Public message APIs use AssetURL objects for attachments.
