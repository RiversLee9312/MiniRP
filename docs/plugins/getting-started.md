# 开始开发插件

## 在预设的插件项目中开发

在预设对话中，直接告诉 PresetAgent 要新建、修复、更新或卸载哪个插件。PresetAgent 用 `PluginDev.projectList()` 查找当前预设的全部草稿，用 `projectOpen({id})` 打开已有草稿（含迁移的旧项目），或用 `projectCreate({name})` 新建独立草稿。只有 PresetAgent 可以使用 `PluginDev`；不要为插件开发创建子代理。

假设要在预设中让角色能报告值班状态。先验证一次调用，例如提交带空格的「 已交班 」后，得到「已交班」。围绕这一次操作查文档、改源码和测试。遇到字段或行为不确定，先查一段原文，再用一个输入试出来。

1. **确认能力。** 在 PresetAgent 的 `exec` 中执行 `return (await api.Skills.list()).map(({url,name,active}) => ({url,name,active}))`。检查 `PluginDev`、`Assets`、`Library`，用独立模型工具 `activateSkill` 一次补齐未激活项，例如 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`。切换草稿前先关闭已打开的文件，再用 `projectOpen` 打开下一份。
2. **打开手册和草稿。** 下一次 `exec` 运行以下代码。只返回主题标题、文件名和身份字段。之后可复用 `readTopic` 和 `withDraft`，每次按需打开并关闭句柄。

   ```js
   const readTopic = async key => {
     await using db = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))
     return (await Selector.where(Selector.key().eq(key)).select(db.tables.knowledge).result())[0].content
   }
   const project = await api.Storage.getContainerAssetURL("pluginDraft", {})
   const fs = api.ContainerFS
   const withDraft = async (path, mode, use, create = false) => {
     const file = await fs.getFile(project, path, {create})
     const url = await fs.open(file, mode)
     try { return await use(url) }
     finally { await fs.close(url) }
   }
   const identity = await withDraft("manifest.library", ["read"], async url => {
     await using db = await api.Library.read(url)
     const {id, packageName, presetId, entry} = (await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result())[0]
     return {id, packageName, presetId, entry}
   })
   const sections = (await readTopic("development")).split("\n").filter(s => s.startsWith("#"))
   return {identity, files: (await fs.entries(project)).map(f => f.name), sections}
   ```

3. **写实现。** 将下面的代码保存到草稿的 `index.ts`。公开实现以 Skill 名注册，函数的第一个参数接收输入对象。

   ```ts
   globalThis.skills = {
     Reports: {
       async report({line}: {line: string}) {
         if (!line.trim()) throw new Error("A report needs text.")
         return {line: line.trim()}
       }
     }
   }
   ```

4. **创建 Skill 库。** 在 `exec` 中运行以下代码。首次建库时建立六个仓库。此处只允许同一可信组的插件调用。

   ```js
   const file = await fs.getFile(project, "guide.library", {create:true})
   const guideUrl = await fs.open(file, ["read","write"])
   try {
     const allow = {status:"allowed"}
     const access = {read:allow, modify:allow, upgrade:allow, watch:allow}
     const table = {
       access:{read:allow, insert:allow, update:allow, remove:allow, removeAll:allow, rows:Selector.all()},
       fields:{}, indexes:{}
     }
     const tables = Object.fromEntries(
       ["metadata","exportedTypes","importedTypes","actions","hooks","cards"].map(name => [name, table]))
     await using edit = await api.Library.init(guideUrl, {version:1, access, tables})
     await Transform.insert({
       name:"Reports", version:1, title:"Reports", summary:"Validate a shift report.",
       access:{plugins:["protected"]}
     }, "root").apply(edit.tables.metadata)
     await Transform.insert({
       name:"report", title:"Check report", desc:"Trim the report and reject blank lines.",
       arguments:[{name:"line",type:"string",optional:false,desc:"The report text."}],
       result:{type:"{line: string}",desc:"The trimmed report."},
       availableIn:["plugin"],
       example:{plugin:'const reports = await api.Skills.open("Reports"); await reports.report({line:"Ready"})'}
     }, "report").apply(edit.tables.actions)
     await edit.finish()
   } finally { await fs.close(guideUrl) }
   ```

5. **声明导出。** 把下面的条目合入 `manifest/root`，保留草稿原有的身份、入口和其他条目。用实际 `packageName` 替换 `example.duty`。

   ```json
   {
     "assets":[{"id":"guide","type":"file","path":"guide.library",
                "accessibility":"public","mimeType":"application/vnd.sqlite3"}],
     "skills":[{"type":"asset","href":"minirp://assets/example.duty/guide"}]
   }
   ```

6. **检查和验证。** 确认草稿的所有文件句柄已关闭。调用 `await (await api.Skills.open("PluginDev")).pluginDebug({})` 验证编译、清单、文档和入口加载。用户明确授权发布后调用 `pluginPublish`；发布返回安装描述和 `verification`，`verification.ok:false` 表示安装后的检查失败，可用 `pluginVerify` 对当前安装版本复测。之后从获得授权的插件调用 `const actions = await api.Skills.open({ type: "skill", href: "minirp://skills/example.duty/Reports" })`，用返回的 `actions.report` 分别提交正常和空白输入。再用另一个受信组的插件确认该 Skill 不可见、调用被拒绝。另测同组不同证书的安装应被拒绝。参见[打包和部署](packaging.md)。

## 按任务读内置文档

用 `await readTopic("skills")` 查阅[授权与导出](foundations.md)和[内置 Skill 索引](host-skills.md)。`schema` 主题提供清单 Schema。通过各 Skill 的 `exportedTypes` 和 `importedTypes` 查阅类型。具体方法的签名、参数类型和用法保存在相应 Skill 的文档 Library。

## TypeScript 开发与发布

新草稿默认使用 `index.ts`。脚本入口用 `.ts`，模块入口用 `.mts`。调试和发布时会分别编译成 `.js` 和 `.mjs`，只改写包内清单。相对导入写编译后的扩展名，例如从 `index.mts` 导入 `format.ts` 时写 `import { format } from "./format.js"`。只用于类型的引用请写 `import type`。插件在自己的 V8 环境中运行 JavaScript。智能体的 `exec` 使用 PsychoScript。

[TypeScript 示例](../../examples/typed-actions/plugin/) 可以直接打包。编译时擦除类型并检查输出语法。需要严格的类型检查时，在仓库根目录执行以下命令。

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

## 多文件 JavaScript

模块入口 `index.mts` 可用 `import {format} from "./format.js"` 引用 `format.ts`。发布时生成 `index.mjs` 和编译后的依赖，导入路径区分大小写。用 `globalThis.skills` 注册各 Skill 的实现，用 `globalThis.handlers` 注册本地回调。通过 Skill Library 的 `hooks` 表导出 Hook，并在 `metadata/root` 声明 `access`。

## 用子代理处理独立任务

插件开发直接在 PresetAgent 的当前插件项目中进行，不使用子代理。需要并行处理独立任务时，PresetAgent 可以用 `Subagents` 的 `subagentSpawn` 创建子代理。必填的 `template` 是已授权 SQLite Library 模板的 Asset URL；内置临时代理的模板是 `minirp://assets/minirp.base/agent-temporary`。模板只提供说明，子代理始终按 `temporary` 权限运行，不能取得预设角色、插件项目或 `PluginDev`。Copilot 使用独立的 `copilot` 角色。插件在清单的 `agentTemplates` 数组列出本包公开的 `application/vnd.sqlite3` Assets，模板包含 `role`、`name` 和 `instructions`。旧 `agent-plugin` 模板和旧插件工作进程只保留为只读历史，不能用于创建子代理。 (`*.library`, `store = "template"`, `key = "root"`)

