# Actions、Assets 与平台 I/O

## Actions

插件处理器使用本次调用传入的 `api`，并发调用之间不要共享可变的调用上下文。Agent 在 `exec` 内使用注入的 `api`。用 `await api.Skills.listActive()` 核对当前可调用的 Skill，用 `await api.Skills.list()` 查可用项。授权和激活范围随会话而变。

公开结果字段使用 camelCase。用 `api.Text.read` 返回的 `nextOffset` 读取下一页，值为 `null` 时结束。`api.Pdf.renderPage` 用 `sourceWidth` 和 `sourceHeight` 表示原始尺寸。`api.Actions.publishOutput` 返回长输出的 `assetUrl`。Code Mode 通过 `api.Skills.inspect` 返回 `displayName`。

服务必须由有文档的 Skill 导出。请先阅读[声明、授权和调用示例](foundations.md)，再查阅[内置 Skill 索引](host-skills.md)。未导出的内部处理函数不会接受来自其他插件的调用。

## Hooks

服务在 Stub 上提供只读的流字段。字段的地址是 `minirp://hooks/<packageName>/<id>`。静态订阅在 `actions.subscriptions` 中绑定本包声明的 Action。宿主校验导出该字段的 Skill 和接收方的权限。旧地址可匹配同一事件源，旧插件需要先迁移。

| API | 参数与结果 |
| --- | --- |
| `api.Actions.stub(url)` | 获取服务的 Stub。方法返回 Promise，流字段支持 `current()` 查看和 `next()` 等待。 |
| `api.Hooks.source<T>(url)` | 为服务所有者提供只写字段。调用 `await source.ready.emit(value)` 发送新值。 |
| `api.Hooks.stateFlow(field)` | 迭代最新状态，合并重复值。 |
| `api.Hooks.sharedFlow(field)` | 仅迭代新发射的值，保留重复值。 |
| `api.Actions.publishOutput({text, name?, mime?})` | 在 Skill 工具的 Action 中发布文本结果。最多 8192 个 Unicode 码点时返回 `{output}`，更长时返回 `{assetUrl, size, instruction}`。默认文件名为 `tool-output.txt`，类型为 `text/plain`。 |
| `assets` 参数 | 形如 `{report:"minirp://assets/com.example.notes/report"}`，每次至多 16 个命名 URL。 |
| 平台 Action | 内置设置可打开 `minirp://hooks/minirp.app/language`、`providers`、`models`、`plugins`，由客户端路由。 |

发布通知的 Promise 只确认入队。需要返回值时使用 Action 服务。嵌套转发最多 8 层。

如果发布方或接收方失去预设访问权，宿主会取消该预设中尚未送达的排队事件。恢复权限不会补发旧事件。重新授权后，Agent 必须重新订阅受影响的插件 Hook。其他预设的订阅不受影响。

### 长工具输出

可以把正文或日志和标题、退出码、来源 URL 一起返回。Code Mode 脚本收到完整结果，可以先筛选或合并再返回。`exec` 的最终结果超出模型预算时会返回预览。会话具备 Asset 能力时，宿主也会保存完整结果并返回可用 `api.Ripgrep.search` 查询的 URL。超过 8 MiB 的 JSON 结果需要先筛选。

```js
return {
  source: page.url,
  output: page.markdown,
};
```

后台操作可以先返回已授权的输出 Asset URL 和一个 `db_key`。通过 `running`、`failed`、`success` 表达操作状态，完成写入输出后再更新状态。智能体可以用 `api.Hooks.watch({key})` 订阅该键，并用 `api.Library.openDB(info.stateLibrary)` 读取当前状态。插件需要给智能体暴露自己的进度时，可在 Skill 的 `stateEntries` 声明进度项，使其获得可观察的会话 DB 投影。

## Assets

### 搜索和局部修改

`before`、`after` 分别指定整段匹配前后的上下文行数。跨行匹配的最后一行仍属于匹配内容。目录搜索返回的 `path` 是 PathURL，可直接传给 `edits` 中对应的编辑项。

