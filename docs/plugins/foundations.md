# 插件与 Skill

只允许用标准 Skill 公开能力。Skill 名用 PascalCase，Action、Hook 和参数用 camelCase。与 Skills 的能力有关的任何疑问，都用 `api.Skills.list()` 查找、激活后用 `inspect(url)` 查看当前契约，并按实际签名用 `open(url)` 调用。Agent 将列表返回的 SkillURL 交给模型工具 `activateSkill`。插件按授权直接发现和使用。Assets 在获准的 Agent 中默认激活。

## 从一次调用开始

插件在开发时使用 TypeScript，发布时编译为 JavaScript。Agent 在 Code Mode 中用 PsychoScript 调用已激活的 Skill。两种调用方使用同一份 Skill 契约。

对外能力只允许通过标准 Skill 声明。Skill 名用 PascalCase，Action、Hook 和参数用 camelCase。把详细签名和示例放在文档 Library，依照 `Skills.inspect` 返回的当前契约调用。

## 公开名称

- 插件包名只使用 ASCII 小写字母、数字和点，长度为 1 至 150，首尾必须是字母或数字。可用 `example.reports2`、`7tools`、`example..reports`。宿主保留 `base`、`minirp`、`minichat` 及后两者的点分命名空间。
- Skill、类型声明、导入的类型及本地别名使用 PascalCase (`[A-Z][A-Za-z0-9]*`)，例如 `RoomReports` 和 `SavedLine2`。Action、Hook、方法、参数和字段使用 camelCase (`[a-z][A-Za-z0-9]*`)，例如 `readReport`、`onReport` 和 `roomId`。首字母之后只可使用 ASCII 字母和数字。`room_reports`、`Saved_Line` 和 `room-id` 都不符合规则。
- `api.Library` 中的 `Library` 是 Skill 名称。`Selector` 是类型和构造器名称。`constructor`、`[Symbol.asyncIterator]` 和 TypeScript 索引签名属于语言协议。
- 宿主仍可识别已签名的旧包名。要发布包含下划线的旧包，需要采用合规的新包名。包名是签名身份的一部分，请同步更新 URL 和依赖声明。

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

在 `manifest.library` 的 `manifest/root` 注册每个 Skill 的 AssetURL。以下片段使用包名 `example.reports`。

```json
{
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{"type": "asset", "href": "minirp://assets/example.reports/guide"}]
}
```

每个 Skill 独占一个本包公开、只读的 SQLite Library。六个仓库都要创建，空仓库也要保留。

| 仓库 | 键 | 内容 |
| --- | --- | --- |
| `metadata` | `root` | `name`、`version`、`title`、`summary`、`access`，按需加入 `important`、`stateEntries`、`guide` |
| `exportedTypes` | Type Identifier | 本 Skill 声明的 `alias`、`interface` 或 `class`，记录的 `id` 与键相同 |
| `importedTypes` | Type Identifier | 同包或 SDK 类型使用 `{id}`，第三方包类型使用 `{id, signer, version, digest}` |
| `actions` | 方法名 | `name`、`title`、`arguments`、`result`、`desc`、`example` 等 |
| `hooks` | 字段名 | `name`、事件值的 `type`、`summary` 和 `desc` |
| `cards` | 卡片 ID | `id`、`title`、`desc`、`showable`、`program`，按需绑定状态和标签 |

声明和引用命名类型时都使用 `package.Skill.Type`，例如 `example.reports.Reports.ShiftReport`。包名仅用小写 ASCII 字母、数字和点，首尾不可为点。Skill 名和类型名用 PascalCase，Action、Hook、方法、字段和参数名用 camelCase，均仅接受 ASCII 字母和数字。TypeScript 可以在源码内为完整引用起别名。可序列化的导入类型可以用于 Action 参数、结果及 Hook 值。字段类型和泛型默认值在定义它的 Skill 中解析，显式泛型实参在引用方解析。递归数据类型无法跨调用传输。