每个需要时间的操作都必须提供等待最终结果的 Promise。默认在完成时兑现，失败或取消时拒绝。后台操作若先返回回执，必须同时提供凭任务 ID 等待结果的方法，说明如何取消、重复等待和处理已结束的任务。进度 Hook 只用于展示进度。不要让 Agent 反复查询状态。

在同一次 `exec` 中等待 Promise。独立任务可用 `Promise.all` 并行。Skill Action 使用统一的 Task 契约：`Task<Controller>` 或 `ValueTask<Controller, State>`。激活 `Subagents` 后，`subagentSpawn` 返回 `ValueTask<SubagentController,SubagentOutput>`；用 `task.watch()` 读取 `SharedFlow`，用 `task.readHistory({cursor?,limit?})`（省略参数时调用 `task.readHistory()`） 读取历史，用 `task.controller.cancel()` 请求取消。`api.Outbox.listTasks()` 返回包含扩展注册任务的完整 `Task[]`，`api.Outbox.getTask({id})` 返回同一引用。`kind` 是开放的已注册任务类型；`getTask({id})` 返回完整可调用的 Task，但不内嵌状态或历史数组。Inbox 只投递通知，不用于并行任务跟踪。只有带状态的任务提供 `task.watch()` 和 `task.readHistory({cursor?,limit?})`；历史 `items` 与 `SharedFlow` 公开同一 State 类型。普通消息仍可单独送达。

