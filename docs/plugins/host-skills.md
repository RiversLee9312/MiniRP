# 内置 Skill 索引

`api.skills.list()` 列出当前插件能发现的 Skill，包含说明和文档 Library 引用。内置 Skill 的 URL 为 `minirp://skills/minirp.api/<名称>`。SDK 保留同名属性作为快捷入口。两个入口使用相同的实现和授权。

```ts
const media = await api.skills.open("minirp://skills/minirp.api/media")
const result = await media.ffprobe({args:["-v","error","-show_format","-of","json",url], read_assets:[url]})
```

## 按用途查找

| Skill | 基本用途 | 清单权限 | 文档 Library |
| --- | --- | --- | --- |
| `skills` | 发现与打开 Skill | 按资源授权 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `storage` | 查找存储容器 | 按资源授权 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `workspace` | 执行 Linux 工作区命令 | workspace.execute | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `containerFS` | 管理文件及句柄 | 按资源授权 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `library` | 打开数据库和执行事务 | 按资源授权 | [`library.library`](minirp://assets/minirp.api/library) |
| `assets` | 读写和授权资源 | 按资源授权 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `text` | 文本编码与解码 | 按资源授权 | [`text.library`](minirp://assets/minirp.api/text) |
| `media` | 使用宿主 FFmpeg 处理媒体 | 按资源授权 | [`media.library`](minirp://assets/minirp.api/media) |
| `network` | 使用宿主 cURL 传输数据 | http | [`network.library`](minirp://assets/minirp.api/network) |
| `pdf` | 读取与生成 PDF | 按资源授权 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `hooks` | 发射状态、消费热流、订阅宿主生命周期事件 | 按资源授权 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `actions` | 使用 RPC Stub | 按资源授权 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `attachments` | 读取本次调用附带的附件 | 按资源授权 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `picker` | 选择文件或媒体 | picker | [`picker.library`](minirp://assets/minirp.api/picker) |
| `secrets` | 保管、授权和使用凭据 | secrets 和 http | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `harness` | 访问授权的会话操作 | 按方法检查 harness.read、harness.write 或 model | [`harness.library`](minirp://assets/minirp.api/harness) |

## 读取方法签名

`methods` 仓库按方法名提供用途和完整签名。签名中引用的 SDK 类型在同一库的 `documentation` 仓库中，读取 `root` 记录的 `types` 字段即可。例如，`types.NativeCommand` 列出了 FFmpeg 命令可以使用的字段。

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

宿主事件由内置 `hooks` Skill 导出。通过 `api.skills.list()` 找到它的文档 Library，在文档的 `methods` 仓库读取 `event:chat-loaded` 等记录。使用 `actions.subscriptions` 将宿主或插件事件 URL 映射到本包声明的类型化 Action。旧的 `hooks` 字段只保留宿主事件的本地回调。

Agent 从 `read_manual` 的 `api` 主题查看索引后，可在 Code Mode 中直接读取文档记录。

```js
return await skills.library.transaction({
    url: "minirp://assets/minirp.api/media", store: "methods",
    operations: [{op: "get", key: "ffprobe"}]
})
```

FFmpeg 和 cURL 直接运行在宿主上，无需 Linux 工作区。FFmpeg 能根据设备和格式使用硬件加速。访问网络需在清单中声明允许的来源。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/host-skills.md) · [English](../i18n/en/plugins/host-skills.md) · [日本語](../i18n/ja/plugins/host-skills.md) · [한국어](../i18n/ko/plugins/host-skills.md) · [Español](../i18n/es/plugins/host-skills.md) · [Français](../i18n/fr/plugins/host-skills.md) · [Deutsch](../i18n/de/plugins/host-skills.md)
<!-- /doc-languages -->
