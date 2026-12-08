<a id="topic-1"></a>

# Actions, Assets and platform I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · **English** · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

Plugins expose callable entry points through Action URLs and resources through Asset URLs. Tools exposed to the model by a Skill can reference a declared Action URL. Direct plugin calls to the URL use ordinary Action authorization.

<a id="topic-2"></a>

## Actions

- A Hook URL has the form `minirp://hooks/<packageName>/<id>`.
- An event source URL has the form `minirp://hooks/<packageName>/<id>`. Only the declaring package can publish to it.

MiniRP generates `minirp://` URLs. Existing signed packages can still use `minichat://` addresses. Actions match the same event source across both spellings. A third-party package’s identity remains its `packageName` and certificate.
- Subscribers and callees use their own permissions. The host fills `event.sender` with the caller’s package name. `event.url` is the Hook or event source URL of this call. `event.name` is `actions.invoke` or `actions.publish` respectively.
- Pass binary resources by named URL references in `event.assets`. Opening the URL checks access using the recipient’s identity. Ordinary JSON Hook arguments follow the event structure defined by the host for each event.

| API | Arguments and result |
| --- | --- |
| `actions.invoke({url, assets?})` | Trigger a declared Hook in this or another plugin. Returns `{accepted:true}` when queued. Rejects an unavailable target, invalid URL, insufficient resource access or full queue. |
| `actions.publish({url, assets?})` | Publish an event declared by this plugin. Returns `{accepted:true, subscribers}` with the number of subscribers successfully queued. |
| `actions.publishOutput({text, name?, mime?})` | Publish a text result from a Skill tool’s Action. Returns `{output}` for up to 8,192 Unicode code points, otherwise `{asset_url, size, instruction}`. The default filename is `tool-output.txt` and type `text/plain`. |
| `assets` argument | Form: `{report:"minirp://assets/com.example.notes/report"}`. At most 16 named URLs per call. |
| Platform Actions | Built-in settings can open `minirp://hooks/minirp.app/language`, `providers`, `models` and `plugins`. The client handles routing. |

Actions are delivered asynchronously. For a reply, agree on a second Hook or event source in the protocol. Publish the data Asset first and pass its URL to the recipient. Nested forwarding is limited to eight levels.

<a id="topic-3"></a>

### Long tool output

Give web page bodies, command logs and generated reports to `api.actions.publishOutput`. Combine the result with summary fields such as an exit code, title or source URL. The temporary Asset preserves the entire UTF-8 content, up to 128 MiB. It is readable only in the current agent session and reclaimed by the host after seven days. Agents can search it with `assets` or provide a download link in a reply. Links already shared with the user retain the published file version.

```js
return {
  source: page.url,
  ...await api.actions.publishOutput({
    text: page.markdown,
    name: "webpage.md",
    mime: "text/markdown",
  }),
};
```

A background operation can first return an authorized output Asset URL and a `db_key`. Express status with `running`, `failed` and `success` and update it after writing the output. The agent can subscribe to that key via `db_watch` and read current status with `db_read`. To expose plugin progress to agents, declare a progress item under the Skill’s `stateEntries` to give it an observable session DB projection.

<a id="topic-4"></a>

## Assets

An Asset URL has the form `minirp://assets/<packageName>/<id>`. Each manifest entry specifies `id`, `type`, `mimeType` and optional `accessibility`.

- For `type: "file"`, specify `path` in the ZIP. The host reads the verified entry rather than interpreting the URL as a filesystem path. Paths allow ASCII letters, digits, periods, hyphens, underscores and the directory separator `/`. Every segment must be nonempty.
- For `type: "dynamic"`, specify an Actions `handler` URL in this package. The handler receives `asset.requested` with `url`, `request` (read arguments), `sender` (calling package name or the host’s `null`), and `attachment` for attachment preview requests. Return `Uint8Array`, `ReadableStream<Uint8Array>` or a corresponding Promise.
- `private` is the default, accessible only to the owning plugin and host. `protected` also permits packages signed with the same X.509 certificate. `public` permits reads by other plugins. Matching package names, certificate subjects or public keys cannot substitute for matching certificate fingerprints.

<a id="topic-5"></a>

### Watch for Asset changes

Set `listenable: true` in the Asset declaration and point `changeEvent` to an Event URL declared in the package’s `actions.events`. Each Asset has its own change event source. Subscribers bind that Event URL to their own declared Hook URL in `actions.subscriptions`. The owner can subscribe the same way.

```json
{
  "actions": {
    "events": ["notes-changed"],
    "handlers": { "refresh": "refresh" },
    "subscriptions": {
      "minirp://hooks/com.example.notes/notes-changed": "minirp://hooks/com.example.notes/refresh"
    }
  },
  "assets": [{
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": "minirp://hooks/com.example.notes/notes-changed"
  }]
}
```

