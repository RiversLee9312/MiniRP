# 技能与设置

## Skills

### 找到并调用 Skill

在 Agent 的 `exec` 中，先看本次调用可用的能力。只返回需要的字段，避免把所有文档地址和说明都送入模型上下文。

```js
return (await api.Skills.list()).map(({url, active}) => ({url, active}))
```

- 用 `await api.Skills.listActive()` 查看已激活项。可见但未激活的 Skill 只提供摘要。
- 缺少激活时，单独调用模型工具 `activateSkill`，把上面返回的 `url` 原样放入 `names` 数组。下一次模型请求再用 `exec`。第三方 Skill 的标识含包名和 Skill 名，如 `minirp://skills/example.reports/Reports`。
- 插件在自己的服务方法中使用宿主传入的 `api`。通过 `await api.Skills.list()` 获取授权列表，再用条目的 `url` 调用 `await api.Skills.open(url)`。插件没有激活步骤。宿主在实际调用时复核权限。两端都可用 `inspect(url)` 查询只读成员记录。Action 包含参数和返回类型，Hook 包含状态类型和地址。实际读值时，从已绑定的服务 Stub 上取得只读字段，再调用 `current()`、`next()` 或 Flow 适配器。共用文档库时，宿主只提供当前调用方有权读取的成员记录。
- Harness 和内置插件也必须通过所属 Skill 注册并绑定公开 Action 和 Hook。发现、文档、绑定、派发和订阅使用同一份已注册的契约。宿主快捷入口只能指向同一个绑定，禁止用内部地址、手写派发或额外授权绕过它。参见[基础概念](foundations.md#在插件里发现并使用)。

名称唯一的直接属性（例如 `api.Ripgrep`）与 `await api.Skills.open("Ripgrep")` 或通过 SkillURL 打开时指向同一个 Stub。对于具有服务的 Skill，`api.Actions.stub(service)` 也返回该 Stub。短名称重复时使用完整 SkillURL。

反射记录的 `kind` 说明成员的实际调用形式。普通 RPC Action 返回 Promise，流式 Action 返回 AsyncIterable，声明为 StateFlow 或 SharedFlow 的成员遵循对应 Flow 契约。标准 Action 也可以返回 Flow：结果类型记录 `format: "action-flow"` 和 `resultFlow`，脚本得到绑定当前执行的 StateFlow 或 SharedFlow，不能把普通 AsyncIterable 当作 Flow。标准 Action 也可使用统一 Task 契约：`Task<Controller>` 或 `ValueTask<Controller, State>`；所有任务提供 `task.controller.cancel()`，只有带状态的任务提供 `task.watch()` 和 `task.readHistory({cursor?,limit?})`。`kind` 是开放的已注册任务类型。公开的 Outbox 操作只有 `api.Outbox.listTasks()` 和 `api.Outbox.getTask({id})`；`listTasks()` 返回完整 `Task[]`（含扩展注册任务），`getTask({id})` 返回同一引用的完整可调用 Task，但不内嵌状态或历史数组。历史 `items` 与 `SharedFlow` 公开同一 State 类型。泛型 State 为 `ShellOutput`、`ExecOutput` 和 `SubagentOutput`。`Workspace.startShell()` 返回 `ValueTask<ShellController,ShellOutput>`，不再公开 `StateFlow`；旧 `Communications.outboxStatus`/`cancelCall` 和 `Subagents` 的 `watchRun`/`cancelRun` 不再公开。`Actions.stub` 等纯本地 SDK 辅助方法是同步成员。SDK 将依赖角色、激活状态、提供商或权限的能力声明为可选项，使用前通过 `Skills.open`、`Skills.inspect` 或成员存在检查确认。

### 导出与说明

<a id="skill-description"></a>

默认启用的 Skill 从第一次模型请求起就会把 `description` 放进系统提示。

`description` 用一句话说明何时使用。需要补充时，用短项目符号写清以下内容。

- 核心调用路径，点明第一个 Action 和下一步。
- 最容易误解的行为，例如受理回执与实际完成的区别。
- 会影响操作的关键约束，例如作用域、副作用或权限。可在 `important` 中强调必须记住的事项。

把公开文档 Library 的 AssetURL 填在 `documentation`，宿主会随已启用 Skill 提供入口。在 `actions/<方法名>`、`hooks/<字段名>` 和 `properties/<属性名>` 仓库中说明各 Action、Hook 和本地属性，提供 `description`、可选 `usage` 和示例 `examples`，并在 `documentation/root` 提供使用说明。成员说明写在 TypeScript JSDoc 中。发布时宿主从 TypeScript 服务补齐契约字段，并拒绝缺失、多余或与契约不符的记录。

```json
{
  "name": "Reports",
  "description": "Record a shift handoff.\n- Submit it with report.\n- Read ready for the saved status. It starts empty.",
  "important": "Keep credentials out of reports.",
  "access": {"agents":["chat"]},
  "service": { "type": "action", "href": "minirp://actions/example.reports/reports" },
  "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" }
}
```

ChatAgent 先调用 `activateSkill`，参数为 `{"names":[{"type":"skill","href":"minirp://skills/example.reports/Reports"}]}`。下一次 `exec` 只读取需要的方法签名。

```js
const reportSkill = { type: "skill", href: "minirp://skills/example.reports/Reports" }
const {documentation: url} = await api.Skills.inspect(reportSkill)
await using db = await api.Library.read(url)
return await db.get("actions", "report")
```


确认签名后，在同一会话的下一次 `exec` 中可复用 `reportSkill`，例如 `return await (await api.Skills.open(reportSkill)).report({line:"已交班"})`。若重启了代码环境，先重新查询。需要检查服务实现时，见[开发示例](getting-started.md)和 [SDK 类型](../../sdk/javascript/index.d.ts)。

## 工具轨迹展示

可给 `skills[].display.report` 增加 `presentation`，在 Android 和 WebUI 的工具轨迹中显示只读 OpenUI 卡片。`arguments` 和 `result` 分别指定参数和结果卡片，可以只填一项。它们的值是同一份签名清单顶层 `cards` 中的 `id`，可以与用于普通回复的卡片分别声明。用于轨迹展示的卡片省略 `state` 字段。

例如，`report` 工具声明 `"presentation": {"arguments":"report-input", "result":"report-output"}`。在同一清单中声明对应卡片。

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` 是工具轨迹中的本次参数或结果。JSON 解析后按对象、数组、数字、布尔值、字符串或 `null` 传入。返回普通文本的工具收到字符串。示例的参数包含 `line`，结果包含 `value.line`。
- `$tool` 是宿主提供的完整工具名，例如 `report`。`$phase` 是 `arguments` 或 `result`。
- `$title` 是按当前语言解析后的卡片标题，可在程序中直接显示。`$locale` 是本次展示请求的语言标签，未提供时为空字符串。
- 在卡片声明中提供 `labels` 后，通过 `$labels.<key>` 读取翻译后的字段标题和提示。普通回复卡片使用同一份[卡片本地化契约](state.md#卡片本地化)。
- 轨迹组件包括 `Badge`、`Card`、`Chart`、`Col`、`Divider`、`Row`、`Table`、`Text`、`Title` 和 `ToolFacts`。只读页面禁用动作交互，内容安全策略阻止网络、图片和 Asset 加载以及 Worker。可以使用纯表达式计算显示值。把参数和结果作为卡片数据传入，保持签名卡片的 OpenUI 程序固定。
- 模型收到原有的工具定义和返回值。工具轨迹保留参数和结果的原始文本供复制。未声明展示、卡片不可用、渲染失败、工具返回错误或数据超出展示限制时，宿主显示原有文本或 JSON。

测试时从真实聊天调用工具。展开轨迹并分别检查参数、结果和原始数据复制。再触发一次错误，或构造一次无法渲染的卡片，确认原始文本仍可读、可复制。用窄窗口或手机复查较长的字段。完整清单见 [航站状态示例](../../examples/room-status/plugin/manifest.jsonl)。

`ToolFacts(rows, status, note, more, less)` 用于只读轨迹。提供最多 18 个 `{label, value, mono?}` 形式的字段。标题和取值使用纯文本字符串，`mono` 可将取值设为等宽字体。文本可选择，长字段可单独展开。`status` 和 `note` 为空时隐藏，`more` 和 `less` 是展开与收起的文案。可以使用卡片的 `$labels` 为这些文字提供译文。

## 设置

[`api.Storage.getContainer("plugin")` → `settings.library` → `settings`](state.md) · `settings.changed`

### Secrets API

在插件详情页配置凭据 ID、受信任的 HTTPS 资源地址及 HTTP 方法。插件必须声明 secrets、http 和全部目标源。宿主按包名和签名隔离凭据。插件不能读取、设置密钥或选择新的目标地址。仅授权可信的服务，请勿使用会回显请求头的地址。

```ts
const id = "reports"
const status = await api.Secrets.status({ id })
if (status.authorized) {
  const { status, body } = await api.Secrets.request({ id })
}
```

[OAuth 2.0 Device Authorization Grant](https://www.rfc-editor.org/rfc/rfc8628) · `api.Secrets.authorize({id})` → `{ verificationUri, userCode, interval, expiresIn }` → `await api.Secrets.waitForAuthorization({id})` → `{ authorized: true }` · `api.Secrets.poll({id})` → `{ authorized, interval? }` · [`api.Secrets.refresh({id})`](https://www.rfc-editor.org/rfc/rfc6749#section-6) · [`api.Secrets.revoke({id})`](https://www.rfc-editor.org/rfc/rfc7009)

Base 的搜索和网页抓取设置使用同一存储，以服务名作为密钥 ID。Windows 使用当前用户的 DPAPI，Android 使用 Android Keystore，Linux 使用用户私有配置目录中的密钥加密。

Android 和桌面使用 HarnessCore 内置的同一份 `minirp.base` 设置声明。分组、页序、抓取选项和开源许可由该声明提供。模型、提供商及平台专属设置通过声明中的链接打开相应宿主编辑器。

| 节点 `type` | 字段与行为 |
| --- | --- |
| `group` | 用 `items` 声明同一标题下的子节点。 |
| `page` | 用 `items` 声明可独立打开的子页面。 |
| `boolean` | `default` 为布尔值，显示开关。 |
| `choice` | `options:[{value,title}]`，1–20 项。`default` 可指定默认选项值。 |
| `text` | `default` 为字符串，`multiline:true` 启用多行，最大 16000 字符。 |
| `link` | `url: {handler:"open-report"}` 绑定本包在 `actions.handlers` 中登记的处理器。点击时客户端提交插件 ID 和设置 `key`，由宿主验证权限后执行回调。 |
| `markdown` | `content` 指向 MIME 为 `text/markdown` 的 Asset ID，也可用 `markdown` 填写内联文本。Android 页面加载上限 256 KiB。 |
| `openui` | `assetUrl` 使用 AssetURL 对象，指向本包声明的 `text/plain` Asset。宿主读取静态或动态资源，并在列表原位渲染 OpenUI。 |

第三方设置的回调绑定留在包内，客户端只收到交互所需的标识。内置设置链接由宿主投影为 HookURL。打包迁移可以识别旧版字符串 `icon`、`assetUrl` 和旧链接，并在新签名清单写入当前格式。

节点使用全包唯一的 `key`，除 Markdown 外均填 `title`。通过 [清单本地化](runtime.md#本地化) 翻译标题、描述、内联 Markdown 和选项标题。现有 `titles` 语言映射继续可用。每组最多 50 项，嵌套最多 5 层。宿主内部设置绑定仅开放给内置插件。

Android 可用可选字段 `icon` 显示设置图标，例如 `"icon": {"type":"asset", "href":"minirp://assets/example.minichat.roomstatus/settings-icon"}`。URL 指向本包 `Assets` 声明的 PNG、JPEG 或 WebP 资源，允许使用私有 Asset。静态文件与动态 Asset 都通过宿主的 Asset 流和预设作用域校验，Android 最多读取 256 KiB。

OpenUI 设置项沿用 Asset 的预设作用域和可见性。宿主向卡片提供字符串状态 `$appPlatform` 和 `$appVersion`，用于展示应用平台和版本。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/skills-settings.md) · [English](../i18n/en/plugins/skills-settings.md) · [日本語](../i18n/ja/plugins/skills-settings.md) · [한국어](../i18n/ko/plugins/skills-settings.md) · [Español](../i18n/es/plugins/skills-settings.md) · [Français](../i18n/fr/plugins/skills-settings.md) · [Deutsch](../i18n/de/plugins/skills-settings.md)
<!-- /doc-languages -->
