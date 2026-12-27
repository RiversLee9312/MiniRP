# 插件与 Skill

只允许用标准 Skill 公开能力。Skill 名用 PascalCase，Action、Hook 和参数用 camelCase。与 Skills 的能力有关的任何疑问，都用 `api.Skills.list()` 查找、激活后用 `inspect(url)` 查看当前契约，并按实际签名用 `open(url)` 调用。Agent 将列表返回的 SkillURL 交给模型工具 `activateSkill`。插件按授权直接发现和使用。Assets 在获准的 Agent 中默认激活。

## 从一次调用开始

插件在开发时使用 TypeScript，发布时编译为 JavaScript。Agent 在 Code Mode 中用 PsychoScript 调用已激活的 Skill。两种调用方使用同一份服务契约。

对外能力只允许通过标准 Skill 声明。Skill 名用 PascalCase，Action、Hook 和参数用 camelCase。把详细签名和示例放在文档 Library，依照 `Skills.inspect` 返回的当前契约调用。

## Ripgrep：搜索与编辑

搜索模式和 `find` 的长度为 1 到 1,048,576 个单位：文本按 UTF-16 代码单元，二进制按字节。

使用 `await api.Ripgrep.search(options)` 和 `await api.Ripgrep.replace(options)`。选项必须且只能包含 `string`、`blob`、`asset` 或 `path` 中的一个来源。前两者在本地内存处理，后两者经宿主检查权限后处理。`blob` 接受 `Blob`、`Uint8Array` 或 `ArrayBuffer`；返回 Blob 时保留 MIME 类型。

处理大型普通文件时，先用字面量搜索，再把返回的 `start`、`end` 和 `version` 传给替换操作。ContainerFS 流式处理纯范围编辑，核对原文件版本后才发布。正则搜索和 `find` 替换仍需在内存中处理，普通文件输入上限为 128 MiB。对 `.library` 使用记录键和 JSON Pointer，损坏的库不能按文本编辑。

搜索接受 `pattern`，可选 `regex`、`caseSensitive`、`before`、`after`、`limit`、`offset` 和 `mode`（`matches`、`files`、`count`）。结果包含 `matches`、`total` 和可选 `nextOffset`。每条匹配的 `start`、`end` 是半开区间；文本按 UTF-16 代码单元，二进制按字节计算，可直接用于区间编辑。匹配还包含 `line`、`column` 和捕获组。宿主来源支持 `include`、`exclude`、`stores`、`pointers` 与 `version`；具体作用域及权限由宿主检查。

替换的 `edits` 可以使用 `{start, end, replace?, expect?}`，其中相等的起止位置表示插入，省略 `replace` 表示删除；`expect` 必须与原始区间一致。也可以使用 `{find, replace?, all?}` 精确匹配，默认必须恰好出现一次，`all: true` 替换所有匹配。正则编辑使用 `{find, regex: true, replace, all?}`，替换值支持 `$&`、`$1`、`$<name>` 和 `$$`。所有编辑针对原始输入，匹配缺失、越界、重叠或同位置冲突时整批失败。`dryRun: true` 只验证并报告变更数，不返回修改后的内存值。

目录替换会先对所有目标执行预检，再逐文件原子提交；它不是跨文件事务。提交期间若并发变更或中断，先前文件可能已经提交，错误会指出失败的 PathURL。`mode: "files"` 返回分页的 `files`（路径和匹配数）及 `fileCount`。

宿主的文本字面量搜索以流式处理文件，支持大小写、上下文和分页；极长的上下文行仍需在内存中保留。正则搜索和替换仍受单次资源大小限制。正则使用 JavaScript 风格语法；宿主与本地运行时对某些边缘表达式仍可能有差异。

```ts
const found = await api.Ripgrep.search({string: "alpha beta", pattern: "beta"})
const changed = await api.Ripgrep.replace({string: "alpha beta", edits: [
  {start: found.matches[0].start, end: found.matches[0].end, expect: "beta", replace: "second"},
]})
```

每项公开能力都由 Skill 导出。插件可以注册内部处理函数和事件源。其他插件只有通过导出它们的 Skill 的访问检查后，才能调用或订阅。知道 URL 本身不会获得权限。

## 声明一个仅供插件调用的 Skill

在 `manifest.library` 中编辑 `manifest` 仓库的 `root` 记录。下面的片段省略了插件身份和入口。示例包名为 `example.reports`。

