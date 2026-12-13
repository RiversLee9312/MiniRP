# 插件与 Skill

## 从一次调用开始

插件在开发时使用 TypeScript，发布时编译为 JavaScript。Agent 在 Code Mode 中用 PsychoScript 调用已激活的 Skill。两种调用方使用同一份服务契约。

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
    "name": "reports",
    "description": "保存和刷新报告。",
    "important": "请勿把凭据写入报告。",
    "documentation": "minirp://assets/example.reports/guide",
    "access": { "plugins": ["same-signer"] },
    "service": "minirp://actions/example.reports/reports"
  }]
}
```

每个公开服务只归属一个 Skill。仅提供事件时，服务接口只需声明只读的事件字段。服务的访问规则由 Skill 的 `access` 统一指定。文档 Library 是公开资源，请勿写入私密内容。

## 从旧版迁移

旧的 `skills[].exports`、`skills[].tools`、`agents` 和 `instructions` 无法发布。把业务操作改为 TypeScript 服务方法，把角色移到 `access.agents`，把操作步骤和参数说明写入文档 Library。方法直接按名称调用，如 `skills["room-status-status"].report({line:"已交班"})`。方法名只在当前 Skill 内解析。

升级已安装的签名包时，保留原有短 ID、包名和签名证书。旧包在升级前保持停用。升级后，`storage.plugin(scope)` 首次访问曾使用旧 `db` API 的作用域时，会迁移该作用域的数据。通过 `containerFS` 打开 `data.library`，用 `library` 的 `entries` 仓库按原键读取和更新。迁移记录包含 `content`、`revision` 和 `updatedAt`。宿主验证迁移结果后切换，保留旧数据库供回退。`session`、`chat`、`room` 和 `preset` 由当前调用上下文确定。现有 `state.library` 仍可同时打开。

返回授权资源时，在 `assetResults` 中列出返回 AssetURL 或 AssetURL 数组的方法名。宿主验证实际返回的资源，并且只在当前调用中开放传入的资源。返回仍打开的插件存储文件时，句柄须同时具有 `read` 和 `ownership`。宿主在调用结束前将其内容复制为当前 Agent 可读的只读快照，保留七天。Media 或 Network 生成的临时输出也可这样返回。工作容器和宿主管理的文件不能这样转授。

展示卡片时，`display` 以方法名为键，允许配置本地化标题和引用只读卡片的 `presentation`。`assetResults` 和 `display` 都必须引用服务契约中已有的方法。原有 `stateEntries`、`cards` 继续限制状态投影和卡片范围。

## 选择可访问者

- `access.plugins` 支持 `"same-signer"`、指定的 `{packageName, signer}` 和明确的 `"*"`。签名指纹为 64 位十六进制 SHA-256。
- `access.agents` 列出 Agent 角色。没有该字段时，Agent 看不到这个 Skill。只有已激活且角色匹配的 Agent 可以使用它。
- 两组可组合。运行时还会检查签名、安装状态和预设作用域。传递 AssetURL 时仍需满足资产本身的访问规则。

## 在插件里发现并使用

服务将 Action 声明为返回 Promise 的方法，将数据流声明为只读字段。从 SDK 显式导入 `AsyncIterable`，它只有 `current()` 和 `next()` 两个方法。SDK 的 Flow 适配器提供标准异步迭代协议。

```ts
import type { AsyncIterable } from "@minirp/plugin-sdk"