先选择一个来源，`string` 传原文，`blob` 传 Blob、Uint8Array 或 ArrayBuffer，`asset` 传已授权的 AssetURL，`path` 传文件或目录的 PathURL。四者只能填一个。搜索使用 `pattern`，精确替换使用 `edits`。下例在 Code Mode 和插件中都适用。

```js
const source = { string: "车站将于八点开放" }
const result = await api.Ripgrep.search({ ...source, pattern: "八点", limit: 2 })
if (result.total !== 1) throw new Error("请确认需要修改的位置")
const { start, end, match } = result.matches[0]
const edit = { start, end, expect: match, replace: "九点" }
return (await api.Ripgrep.replace({ ...source, edits: [edit] })).value
```

- 原文和二进制输入返回新值。文本范围按 UTF-16 代码单元计，二进制范围按字节计。范围左闭右开，同批编辑相对原始输入定位且不能重叠。按 `find` 替换时默认要求唯一匹配，确需全部替换才指定 `all:true`。
- 对资源写入前核对权限，保留匹配位置和返回的 `version`，先传 `dryRun:true` 检查变更数。发生冲突后重新读取。目录搜索用 `include` 和 `exclude` 缩小范围，分页时把 `nextOffset` 用作下一次的 `offset`。跨文件写入按单文件提交。
- 搜索 `.library` 时传 `stores` 和 `pointers` 限定可见字符串字段。替换时把匹配的 `store`、`key`、`pointer`、版本和范围带入编辑，目录结果还需对应的文件路径。对象增删、主键和索引操作使用 Library 事务。禁止直接替换 SQLite 文件字节。

### 选择读取方式

插件可用 `api.Text.read` 和 `api.Assets.read` 读取小文件。Agent 可用 Ripgrep 定位片段，复制文件用 `const input = await api.Assets.open(source)`，在 `try` 中执行 `await api.Assets.write(target, input.body)`，并在 `finally` 中执行 `await input.close()`。数据库记录使用 `api.Library.openDB`。


Asset URL 为 `minirp://assets/<packageName>/<id>`。清单中每项填写 `id`、`type`、`mimeType` 和可选的 `accessibility`。

- `type: "file"` 填写 ZIP 内 `path`。宿主按已验签的条目读取，不将 URL 当成文件路径。路径只用 ASCII 字母、数字、点、连字符、下划线和目录分隔符 `/`，每一段均有内容。
- `type: "dynamic"` 填写本包 Actions `handler` URL。处理器收到 `asset.requested`，字段为 `url`、`request`（读取参数）、`sender`（调用包名或宿主的 `null`），以及附件预览请求的 `attachment`。返回 `Uint8Array`、`ReadableStream<Uint8Array>` 或相应 Promise。
- `private` 为默认，仅资源所有者插件和宿主可访问。 `protected` 允许同一可信组内的包访问。两个包的有效 groupId 和经过校验的 X.509 证书指纹都必须相同。 `public` 可被其他插件读取。相同包名、证书主题或相同公钥都不能代替同一证书指纹校验。

### 监听 Asset 变更

在 Asset 声明中设置 `listenable: true`，并将 `changeEvent` 指向本包的事件源 URL。只供包内使用的事件可在 `actions.events` 中声明，跨插件事件必须由 Skill 的服务声明。每个 Asset 使用独立的变更事件源。监听方在 `actions.subscriptions` 将该 URL 绑定到本包 Skill 的 Action。所有者也可以用同样的方式订阅。以下片段使用 `index.ts` 中 `Notes` 接口的 `refresh` 方法，并由本包的 Skill 导出 `minirp://actions/com.example.notes/notes`。

```json
{
  "actions": {
    "events": ["notes-changed"],
    "services": { "notes": { "source": "index.ts", "interface": "Notes" } },
    "subscriptions": {
      "minirp://hooks/com.example.notes/notes-changed": {
        "service": "minirp://actions/com.example.notes/notes",
        "method": "refresh"
      }
    }
  },
  "assets": [{
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": "minirp://hooks/com.example.notes/notes-changed"
  }]
}
```

宿主在可写 Asset 的新版本提交成功后投递 `asset.changed`。动态 Asset 的所有者可以在更新数据后调用 `await api.Assets.notifyChanged(api.Assets.url("summary"))`。只有声明的动态 Asset 可手动通知。该事件源由宿主生成事件。

