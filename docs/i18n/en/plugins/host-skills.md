# Built-in Skill index

Use `api.Skills.list()` to discover available Skills and documentation. The table pairs SDK properties with case-sensitive URL suffixes. Append a suffix to `minirp://skills/minirp.api/` for `api.Skills.open()`.

```ts
const probe = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.api/FFprobe" })
const result = await probe.run({args:["-v","error","-show_format","-of","json",url.href], readAssets:[url]})
```

## Find a Skill by purpose

| SDK | URL | Purpose | Manifest permissions | Documentation Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | Inspect the current principal, direct caller and executions | Resource access rules | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | Search and edit text, binary data and authorized resources | Resource access rules | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `Skills` | Discover and open Skills | Resource access rules | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `Storage` | Find storage containers | Resource access rules | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `Workspace` | Run Linux workspace commands | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `ContainerFS` | Manage files and handles | Resource access rules | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `Library` | Open databases and run transactions | Resource access rules | [`Library.library`](minirp://assets/minirp.api/Library) |
| `api.Assets` | `Assets` | Read, write and grant access to resources | Resource access rules | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `Text` | Encode and decode text | Resource access rules | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `FFmpeg` | Process media with host FFmpeg | Resource access rules | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `FFprobe` | Inspect streams, codecs and duration | Resource access rules | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `Curl` | Transfer data with host cURL | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `Pdf` | Read and generate PDFs | Resource access rules | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `Hooks` | Emit state, consume hot streams and subscribe to host lifecycle events | Resource access rules | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `CodeMode` | `CodeMode` | Look up shared SDK types | Runtime environment | `api.Skills.inspect("CodeMode")` |
| `api.Attachments` | `Attachments` | Read attachments passed to this call | Resource access rules | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `Picker` | Select files or media | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `Secrets` | Store, authorize and use credentials | `secrets` and `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `Sessions` | Run authorized session operations | Each method checks `harness.read`, `harness.write` or `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Read method signatures

Each Skill’s `actions` table lists operations and signatures, and `hooks` lists event fields. Look up the full Type Identifier in `exportedTypes` for its `fields` and `methods`. The `importedTypes` table identifies other Skills’ declarations, such as `minirp.api.CodeMode.NativeCommand`.

```ts
const info = (await api.Skills.list()).find(s => s.url.href === "minirp://skills/minirp.api/FFprobe")
if (info) {
    await using doc = await api.Library.read(info.documentation)
    return (await Selector.where(Selector.key().eq("run")).select(doc.tables.actions).result())[0]
}
```

The `hooks/onChatLoaded` record in the built-in `Hooks` Skill describes the Hook. Use `(await api.Skills.inspect("Hooks")).hooks.onChatLoaded.url` as the `source` in `actions.subscriptions`. Target an Action in a local Skill that returns `Promise<void>`.

When upgrading an older package, the packager can convert supported legacy top-level `hooks` declarations. A retained binding connects a registered host lifecycle event to a callback in the same package. If a standard subscription and a local callback use the same event, the host delivers to the standard subscription.

Agents can read `knowledge/api` in the `manual` Library. Its `content` field contains the index. An existing documentation AssetURL also allows a direct lookup.

```js
await using db = await api.Library.read({type:"asset", href:"minirp://assets/minirp.api/ffprobe"})
return (await Selector.where(Selector.key().eq("run")).select(db.tables.actions).result())[0]
```

FFmpeg and cURL run on the host without a Linux workspace. FFmpeg can use hardware acceleration when the device and format support it. Declare allowed origins in the manifest to access the network.

Protected host Skills tagged with `@agentSkill` are available only during a call to the corresponding built-in Skill. The host checks the caller when listing Skills, opening documentation and invoking methods. Development and subagent handlers use the action and arguments already validated by the host and cannot substitute another action.

PluginDev debugging, publishing, verification and OpenUI.preview accept a HookURL as their optional `handler`. It must identify a handler declared in the assigned project. See [PluginDev](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · **English** · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