```json
{
  "actions": {
    "services": { "reports": { "source": "index.ts", "interface": "Reports" } }
  },
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{
    "name": "Reports",
    "description": "保存和刷新报告。",
    "important": "请勿把凭据写入报告。",
    "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" },
    "access": { "plugins": ["protected"] },
    "service": { "type": "action", "href": "minirp://actions/example.reports/reports" }
  }]
}
```

每个公开服务只归属一个 Skill。仅提供事件时，服务接口只需声明只读的事件字段。服务的访问规则由 Skill 的 `access` 统一指定。文档 Library 是公开资源，请勿写入私密内容。

## 从旧版迁移

旧的 `skills[].exports`、`skills[].tools`、`agents` 和 `instructions` 无法发布。把业务操作改为 TypeScript 服务方法，把角色移到 `access.agents`，把操作步骤和参数说明写入文档 Library。方法直接按名称调用，如 `(await api.Skills.open({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })).report({line:"已交班"})`。方法名只在当前 Skill 内解析。

升级已安装的签名包时，保留原有短 ID、包名和签名证书。旧包在升级前保持停用。升级后，`api.Storage.getContainer("plugin", scope)` 首次访问曾使用旧 `db` API 的作用域时，会迁移该作用域的数据。通过 `api.ContainerFS` 打开 `data.library`，用 `api.Library` 的 `entries` 仓库按原键读取和更新。迁移记录包含 `content`、`revision` 和 `updatedAt`。宿主验证迁移结果后切换，保留旧数据库供回退。`session`、`chat`、`room` 和 `preset` 由当前调用上下文确定。现有 `state.library` 仍可同时打开。

返回授权资源时，在 `assetResults` 中列出返回 AssetURL 或 AssetURL 数组的方法名。宿主验证实际返回的资源，并且只在当前调用中开放传入的资源。返回仍打开的插件存储文件时，句柄须同时具有 `read` 和 `ownership`。宿主在调用结束前将其内容复制为当前 Agent 可读的只读快照，保留七天。Media 或 Network 生成的临时输出也可这样返回。工作容器和宿主管理的文件不能这样转授。

展示卡片时，`display` 以方法名为键，允许配置本地化标题和引用只读卡片的 `presentation`。`assetResults` 和 `display` 都必须引用服务契约中已有的方法。原有 `stateEntries`、`cards` 继续限制状态投影和卡片范围。

## 选择可访问者

- `access.plugins` 支持 `private`、`protected`、`public` 和指定的 `{packageName, signer}`。签名指纹为 64 位十六进制 SHA-256。旧清单的 `*` 表示公开。兼容策略 `same-signer` 仅在双方都未指定组时沿用旧的证书匹配规则，任何一方指定组后还须同组。
- `access.visibility` 对声明的角色和插件再施加一层限制。`private` 仅限自身，`protected` 要求同一可信组，`public` 仍要求满足角色或插件授权、预设作用域及资源权限。
- 插件 `groupId` 采用反向域名格式，缺省为包名。宿主校验证书指纹，拒绝异签同组。预设可以声明同格式的 `groupId`，其信任范围仅限该预设。缺省按预设 UUID 隔离。复制到新预设或与插件重名都不会获得原组权限。宿主保留 `base`。
- 服务方法接收 `(input, api)`。通过 `api.Harness.selfUUID` 和 `callerUUID` 区分当前主体和直接调用方，通过 `execution` 和 `callerExecution` 区分两次执行。用 `await api.Harness.getCaller()` 或 `await api.Harness.getExecution(id)` 查询本次与直接上游的信息。嵌套调用不会继承更上游的权限。不要把 UUID 当作凭据。
- `access.agents` 列出 Agent 角色。没有该字段时，Agent 看不到这个 Skill。只有已激活且角色匹配的 Agent 可以使用它。
- 两组可组合。运行时还会检查签名、安装状态和预设作用域。传递 AssetURL 时仍需满足资产本身的访问规则。

## 在插件里发现并使用

服务将 Action 声明为返回 Promise 的方法，将数据流声明为只读字段。从 SDK 显式导入 `HookField`，它只有 `current()` 和 `next()` 两个方法。SDK 的 Flow 适配器提供标准异步迭代协议。