interface Reports {
    /** 保存报告并返回保存结果。 */
    report(input: { line: string }): Promise<{ line: string }>
    /** 保存成功后发出最新一条报告。 */
    readonly ready: AsyncIterable<{ line: string }>
}
```

发布插件在 `globalThis.services.reports` 中实现 `report`。生产侧通过自己的服务地址获得只写的 `StateSource<T>`。每个字段只能 `emit`。它的 Promise 在宿主接收状态后完成，不等待消费者。

```ts
const service = "minirp://actions/example.reports/reports"
const output = api.hooks.source<Reports>(service)
await output.ready.emit({ line: "已交班" })
```

消费插件通过 `api.actions.stub<Reports>(service)` 或 `await api.skills.open<Reports>(skill.url)` 取得相同的 Stub。推荐用 `async` 和 `await` 处理 Action 的结果和错误。

```ts
const reports = api.actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "已交班" })
const after = await update
```

`current()` 只查看当前值，首次发射前得到 `undefined`。`next()` 等待调用之后的新值。状态按预设、插件安装实例和字段隔离，仅保存在内存中。重载或重启后清空，需要持久化时由插件写入 Library。

## 选择消费方式

```ts
for await (const report of api.hooks.stateFlow(reports.ready)) {
    if (report.line === "已交班") break
}
```

- `stateFlow(field)` 有 `current()`，首次迭代读取已有状态，后续合并相等的值。慢消费者只看到最新状态。
- `sharedFlow(field)` 从第一次请求下一项开始接收新值，保留重复值，不回放当前状态。每个迭代器独立缓冲 64 个值，溢出时丢弃最早的值。
- 用 `break` 或迭代器的 `return()` 结束消费。插件调用或单次 `exec` 结束时，宿主释放所有剩余读取。不要依赖热流自行结束。

Agent 激活 Skill 后使用同样的 Stub 和字段。Code Mode 中使用 `hooks.stateFlow` 和 `hooks.sharedFlow`。需要跨回合接收通知时，通过 communications Skill 显式登记或取消。通知记录和当前状态分别管理。

```ts
const info = await inspect_skill("example-reports")
const reports = actions.stub(info.service)
await hooks.watch(reports.ready)
// 需要取消时，调用 await hooks.unwatch(reports.ready)
```

## 静态订阅

在接收方的 `actions.subscriptions` 中将字段 URL 映射到本包声明的 Action。服务名和字段 URL 可从文档 Library 的 `methods` 仓库获取，字段的键为 `event:ready`。示例中的 `receive(input: {line: string}): Promise<void>` 属于接收方的 `archive` 服务，需要自己的 Skill、授权和文档。基础类型和数组用 `{value: T}` 作为 Action 参数。

```json
{
  "minirp://hooks/example.reports/ready": {
    "service": "minirp://actions/example.reader/archive",
    "method": "receive"
  }
}
```

运行时分别管理各插件的投递队列、超时和异常。队列满时跳过本次静态投递。订阅不会给发布方增加 RPC 权限，也不会授予任何额外的 Asset 权限。

宿主生命周期事件也通过 `actions.subscriptions` 映射到本包返回 `Promise<void>` 的 Action。例如将 `minirp://hooks/minirp.app/chat-loaded` 对应到 `observe(input: {name: string})`。宿主根据当前预设作用域和权限选择可访问的字段，再按监听方法的参数投递。原 `hooks` 清单绑定继续供本地回调使用。一个事件同时存在两种绑定时，采用类型化的订阅。

## 按需读文档

文档 Library 需要在 `documentation` 仓库的 `root` 记录中提供非空的文字说明，例如 `{"body":"刷新后通过 ready 事件通知订阅者。"}`。把用法、限制和示例放在这个库中。发布时宿主把 TypeScript 接口、JSDoc 和 Hook 引用写到签名副本的 `methods` 仓库，保留作者写的其他仓库。请将 `methods` 留给编译器。RPC 按方法名读取，Hook 按 `event:ready` 这样的键读取。

```ts
const doc = await api.library.open(skill.documentation)
try {
    return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("report"))
} finally {
    await doc.close()
}
```

Agent 先调用 `activate_skill`，在下一次 `exec` 中用 `await inspect_skill(id)` 获取文档 URL。使用 `skills.library.transaction` 读取需要的记录。模型工具仅由 skill-management 和 codemode 两个元技能提供。

参见[内置 Skill 索引](host-skills.md)、[文件与 Library](library.md)、[构建和验签](packaging.md)。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/foundations.md) · [English](../i18n/en/plugins/foundations.md) · [日本語](../i18n/ja/plugins/foundations.md) · [한국어](../i18n/ko/plugins/foundations.md) · [Español](../i18n/es/plugins/foundations.md) · [Français](../i18n/fr/plugins/foundations.md) · [Deutsch](../i18n/de/plugins/foundations.md)
<!-- /doc-languages -->