要导入第三方类型，用 `dotnet run --project sdk/MiniRP.Plugin.Tool -- type identify <provider.plugin> <package.Skill.Type>` 读取导入记录。以该 `id` 为键写入 `importedTypes`，再将原始签名包放在项目的 `type-dependencies/<package>.plugin`。`signer` 是签名证书的 SHA-256 指纹，`version` 是提供方 Skill 的 `metadata.version` 正整数，`digest` 绑定提供方已签名的 Skill 文档和传递类型依赖。打包和加载时都核对这些值及提供方 Skill 的访问策略，再从外包类型编译 RPC 校验结构。只共享类型时可离线使用，宿主读取声明时无需安装提供方或运行其代码。如果还要调用提供方，把包列入 `dependencies`，并启用匹配同一契约及签名的包。每次调用继续检查授权。

例如，下面的 `metadata/root` 允许同一受信组的插件调用。

```json
{
  "name": "Reports", "version": 1, "title": "Reports", "summary": "Save and refresh reports.",
  "important": "Keep credentials out of reports.",
  "access": { "plugins": ["protected"] }
}
```

操作的 `arguments` 逐项声明输入对象的字段。`result.type` 写解析后的类型，流式操作用 `kind:"stream"` 和单个元素的类型。`availableIn` 可以限定 `plugin` 或 `codemode`，`example` 要给每个支持的环境提供代码。完整格式见 SDK 的 `SkillLibraryRows` 和[入门示例](getting-started.md)。

长篇指南单独存入另一个公开只读 Library。`metadata.guide` 的 `library` 是该文件的 AssetURL，`table` 指定文章仓库。每条文章以 `id` 为键，包含 `id`、`title`、`summary`、`content`，可用整数 `order` 排序。

## 从旧版迁移

为每个 Skill 创建独立库，把名称、摘要和访问策略移到 `metadata/root`，按成员名拆分操作和事件。将实现注册到 `globalThis.skills[名称]`。第三方调用使用完整 SkillURL 或唯一短名。

升级已安装的签名包时，保留原有短 ID、包名和签名证书。旧包在升级前保持停用。升级后，`api.Storage.getContainerAssetURL("plugin", {scope:scope})` 首次访问曾使用旧 `db` API 的作用域时，会迁移该作用域的数据。通过 `api.ContainerFS` 打开 `data.library`，用 `api.Library` 的 `entries` 仓库按原键读取和更新。迁移记录包含 `content`、`revision` 和 `updatedAt`。宿主验证迁移结果后切换，保留旧数据库供回退。`session`、`chat`、`room` 和 `preset` 由当前调用上下文确定。现有 `state.library` 仍可同时打开。

返回授权资源时，在对应 Action 记录上声明 `assetResult: true`，并让结果类型为 `AssetURL` 或其数组。卡片保存在同一库的 `cards` 仓库，通过 Action 的 `presentation` 引用。

## 选择可访问者

- `access.plugins` 支持 `private`、`protected`、`public` 和指定的 `{packageName, signer}`。签名指纹为 64 位十六进制 SHA-256。旧清单的 `*` 表示公开。兼容策略 `same-signer` 仅在双方都未指定组时沿用旧的证书匹配规则，任何一方指定组后还须同组。
- `access.visibility` 对声明的角色和插件再施加一层限制。`private` 仅限自身，`protected` 要求同一可信组，`public` 仍要求满足角色或插件授权、预设作用域及资源权限。
- 插件 `groupId` 采用反向域名格式，缺省为包名。宿主校验证书指纹，拒绝异签同组。预设可以声明同格式的 `groupId`，其信任范围仅限该预设。缺省按预设 UUID 隔离。复制到新预设或与插件重名都不会获得原组权限。宿主保留 `base`。
- Skill 方法接收 `(input, api)`。通过 `api.Harness.selfUUID` 和 `callerUUID` 区分当前主体和直接调用方，通过 `execution` 和 `callerExecution` 区分两次执行。用 `await api.Harness.getCaller()` 或 `await api.Harness.getExecution(id)` 查询本次与直接上游的信息。嵌套调用不会继承更上游的权限。不要把 UUID 当作凭据。
- `access.agents` 列出 Agent 角色。没有该字段时，Agent 看不到这个 Skill。只有已激活且角色匹配的 Agent 可以使用它。
- 两组可组合。运行时还会检查签名、安装状态和预设作用域。传递 AssetURL 时仍需满足资产本身的访问规则。

## 在插件里发现并使用

调用方可用 TypeScript 接口标注客户端。发布时，宿主读取 Skill 库中的操作和事件声明。