The host delivers `asset.changed` after a new version of a writable Asset has been committed. The owner of a dynamic Asset can call `await api.assets.notifyChanged(api.assets.url("summary"))` after updating the data. Only declared dynamic Assets support manual notification. The host generates events for this source.

The Hook receives `url`, `source`, `sender`, `assets.asset` and `reason`. A write has reason `write` and includes the new content’s `size`. Dynamic notifications use reason `invalidate`. The event carries a resource URL. Opening it reads the current content for the corresponding preset. Delivery uses the preset and language at the time of the change and reaches only subscribers authorized to read the Asset in that preset. A full event queue skips that subscriber. `notifyChanged` returns the number successfully queued.

<a id="topic-6"></a>

### Publish and read dynamic text

Replace `com.example.notes` in the example with the manifest’s `packageName`. Declare `"summary": "summary"` in `actions.handlers` and add this `assets` declaration.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/com.example.notes/summary"}
```

Register the handler in the entry point. The host passes `api` as the handler’s second argument. Helper modules can accept `api` as an argument.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.text.encode("Ready");
    },
};
```

After publishing, the project’s PluginAgent activates `assets`, opens `minirp://assets/com.example.notes/summary` using `grep` and checks for `Ready`. This executes the installed resource handler in the current preset. The project self-test entry point exposes only that project’s installed public resources.

| API | Arguments and result |
| --- | --- |
| `assets.url(id)` | Generate a URL synchronously for a resource in this package. Throws on invalid ID syntax. |
| `assets.open(url, options?)` | Returns `{mimeType, length, body}`. An unknown length is `null`. `body` is a WHATWG readable byte stream supporting default and BYOB readers, async iteration and cancellation. The caller must consume, release or cancel it. |
| `assets.read(url, options?)` | Returns `{mimeType, bytes:Uint8Array}`. For small resources, reads up to 8 MiB. Use `open` for larger resources. |

An agent can pass an authorized Asset URL to a Skill tool. In this call, `assets.open` and `assets.read` can open resources passed in the arguments, including workspace attachments and resources from other tools. The host rechecks the original authorization on open. See [Skills](skills-settings.md) for agent tool handoffs.

Agents can link to authorized Assets in Markdown replies. Following a link opens the system save dialog. OpenUI’s `Link` and `@OpenUrl` support the same downloads. `Image` loads raster images such as PNG, JPEG, GIF, WebP and AVIF. Read access is limited to the corresponding reply or card. Files created by the session and shared file versions are exported with the Room or save.

`search` and `search-full` provide private Asset URLs for retrieved pages and search entries. Page bodies use Markdown and entries use JSON. Both can be viewed and edited through `assets`. Tool results authorize the current session. Branches resolve the matching version from their snapshot. Staged candidates are available only during the research turn. Cached resources are exported with the Room or preset save. The host stores bodies by content hash and verifies them on import.

<a id="topic-7"></a>

## Preset chat backgrounds

Declare an image, GIF or short video Asset in a signed plugin belonging to the preset. The manifest’s `presetId` must match the preset UUID and the plugin scope must include the preset. PresetAgent finds the resource through `preset-editing` and its `list_chat_backgrounds`, then sets the background with `configure_chat_appearance`. Common formats include PNG, JPEG, WebP, GIF, MP4 and WebM. Videos loop silently.

The preset stores these settings in `appearance`. `background_url` is the declared Asset URL. `background_blur` defaults to enabled. `theme_color` can override the theme color sampled from the background using `#RRGGBB`. Animated images and videos use a preview frame to keep the theme color stable during playback. Passing an empty string for `background_url` or `theme_color` clears the corresponding setting. Android 12 and later support background blur. The chat adjusts background brightness for light or dark mode. The background resource is exported with the owning plugin.

Add `backgroundVariants` to the main background Asset and use `square`, `landscape` and `portrait` to reference Asset IDs in the same plugin. Supply any of the three aspect ratios as needed. The app chooses based on the available display area, preferring square when width and height are close. Missing matches fall back to the main Asset. `list_chat_backgrounds` lists variant URLs in the main Asset’s `variants` field. `background_url` always stores the main Asset URL. The variant files are packaged with the plugin.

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

