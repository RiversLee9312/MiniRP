# Built-in Skill index

`api.skills.list()` lists the Skills the current plugin can discover, including descriptions and documentation Library references. A built-in Skill's URL is `minirp://skills/minirp.api/<name>`. The SDK also exposes named shortcuts. Both entry points use the same implementation and authorization.

```ts
const media = await api.skills.open("minirp://skills/minirp.api/media")
const result = await media.ffprobe({args:["-v","error","-show_format","-of","json",url], read_assets:[url]})
```

## Find a Skill by purpose

| Skill | Purpose | Manifest permissions | Documentation Library |
| --- | --- | --- | --- |
| `skills` | Discover and open Skills | Resource access rules | [`skills.library`](minirp://assets/minirp.api/skills) |
| `storage` | Find storage containers | Resource access rules | [`storage.library`](minirp://assets/minirp.api/storage) |
| `workspace` | Run Linux workspace commands | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `containerFS` | Manage files and handles | Resource access rules | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `library` | Open databases and run transactions | Resource access rules | [`library.library`](minirp://assets/minirp.api/library) |
| `assets` | Read, write and grant access to resources | Resource access rules | [`assets.library`](minirp://assets/minirp.api/assets) |
| `text` | Encode and decode text | Resource access rules | [`text.library`](minirp://assets/minirp.api/text) |
| `media` | Process media with host FFmpeg | Resource access rules | [`media.library`](minirp://assets/minirp.api/media) |
| `network` | Transfer data with host cURL | `http` | [`network.library`](minirp://assets/minirp.api/network) |
| `pdf` | Read and generate PDFs | Resource access rules | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `hooks` | Emit state, consume hot streams and subscribe to host lifecycle events | Resource access rules | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `actions` | Use RPC Stubs | Resource access rules | [`actions.library`](minirp://assets/minirp.api/actions) |
| `attachments` | Read attachments passed to this call | Resource access rules | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `picker` | Select files or media | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `secrets` | Store, authorize and use credentials | `secrets` and `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `harness` | Run authorized session operations | Each method checks `harness.read`, `harness.write` or `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Read method signatures

Look up a method's purpose and complete signature by name in `methods`. SDK types used in signatures are in the `types` field of the `root` record in the same Library's `documentation` store. For example, `types.NativeCommand` lists the fields available to FFmpeg commands.

```ts
const info = (await api.skills.list()).find(s => s.url === "minirp://skills/minirp.api/media")
if (info) {
    const doc = await api.library.open(info.documentation)
    try {
        return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("ffprobe"))
    } finally {
        await doc.close()
    }
}
```

The built-in `hooks` Skill exports host events. Find its documentation Library through `api.skills.list()` and read entries such as `event:chat-loaded` in its `methods` store. Use `actions.subscriptions` to map a host or plugin event URL to a typed Action declared in your package. The legacy `hooks` field continues to support local host-event callbacks.

Agents can look up the index using the `api` topic of `read_manual`, then read individual documentation records in Code Mode.

```js
return await skills.library.transaction({
    url: "minirp://assets/minirp.api/media", store: "methods",
    operations: [{op: "get", key: "ffprobe"}]
})
```

FFmpeg and cURL run on the host without a Linux workspace. FFmpeg can use hardware acceleration when the device and format support it. Declare allowed origins in the manifest to access the network.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · **English** · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