这套契约也约束 Harness 自己。宿主、内置插件和外部插件的公开 Action 与 Hook 都由所属 Skill 注册。C# 用 `[Skill]`、`[Action]` 和只读 `[Hook] SkillHook<T>` 声明。发现、绑定、调用、读取和订阅都通过同一份已注册契约复核当前调用方权限。即使是 Harness 代码，也禁止通过内部 URL、硬编码派发、直接读取底层状态或额外权限入口绕过 Skill。宿主的快捷属性须返回同一个已授权的 Skill 客户端。

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** 保存报告并返回保存结果。 */
    report(input: { line: string }): Promise<{ line: string }>
    /** 保存成功后发出最新一条报告。 */
    readonly ready: HookField<{ line: string }>
}
```

发布插件在 `globalThis.skills.Reports` 实现 `report`。用自己的 SkillURL 取得只写的 Hook 字段。`emit` 在宿主接收通知后完成。

```ts
const skillUrl = {type:"skill", href:"minirp://skills/example.reports/Reports"} as const
const output = api.Hooks.source<Reports>(skillUrl)
await output.ready.emit({ line: "已交班" })
```

消费插件通过 `await api.Skills.open<Reports>(skillUrl)` 获取客户端。

从 Skill 客户端 上取 Hook 字段，例如 `reports.ready`。`current()`、`next()`、`stateFlow()` 和 `sharedFlow()` 都使用这个字段。`inspect()` 列出的 Hook URL 用于引用和订阅，读取状态须先绑定所属 Skill。异步任务在所属 Skill 的字段中发布状态，消费者用启动回执中的任务 ID 匹配对应条目。

```ts
const reports = await api.Skills.open<Reports>(skillUrl)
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

从 `api.Skills.inspect(skillUrl)` 的 `hooks.ready.url` 读取 HookURL。接收方用 `actions.subscriptions` 把它绑定到本包返回 `Promise<void>` 的 Action。

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"skill":{"type":"skill","href":"minirp://skills/example.reader/Archive"},"method":"save"}
}]
```

运行时分别管理各插件的投递队列、超时和异常。发布静态 Hook 通知前会先为所有待投递的监听预留队列位置；任一队列已满时，发布在产生效果前失败，调用方可以据此重试，不会再出现通知已被接受却跳过某个静态订阅的情况。订阅不会给发布方增加 RPC 权限，也不会授予任何额外的 Asset 权限。

宿主生命周期事件也通过 `actions.subscriptions` 映射到本包返回 `Promise<void>` 的 Action。例如将 `minirp://hooks/minirp.app/chat-loaded` 对应到 `observe(input: {name: string})`。宿主根据当前预设作用域和权限选择可访问的字段，再按监听方法的参数投递。原 `hooks` 清单绑定继续供本地回调使用。一个事件同时存在两种绑定时，采用类型化的订阅。

## 按需读文档

用 `api.Skills.inspect` 取得当前授权成员和 `documentation` 引用。读取 `metadata/root` 查看摘要，按需查询操作、事件、类型和卡片。

```ts
const skill = await api.Skills.inspect("Reports")
await using doc = await api.Library.read(skill.documentation)
return (await Selector.where(Selector.key().eq("report")).select(doc.tables.actions).result())[0]
```

在 Agent 的 `exec` 中，`await api.Skills.list()` 列出当前可见的技能，`await api.Skills.listActive()` 只列出本次请求已激活的技能。`active` 表示激活状态。Agent 通过 `api.Skills.open(url)` 打开已激活的 Skill，插件按自身授权发现并打开 Skill。

未激活的 Skill 需要通过模型工具 `activateSkill` 启用。下一次 `exec` 可按 SkillURL 或唯一短名打开。

参见[内置 Skill 索引](host-skills.md)、[文件与 Library](library.md)、[构建和验签](packaging.md)。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/foundations.md) · [English](../i18n/en/plugins/foundations.md) · [日本語](../i18n/ja/plugins/foundations.md) · [한국어](../i18n/ko/plugins/foundations.md) · [Español](../i18n/es/plugins/foundations.md) · [Français](../i18n/fr/plugins/foundations.md) · [Deutsch](../i18n/de/plugins/foundations.md)
<!-- /doc-languages -->