- `api.assets.describe(url)` returns an authorized resource’s MIME type, origin, name and known size.
- `await api.text.encode(text, {encoding?})` returns `Uint8Array` and `await api.text.decode(bytes, {encoding?})` returns a string. Await the Promise before calling string methods such as `.trim()`. UTF-8, UTF-16LE and UTF-16BE are supported, up to 64 KiB per call. Invalid sequences report an error. `await api.text.read(url, {encoding?, offset?, length?})` pages through text, preferring text extracted by the attachment handler. File reads can select encoding from the byte order mark.
- `api.image.metadata(url)` reports dimensions and available format information. `api.image.decode(url)` returns `AssetBody` plus `width`, `height` and `pixel_format:"rgba8"`. The stream contains RGBA bytes in row order. `api.image.encode(url, {format?, quality?})` encodes the source image as PNG, JPEG or WebP. Decoding and re-encoding limit the longest edge to 2048 pixels.
- `api.media.videoMetadata(url)` reports video properties. `api.media.decodeFrame(url, {start_ms?})` outputs PNG. `api.media.decodeAudio(url, {start_ms?, duration_ms?})` reads part of an audio file or video soundtrack as PCM WAV. `api.media.encodeAudio` also exports the same segment as PCM WAV. `api.media.encodeVideo` outputs H.264/AAC MP4 with the same timing arguments. Segments default to 10 seconds, maximum 30 seconds.
- `api.pdf.metadata(url)` reports page count and other document metadata. `api.pdf.renderPage(url, {page?})` renders one page as PNG, numbered from 1. `api.pdf.createPage(imageUrl)` turns an image into a single-page PDF.

Converted output is a `AssetBody` that can be consumed in the current call. A dynamic Asset handler can return `body` and a Skill tool can return the corresponding URL as `returnType: "asset-url"`. Android uses system image, audio and PDF APIs and Media3 Transformer for MP4 transcoding. Desktop uses FFmpeg, Poppler and `img2pdf` for PDF creation from PATH. Asset access, file size, time and plugin invocation limits still apply.

`image.preview`, `media.decodeFrame` and `pdf.renderPage` accept optional `viewport` and return the source and actual output dimensions. Android uses region decoding and tiled PDF rendering. Desktop uses FFmpeg cropping and Poppler rendering. [Android region decoding](https://developer.android.com/reference/android/graphics/BitmapRegionDecoder) · [Android partial PDF rendering](https://developer.android.com/reference/android/graphics/pdf/PdfRenderer.Page) · [FFmpeg crop filter](https://ffmpeg.org/ffmpeg-filters.html#crop)

Transfers across the language boundary carry up to 64 KiB of raw bytes per call and preserve the TypedArray view range. Dynamic output is limited to 128 MiB, serialized `options` to 8 KiB, open streams to 16 per call and Asset nesting to eight levels. Handles close automatically five minutes after opening, even if never read, freeing their slots. Updating or uninstalling the owning plugin revokes old handles opened by the app.
<a id="topic-9"></a>

## HTTP, pickers and attachments

| API | Permission | Arguments and result |
| --- | --- | --- |
| `http.request` | `http` | `{url,method?,headers?,body?,timeout_ms?}` → `{status,headers,body}`. GET, HEAD, POST, PUT, PATCH and DELETE are supported, default GET. Request bodies are limited to 256 Ki characters and UTF-8 responses to 1 MiB. Timeouts are 1–30 seconds, default 15. 3xx responses are returned normally. |
| `picker.media` | `picker` | `{type?}`, type `image`, `video` or `both`. Android uses the system Photo Picker. |
| `picker.file` | `picker` | `{mimeTypes?}` supports specific MIME types and wildcards. Android uses the system document picker and interactive desktop sessions use a file picker. |
| `attachments.open` | File access granted for the current call | `{id}` → the same stream structure as `assets.open`. Only files authorized by user selection or an attachment event can be opened. Stream MIME metadata comes from the picker or attachment event. |

Pickers return `{files:[{id,name,mime}]}`. When the user cancels, `files` is empty. CLI stdio mode has no interactive picker. File IDs are host references and can only be opened in a call that has received the corresponding authorization.

Attachment types declare `{id,name,mimeTypes,handler,thumbnail?}`. The handler gets the file from `event.attachment` and returns `{text}` for the model, limited to 64,000 characters. Converted attachments appear as text in the model request. The original file stays with the conversation. `thumbnail` is a private image Asset ID whose MIME type must be PNG, JPEG or WebP. The host binds the attachment reference to a dynamic resource and independently fetches and displays it by Asset URL when the UI needs it.

## Knowledge libraries

Signed plugins declare libraries in `libraries`. Use a public index Asset for `asset` and public Assets for `entries`. A library can specify Agent roles in `access.read` and `access.write`. `"*"` grants all roles and an empty list grants none. Omitted read access allows all roles and omitted write access makes the library read-only. Edits also require read access, an enabled plugin in scope, and `"writable": true` on the Asset. `search_library` reports whether a result is writable. `read_library_entry` and `write_library_entry` read and replace entries. Read long content by Asset URL with `grep` in `assets`. Use `cache_library_research` to retain fetched pages and search results in their existing scope. World facts stay with their Room or branch. EnvAgent can edit them and the preset knowledge base.

Send follow-up instructions with `send_message` using the subagent ID as `to`. Publish chat messages with `chat_send`. Both tools accept an `attachments` array of authorized Asset URLs and grant recipients read access.