监听 Action 的对象参数包含 `name`、`url`、`source`、`sender`、`assets.asset` 及 `reason`。写入的原因是 `write`，并带可选的 `size`。动态通知的原因是 `invalidate`。事件携带资源 URL，读取时会取得对应预设的当前内容。宿主使用变更发生时的预设和语言投递，只允许该预设中获准读取 Asset 的订阅方接收。通知使用有界事件队列，队列满时跳过该订阅方。`notifyChanged` 返回成功入队的订阅方数量。

### 发布并读取一份动态文本

把示例里的 `com.example.notes` 换成清单里的 `packageName`。在 `actions.handlers` 声明 `"summary": "summary"`，再添加这项 `assets` 声明。

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/com.example.notes/summary"}
```

在入口登记处理器。宿主将 `api` 作为处理器的第二个参数传入。辅助模块可把 `api` 作为参数接收。

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.Text.encode("Ready");
    },
};
```

发布后，负责该项目的 PluginAgent 激活 `assets`，用 `api.Ripgrep.search` 打开 `minirp://assets/com.example.notes/summary` 并匹配 `Ready`。读取会执行当前预设中已安装的资源处理器。项目自检入口只开放本项目已安装的公开资源。

| API | 参数与结果 |
| --- | --- |
| `api.Assets.url(id)` | 同步生成本包资源的 URL。ID 语法无效时抛错。 |
| `api.Assets.open(url, options?)` | 返回 `{mimeType, length, body}`。长度未知为 `null`，`body` 为 WHATWG 可读字节流。支持默认 reader、BYOB reader、异步迭代和取消。调用方负责消费、释放或取消。 |
| `api.Assets.read(url, options?)` | 返回 `{mimeType, bytes:Uint8Array}`。适合小资源，最多读 8 MiB。更大资源用 `open`。 |

智能体可把已获授权的 Asset URL 传给技能工具。对于这种调用，`api.Assets.open` 和 `api.Assets.read` 可打开本次参数中传入的资源，包括工作区附件和来自其他工具的资源。宿主在打开时复查原始授权。智能体工具传递方式见 [技能文档](skills-settings.md)。

智能体可在 Markdown 回答里链接到已获授权的 Asset，点击后打开系统保存窗口。OpenUI 的 `Link` 和 `@OpenUrl` 支持相同的下载方式，`Image` 可以加载 PNG、JPEG、GIF、WebP、AVIF 等栅格图片。读取范围限定在对应的回复或卡片。会话自建文件和已分享的文件版本随 Room 或存档导出。

`search` 和 `search-full` 为抓取页和搜索条目提供私有 Asset URL。页正文是 Markdown，条目是 JSON。缓存保存在 Research cache 库中，分支按快照解析对应版本。暂存候选只在研究轮次可用，缓存后的资源随 Room 或预设存档导出。宿主按内容哈希保存正文，并在导入时校验。

## 知识库

签名插件可以通过 `libraries` 声明知识库。每个库的 `asset` 是同一清单中已声明的公开索引 Asset ID。`title` 是库名称，`entries` 为每份资料填写公开的 `asset`、`title` 和可选的 `description`。索引和资料的 URL 都是普通的 Asset URL。

每个库的 `access.read` 和 `access.write` 各自接受 Agent 角色列表。用 `"*"` 代表所有角色，空列表代表无权访问。省略 `read` 时允许所有角色读取，省略 `write` 时为只读。编辑需要同时具备读权限和写权限，目标 Asset 也要声明 `"writable": true`。插件启用状态和预设作用域约束查找、读取和编辑。

```json
{
  "asset": "setting-index",
  "title": "设定资料",
  "access": { "read": ["chat", "env", "preset", "search"], "write": ["env", "preset"] },
  "entries": [{ "asset": "harbor-rules", "title": "港口规则" }]
}
```

