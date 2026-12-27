# 内置 Skill 索引

## Agent 在 Code Mode 中发现 Skill

1. 在 `exec` 里使用 `return (await api.Skills.list()).map(({name,active}) => ({name,active}))` 查询当前可用项。只查已激活项时使用 `return (await api.Skills.listActive()).map(s => s.name)`。
2. 对尚未激活的 Skill，把目录返回的 `url` 交给模型工具 `activateSkill`，例如 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/Library"}]}`。已有权限才可使用相应资源。
3. 下一次 `exec` 里用 `await api.Skills.inspect(name)` 查说明。调用服务时用 `const client = await api.Skills.open(name)`，按实际签名传参。Library 数据操作直接用 `api.Library.read`。

## 插件在处理器中发现 Skill

用 `await api.Skills.list()` 查看当前插件能使用的 Skill 和文档。插件使用 `url` 打开 Skill，宿主在调用时重新核对授权。下表用于插件 SDK，Agent 可用的方法以当前会话为准。表中列出 SDK 属性及区分大小写的 URL 后缀。将后缀接在 `minirp://skills/minirp.api/` 后即可调用 `api.Skills.open()`。

```ts
const probe = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.api/FFprobe" })
const result = await probe.run({args:["-v","error","-show_format","-of","json",url.href], readAssets:[url]})
```

## 按用途查找

| SDK | URL | 基本用途 | 清单权限 | 文档 Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | 查询当前主体、直接调用方及执行身份 | 按资源授权 | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | 搜索和局部替换文本、二进制及授权资源 | 按资源授权 | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `Skills` | 发现与打开 Skill | 按资源授权 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `Storage` | 查找存储容器 | 按资源授权 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `Workspace` | 执行 Linux 工作区命令 | workspace.execute | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `ContainerFS` | 管理文件及句柄 | 按资源授权 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `Library` | 打开数据库和执行事务 | 按资源授权 | [`Library.library`](minirp://assets/minirp.api/Library) |
| `api.Assets` | `Assets` | 读写和授权资源 | 按资源授权 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `Text` | 文本编码与解码 | 按资源授权 | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `FFmpeg` | 使用宿主 FFmpeg 处理媒体 | 按资源授权 | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `FFprobe` | 读取媒体流、编码和时长 | 按资源授权 | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `Curl` | 使用宿主 cURL 传输数据 | http | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `Pdf` | 读取与生成 PDF | 按资源授权 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `Hooks` | 发射状态、消费热流、订阅宿主生命周期事件 | 按资源授权 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `Actions` | 使用 RPC Stub | 按资源授权 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `Attachments` | 读取本次调用附带的附件 | 按资源授权 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `Picker` | 选择文件或媒体 | picker | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `Secrets` | 保管、授权和使用凭据 | secrets 和 http | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `Sessions` | 访问授权的会话操作 | 按方法检查 harness.read、harness.write 或 model | [`harness.library`](minirp://assets/minirp.api/harness) |

## 读取方法签名

`actions/<方法名>` 仓库提供 Action 的用途和完整签名，本地只读属性在 `properties/<属性名>` 仓库。签名中引用的 SDK 类型在同一库的 `documentation` 仓库中，读取 `root` 记录的 `types` 字段即可。例如，`types.NativeCommand` 列出了 FFmpeg 命令可以使用的字段。

```ts
const info = (await api.Skills.list()).find(s => s.url.href === "minirp://skills/minirp.api/FFprobe")
if (info) {
    await using doc = await api.Library.read(info.documentation)
    return await doc.get("actions", "run")
}
```

内置 `Hooks` Skill 通过 `onChatLoaded` 等只读字段公开宿主生命周期。用 `api.Skills.inspect("Hooks")` 查看可用字段，也可从文档 Library 的 `hooks/onChatLoaded` 记录读取。记录的 `url` 与反射结果的 `hooks.onChatLoaded.url` 使用相同地址的 HookURL 对象 `{type:"hook",href:...}`，`event` 给出 `chat.loaded` 等宿主事件名。将它作为 `actions.subscriptions` 条目的 `source`，绑定到本包 Skill 中返回 `Promise<void>` 的 Action。

升级旧包时，打包器可转换受支持的旧版顶层 `hooks` 声明。保留的绑定只把已登记的宿主生命周期事件接到本包回调。标准订阅与本地回调绑定同一事件时，宿主优先投递给标准订阅。

Agent 在 Code Mode 中激活 `Library` 后，可从 `await api.Library.read(await api.Storage.getLibrary("manual"))` 返回的数据库读取 `await db.get("topics", "api")` 的 `text` 字段。已知文档 AssetURL 时可直接查单个方法。

```js
await using db = await api.Library.read({type:"asset", href:"minirp://assets/minirp.api/ffprobe"})
return await db.get("actions", "run")
```

FFmpeg 和 cURL 直接运行在宿主上，无需 Linux 工作区。FFmpeg 能根据设备和格式使用硬件加速。访问网络需在清单中声明允许的来源。

带有 `@agentSkill` 的受保护宿主服务仅在对应的内置 Skill 调用期间可见。宿主在列出服务、打开文档和执行方法时都会检查调用来源。开发和子代理操作使用宿主已验证的动作及参数，处理函数不能改选其他动作。

PluginDev 的调试、发布和验证以及 OpenUI.preview 以 HookURL 接收可选的 `handler`，需指定调用项目自身声明的处理器。参见 [PluginDev](packaging.md).

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/host-skills.md) · [English](../i18n/en/plugins/host-skills.md) · [日本語](../i18n/ja/plugins/host-skills.md) · [한국어](../i18n/ko/plugins/host-skills.md) · [Español](../i18n/es/plugins/host-skills.md) · [Français](../i18n/fr/plugins/host-skills.md) · [Deutsch](../i18n/de/plugins/host-skills.md)
<!-- /doc-languages -->