这套契约也约束 Harness 自己。宿主、内置插件和外部插件的公开 Action 与 Hook 都由所属 Skill 注册。C# 用 `[Skill]`、`[Action]` 和只读 `[Hook] SkillHook<T>` 声明。发现、绑定、调用、读取和订阅都通过同一份已注册契约复核当前调用方权限。即使是 Harness 代码，也禁止通过内部 URL、硬编码派发、直接读取底层状态或额外权限入口绕过 Skill。宿主的快捷属性须返回同一个已授权的服务 Stub。

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** 保存报告并返回保存结果。 */
    report(input: { line: string }): Promise<{ line: string }>
    /** 保存成功后发出最新一条报告。 */
    readonly ready: HookField<{ line: string }>
}
```

发布插件在 `globalThis.services.reports` 中实现 `report`。生产侧通过自己的服务地址获得只写的 `StateSource<T>`。每个字段只能 `emit`。它的 Promise 在宿主接收状态后完成，不等待消费者。

```ts
const service = {type:"action", href:"minirp://actions/example.reports/reports"} as const
const output = api.Hooks.source<Reports>(service)
await output.ready.emit({ line: "已交班" })
```

消费插件通过 `api.Actions.stub<Reports>(service)` 或 `await api.Skills.open<Reports>(skill.url)` 取得相同的 Stub。推荐用 `async` 和 `await` 处理 Action 的结果和错误。

从 Stub 上取 Hook 字段，例如 `reports.ready`。`current()`、`next()`、`stateFlow()` 和 `sharedFlow()` 都使用这个字段。`inspect()` 列出的 Hook URL 用于引用和订阅，读取状态须先绑定所属服务。异步任务在所属 Skill 的字段中发布状态，消费者用启动回执中的任务 ID 匹配对应条目。

```ts
const reports = api.Actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "已交班" })
const after = await update
```

`current()` 只查看当前值，首次发射前得到 `undefined`。`next()` 等待调用之后的新值。状态按预设、插件安装实例和字段隔离，仅保存在内存中。重载或重启后清空，需要持久化时由插件写入 Library。

## 选择消费方式

```ts
for await (const report of api.Hooks.stateFlow(reports.ready)) {
    if (report.line === "已交班") break
}
```

- `stateFlow(field)` 有 `current()`，首次迭代读取已有状态，后续合并相等的值。慢消费者只看到最新状态。
- `sharedFlow(field)` 从第一次请求下一项开始接收新值，保留重复值，不回放当前状态。每个迭代器独立缓冲 64 个值，保留原顺序和前缀；缓冲区已满后若又有新值，迭代完缓冲的前缀后会抛出 `FlowGapError`（`code: "flow_gap"`、`needsResync: true`、`skipped` 为被跳过的数量）并关闭该迭代器，不把缺口当作业务值 yield。`stateFlow` 仍只合并最新状态。
- 用 `break` 或迭代器的 `return()` 结束消费。插件调用或单次 `exec` 结束时，宿主释放所有剩余读取。不要依赖热流自行结束。

`current()` 查看最新状态，首次发射前返回 `undefined`。用 `next()` 等待新值、用 `api.Hooks.stateFlow(field)` 取得现有状态和合并后的更新，或用 `api.Hooks.sharedFlow(field)` 收集包含重复值的新事件。跨回合接收时，把受信 Flow 交给 `api.Communications.subscribeFlow({flow})`，保留 `id`，用 `unsubscribeFlow({id})` 取消。宿主会恢复同一会话的订阅，并在通知到达后请求唤醒。暂停和权限仍照常生效。

```ts
const reports = await api.Skills.open({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const flow = api.Hooks.sharedFlow(reports.ready)
const {id} = await api.Communications.subscribeFlow({flow})
return id
```

Room 或 Preset Library 的 `Library.watch` Shared 订阅遇到观察历史超出保留窗口、epoch 重置或历史不连续时，Inbox 会收到仅含定位信息的缺口通知：`kind: "gap"`、`needsResync: true`，`reason` 为 `"retention"`、`"epoch"` 或 `"discontinuity"`，不带业务负载，`flows` Library 中也没有该缺口的假值。宿主发出通知后会把该订阅的游标推进到当前修订；调用方重新读取当前 Library，再消费后续事件。Hook journal 的全局 `seq` 在不同来源之间跳号是正常现象，不会仅凭数字不连续误报缺口。

## 区分参数和返回值的变体

在一个方法签名里使用 2 至 32 个对象变体。每个变体要么有独占的必填字段，要么共用一个必填字段并为它指定不同的字面量。

```ts
type Source = { string: string } | { blob: Blob } | { asset: AssetURL } | { path: PathURL }
type Result = { kind: "ok", size: number } | { kind: "error", message: string }
interface Inspector {
  inspect(input: Source): Promise<Result>
}
```

插件和 Code Mode 使用同一份契约。缺少必填字段、混用分支或传入额外字段都会被拒绝。URL 只标明资源类型，不授予权限。二进制内容直接传 Blob、Uint8Array 或 ArrayBuffer。

## 静态订阅

在接收方的 `actions.subscriptions` 中将字段 URL 映射到本包声明的 Action。字段 URL 和契约从文档 Library 的 `hooks/<字段名>` 读取，本例为 `hooks/ready`。示例中的 `receive(input: {line: string}): Promise<void>` 属于接收方的 `archive` 服务，需要自己的 Skill、授权和文档。基础类型和数组用 `{value: T}` 作为 Action 参数。

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"service":{ "type": "action", "href": "minirp://actions/example.reader/archive" },"method":"receive"}
}]
```

运行时分别管理各插件的投递队列、超时和异常。发布静态 Hook 通知前会先为所有待投递的监听预留队列位置；任一队列已满时，发布在产生效果前失败，调用方可以据此重试，不会再出现通知已被接受却跳过某个静态订阅的情况。订阅不会给发布方增加 RPC 权限，也不会授予任何额外的 Asset 权限。

宿主生命周期事件也通过 `actions.subscriptions` 映射到本包返回 `Promise<void>` 的 Action。例如将 `minirp://hooks/minirp.app/chat-loaded` 对应到 `observe(input: {name: string})`。宿主根据当前预设作用域和权限选择可访问的字段，再按监听方法的参数投递。原 `hooks` 清单绑定继续供本地回调使用。一个事件同时存在两种绑定时，采用类型化的订阅。

## 按需读文档

文档 Library 使用四个仓库：`documentation/root` 提供非空用法说明，例如 `{"description":"保存并上报更新。","instructions":"调用前先读成员记录。"}`；`actions/<方法名>`、`hooks/<字段名>`（不带 `event:` 前缀）和 `properties/<属性名>` 分别保存 Action、Hook 和本地只读属性的说明与契约。作者补充 `description`、可选 `usage` 和字符串数组 `examples`；发布时打包器从编译后的 TypeScript 服务写入契约字段，并拒绝缺失、多余、改名或不一致的记录。v3 不读取旧的 `methods` 仓库。

```ts
await using doc = await api.Library.read(skill.documentation)
return await doc.get("actions", "report")
```

在 Agent 的 `exec` 中，`await api.Skills.list()` 列出当前可见的技能，`await api.Skills.listActive()` 只列出本次请求已激活的技能。用 `name` 作为精确标识，`active` 表示当前状态。Agent 调用 `api.Skills.open(name)` 前检查 `callable`，只有提供 RPC 服务的已激活技能才可打开。插件按自身授权发现服务，不需要激活。

需要启用技能时，把 `Skills.list()` 返回的 URL 传给模型工具 `activateSkill`，例如 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/Library"}]}`。结果包含标识、显示名、说明、文档 Library 的 AssetURL（`documentation`）及可选的提醒。下一次 `exec` 可以通过 `await api.Skills.inspect(url)` 再次获取引用。用 `await using doc = await api.Library.read(info.documentation)` 管理文档读取作用域：在 `documentation` 仓库读取 `root`，在 `actions`、`hooks` 和 `properties` 仓库按名称查询，读取结果只包含当前激活且获授权的成员。

参见[内置 Skill 索引](host-skills.md)、[文件与 Library](library.md)、[构建和验签](packaging.md)。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/foundations.md) · [English](../i18n/en/plugins/foundations.md) · [日本語](../i18n/ja/plugins/foundations.md) · [한국어](../i18n/ko/plugins/foundations.md) · [Español](../i18n/es/plugins/foundations.md) · [Français](../i18n/fr/plugins/foundations.md) · [Deutsch](../i18n/de/plugins/foundations.md)
<!-- /doc-languages -->