Agent 激活 `library` 后，用 `const db = await api.Library.openDB(await api.Storage.getLibrary("catalog"))` 打开目录。用 `await db.getAll("entries", undefined, 5)` 查看前五条记录的 `title`、`asset_url` 和 `writable`，在 `finally` 中关闭数据库，再通过条目的 Asset URL 读取或搜索正文。对有写权限的条目可使用 `api.Ripgrep.replace` 编辑；插件的条目目录由签名清单定义，正文编辑保存在当前预设下。

Research cache 沿用搜索会话原有的 Room 或预设范围。Agent 用 `await api.Library.openDB(await api.Storage.getLibrary("research"))` 打开缓存。`queries` 按搜索词存储结果，`pages` 按 URL 存储网页。

使用 `api.Communications.sendMessage` 发送后续指令，`to` 填子代理 ID。群像中用已激活的 `api.EnsembleChats.chatSend` 发布聊天消息。二者的 `attachments` 接受已授权的 Asset URL 数组，附件向接收方授予读取权。

## 预设聊天背景

在预设所属的签名插件中声明图片、GIF 或短视频 Asset。插件清单的 `presetId` 必须与预设 UUID 一致，插件作用域也须覆盖该预设。预设智能体使用 `preset-editing` 中的 `catalog.library` 查找资源，再用 `appearance.background_url` 配置背景。常用格式包括 PNG、JPEG、WebP、GIF、MP4 和 WebM。视频按静音循环播放。

预设保存在 `appearance` 中。`background_url` 是已声明的 Asset URL，`background_blur` 默认开启，`theme_color` 可用 `#RRGGBB` 覆盖从背景提取的主题色。动图和视频使用预览帧取色，播放时主题色保持稳定。`background_url` 或 `theme_color` 传空字符串可清除对应设置。Android 12 及以上支持背景模糊。聊天页还会按浅色或深色模式调整背景明暗。背景资源也会随其所属插件一起导出。

**HEIF → JPEG** 仅适用于新建、只含背景的草稿。激活 FFmpeg、plugin-dev、library、assets，用附件的真实 AssetURL 替换占位符。先调试，获授权后再发布，核对预设目录里的安装地址。

```js
async function installBackgroundFile(src) {
  const fs = api.ContainerFS
  const root = await api.Storage.getContainer("pluginDraft")
  const file = await fs.getFile(root, "postcard.jpg", {create:true, mime:"image/jpeg"})
  const dst = await fs.open(file, ["read","write"])
  try {
    const r = await api.FFmpeg.run({readAssets:[src], assetUrl:dst,
      args:["-nostdin","-y","-v","error","-i",src,"-frames:v","1","-c:v","mjpeg","-q:v","2","-f","image2pipe","pipe:1"]})
    if (r.exitCode !== 0) throw new Error(r.stderr)
  } finally { await fs.close(dst) }
  const url = await fs.open(await fs.getFile(root,"manifest.library"), ["read","write"])
  try {
    const db = await api.Library.openDB(url)
    try {
      const m = await db.get("manifest","root")
      const asset = {id:"postcard",type:"file",path:"postcard.jpg",mimeType:"image/jpeg",accessibility:"public"}
      m.assets = [...(m.assets || []).filter(a => a.id !== asset.id), asset]
      await db.put("manifest",m,"root")
      return "minirp://assets/" + m.packageName + "/" + asset.id
    } finally { await db.close() }
  } finally { await fs.close(url) }
}
return await installBackgroundFile("REPLACE_WITH_ATTACHMENT_ASSET_URL")
```

同一背景可在主 Asset 上加 `backgroundVariants`，用 `square`、`landscape` 和 `portrait` 指向同一插件内的 Asset ID。三个画幅可按需填写。应用根据可用显示区域切换画幅，宽高相近时选方形。匹配项缺失时使用主 Asset。`catalog.library` 在主 Asset 下的 `variants` 字段中列出画幅 URL。`background_url` 始终保存主 Asset URL，引用的画幅文件随插件一起打包。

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

## 查看和转换资源

