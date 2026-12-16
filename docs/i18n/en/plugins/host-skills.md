# Built-in Skill index

Use `api.Skills.list()` to discover available Skills and documentation. The table pairs SDK properties with case-sensitive URL suffixes. Append a suffix to `minirp://skills/minirp.api/` for `api.Skills.open()`.

```ts
const probe = await api.Skills.open("minirp://skills/minirp.api/ffprobe")
const result = await probe.run({args:["-v","error","-show_format","-of","json",url], readAssets:[url]})
```

## Find a Skill by purpose

| SDK | URL | Purpose | Manifest permissions | Documentation Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | Inspect the current principal, direct caller and executions | Resource access rules | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | Search and edit text, binary data and authorized resources | Resource access rules | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `skills` | Discover and open Skills | Resource access rules | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `storage` | Find storage containers | Resource access rules | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `workspace` | Run Linux workspace commands | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `containerFS` | Manage files and handles | Resource access rules | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `library` | Open databases and run transactions | Resource access rules | [`library.library`](minirp://assets/minirp.api/library) |
| `api.Assets` | `assets` | Read, write and grant access to resources | Resource access rules | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `text` | Encode and decode text | Resource access rules | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `ffmpeg` | Process media with host FFmpeg | Resource access rules | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `ffprobe` | Inspect streams, codecs and duration | Resource access rules | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `curl` | Transfer data with host cURL | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `pdf` | Read and generate PDFs | Resource access rules | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `hooks` | Emit state, consume hot streams and subscribe to host lifecycle events | Resource access rules | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `actions` | Use RPC Stubs | Resource access rules | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `attachments` | Read attachments passed to this call | Resource access rules | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `picker` | Select files or media | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `secrets` | Store, authorize and use credentials | `secrets` and `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `harness` | Run authorized session operations | Each method checks `harness.read`, `harness.write` or `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Read method signatures

Look up a method's purpose and complete signature by name in `methods`. SDK types used in signatures are in the `types` field of the `root` record in the same Library's `documentation` store. For example, `types.NativeCommand` lists the fields available to FFmpeg commands.

```ts
const info = (await api.Skills.list()).find(s => s.url === "minirp://skills/minirp.api/ffprobe")
if (info) {
    const doc = await api.Library.openDB(info.documentation)
    try {
        const tx = doc.transaction("methods", "readonly")
        const result = await tx.store.get("run")
        await tx.done
        return result
    } finally {
        await doc.close()
    }
}
```

The built-in `hooks` Skill exports host events. Find its documentation Library through `api.Skills.list()` and read entries such as `event:chat-loaded` in its `methods` store. Use `actions.subscriptions` to map a host or plugin event URL to a typed Action declared in your package. The legacy `hooks` field continues to support local host-event callbacks.

Agents can look up the index using the `api` topic of `api.Storage.getLibrary("manual")`, then read individual documentation records in Code Mode.

```js
const db = await api.Library.openDB("minirp://assets/minirp.api/ffprobe")
const tx = db.transaction("methods")
const method = await tx.store.get("run")
await tx.done; await db.close()
return method
```

FFmpeg and cURL run on the host without a Linux workspace. FFmpeg can use hardware acceleration when the device and format support it. Declare allowed origins in the manifest to access the network.

Protected host services tagged with `@agentSkill` are available only during a call to the corresponding built-in Skill. The host checks the caller when listing services, opening documentation and invoking methods. Development and subagent handlers use the action and arguments already validated by the host and cannot substitute another action.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · **English** · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