```js
const workers = await api.Skills.open("Subagents")
const task = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-temporary"},
  name: "Calendar", message: "Read the notes and report three open questions. Do not modify any files."
})
const page = await task.readHistory()
const initial = page.items[0]
if (!initial) throw new Error("Subagent initial state is unavailable")
await api.Communications.sendMessage({to: initial.id, text: "Please include your sources."})
for await (const update of await task.watch()) {
  if (update.status !== "running") return update
}
```

`task.id` 是运行 ID。最初收到的 `SubagentOutput.id` 是用于发消息的工作进程 ID，`SubagentOutput.run` 是运行 ID。也可用 `subagentList` 查找工作进程 ID。

PresetAgent 通过 `api.Storage.getContainerAssetURL("preset", {})` 获取预设容器。读只读 `catalog.library` 的 `catalog/root` 查看可用模板，把所选 URL 写入 `preset.library` 的 `preset/root` 记录中对应的 `agentTemplates[role]`。`preset.library` 的 `preset` 仓库和 `templates/<role>.library` 的 `template` 仓库都是宿主管理的真实工作版，使用标准 `api.Library.modify` 提交；编辑模板时宿主在当前预设保存模板副本，验证通过的提交从下一回合生效，未发布的诊断留在 `db.diagnostic` 供继续修复。PresetAgent 通过 `Library` 的 `api.Storage.getLibraryAssetURL("manual", {})` 阅读内置文档。`api.Outbox.getTask({id})` 返回同一任务引用，`api.Outbox.listTasks()` 返回完整列表；用 `task.watch()` 或 `task.readHistory({cursor?,limit?})` 读取进度和报告，Inbox 只投递通知，不是并行任务跟踪。

使用 `api.Communications.sendMessage` 发送后续指令，`to` 填子代理 ID。用当前获准的 `chatSend` 发布聊天消息。 `chatSend` 和 `sendMessage` 的可选 `attachments` 参数为已授权的 `AssetURL[]`，例如 `[assetUrl]`，其中每项都是 `{type:"asset",href:...}` 对象，并向接收方授予读取权。正文 `text` 仍是文本，需要 Markdown 链接时使用 `assetUrl.href`。

添加新文件时可直接在草稿容器中创建。以下 `exec` 示例创建一个新模块，只适用于确认尚不存在的路径。已有源码优先用 `api.Ripgrep.search` 定位，再用 `api.Ripgrep.replace` 小范围修改。

```js
return await withDraft("format.ts", ["read","write"], async url => {
  const bytes = await api.Text.encode("export const format = (line: string) => line.trim()")
  await ReadableStream.from([bytes]).pipeTo(await api.Assets.openWrite(url))
  return bytes.length
}, true)
```

`getFile` 返回 PathURL，`open` 返回 AssetURL。写入完成后关闭 AssetURL。删除草稿文件时把 PathURL 传给 `api.ContainerFS.remove`。

PresetAgent 使用预设共享的工作目录（`/workspace`）和已授权的 Asset，可在当前插件项目中读取或创建草稿文件。它可用宿主 `Curl` 技能将下载保存为 Asset，也可通过 `Search` 技能的 `search` 和 `openUrl`，使用应用配置的搜索、抓取服务和本地浏览器回退。

首次部署的作用域仅包含当前预设，更新会沿用已配置的作用域。用户要求卸载时，`pluginUninstall` 移除安装的插件，项目草稿仍可编辑。

## 接手旧版项目

旧 `PluginAgent` 工作进程及其记录只保留为只读历史：不能继续发送消息、恢复、归档或重新创建，原 `agent-plugin` 模板也已退役。打开预设或列出项目时，宿主把可识别的旧草稿登记为副本，保留源码、包名、签名材料和部署记录，原目录保持不变。PresetAgent 可以自己找到并打开这些草稿。因兼容性停用的安装也显示在插件设置中，可手动移除。

升级路径必须在目标插件完全停用时可用。先检查原项目的源码、包名、签名和预设作用域；旧包保持禁用，不要运行旧入口来迁移自身。保留原包身份和签名者，缺少签名材料时报告缺项，不要换签或扩大授权。先在隔离数据上调试，再验证实际引用的资源和入口；发生中断时先核查已经生效的操作，再继续。详见[升级旧插件](packaging.md#升级旧插件)。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/getting-started.md) · [English](../i18n/en/plugins/getting-started.md) · [日本語](../i18n/ja/plugins/getting-started.md) · [한국어](../i18n/ko/plugins/getting-started.md) · [Español](../i18n/es/plugins/getting-started.md) · [Français](../i18n/fr/plugins/getting-started.md) · [Deutsch](../i18n/de/plugins/getting-started.md)
<!-- /doc-languages -->