- `api.Assets.describe(url)` 返回已授权资源的 MIME 类型、来源、名称和已知大小。
- `await api.Text.encode(text, {encoding?})` 返回 `Uint8Array`，`await api.Text.decode(bytes, {encoding?})` 返回字符串。使用 `.trim()` 等字符串方法前先等待 Promise。支持 UTF-8、UTF-16LE、UTF-16BE，每次最多 64 KiB，非法字符序列会报错。`await api.Text.read(url, {encoding?, offset?, length?})` 分页读取文本，优先使用附件处理器提取的文本，文件读取可按字节顺序标记选择编码。
- `api.FFmpeg.run(command)` 用于转码、裁剪和合成，`api.FFprobe.run(command)` 用于读取媒体属性。两者与 Agent 共用宿主程序，不需要启动 Linux 工作区。输入和输出文件必须使用获授权的 AssetURL，输出格式用 `-f` 指定。
- `api.Curl.run(command)` 需要 `http` 权限，单次仅允许一个清单 `network` 已声明的 HTTP(S) 来源。不允许自动重定向、替换 Host、代理、任意本机路径或额外配置文件。凭据请求使用 Secrets API。
- 这三个方法都接受 `{args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?}`。参数数组不含程序名。将文件 URL 原样放入参数并在对应读写数组中列出。`assetUrl` 指定标准输出的写入目标。返回值含 `exitCode`、`writtenAssets` 和标准输出字节数 `bytes`，也可能包含 `stderr`、`timedOut` 和 `assetUrl`。用 Assets API 读取临时输出，在本次调用结束前保存需要的内容。小于等于 12 KiB 的非空 ffprobe 输出同时放入 `output`。
- 例如 `await api.FFprobe.run({args:["-v","error","-show_format","-of","json",url],readAssets:[url]})`，或 `await api.Curl.run({args:["--fail","https://example.org/data"]})`。
- `api.Pdf.metadata(url)` 查询页数等文档信息。`api.Pdf.renderPage(url, {page?})` 将单页渲染为 PNG，页号从 1 开始。`api.Pdf.createPage(imageUrl)` 从一张图片生成单页 PDF。

宿主跨语言每次最多传 64 KiB 原始字节，保留 TypedArray 的视图范围。动态生成最多 128 MiB，`options` 序列化大小最多 8 KiB，每个调用最多打开 16 条流，Asset 嵌套最多 8 层。句柄打开 5 分钟后会自动关闭并释放名额，包括一直没有读取的句柄。资源所属插件更新或卸载时，宿主会撤销由应用打开的旧句柄。
## HTTP、Picker 和附件

| API | 权限 | 参数与结果 |
| --- | --- | --- |
| `api.Curl.run` | `http` | 每次请求仅限一个已声明的 HTTP(S) 来源。凭据请使用 Secrets API。 |
| `api.Picker.media` | `picker` | `{type?}`，类型 `image`、`video` 或 `both`。Android 使用系统 Photo Picker。 |
| `api.Picker.file` | `picker` | `{mimeTypes?}`，支持具体 MIME 或通配类型。Android 使用系统文档选择器，桌面交互模式使用文件选择器。 |
| `api.Attachments.open` | 当前调用的文件授权 | `{id}` → 和 `api.Assets.open` 相同的流结构。用户选择或附件处理事件授权的文件才能打开。附件流的 MIME 元数据以 picker 或附件事件给出的类型为准。 |

Picker 返回 `{files:[{id,name,mime}]}`。用户取消时 `files` 为空。文件 ID 是宿主引用，只能在拿到相应授权的调用里打开。

附件类型声明 `{id,name,mimeTypes,handler,thumbnail?}`。处理器从 `event.attachment` 得到文件，返回 `{text}` 给模型，最多 64000 字符。转换附件在模型请求中以文本表示，原文件随对话保存。 `thumbnail` 是私有图像 Asset ID，MIME 必须为 PNG、JPEG 或 WebP。宿主给动态资源绑定附件引用，在 UI 需要时按 Asset URL 拉取并独立显示。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/actions-assets.md) · [English](../i18n/en/plugins/actions-assets.md) · [日本語](../i18n/ja/plugins/actions-assets.md) · [한국어](../i18n/ko/plugins/actions-assets.md) · [Español](../i18n/es/plugins/actions-assets.md) · [Français](../i18n/fr/plugins/actions-assets.md) · [Deutsch](../i18n/de/plugins/actions-assets.md)
<!-- /doc-languages -->
