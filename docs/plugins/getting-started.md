# 开始开发插件

## PluginAgent 第一次接手草稿

假设委派要求是「让角色能报告值班状态」。先验证一次调用，例如提交带空格的「 已交班 」后，得到「已交班」。围绕这一次操作查文档、改源码和测试。遇到字段或行为不确定，先查一段原文，再用一个输入试出来。

1. **确认能力。** 在 Agent 的 `exec` 中执行 `return (await api.Skills.list()).map(({name,active}) => ({name,active}))`。检查 `PluginDev`、`Assets`、`Library`，用独立模型工具 `activateSkill` 一次补齐未激活项，例如 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`。缺少 `PluginDev` 时，检查是否由原 PluginAgent 接手已分配的项目。
2. **打开手册和草稿。** 下一次 `exec` 运行以下代码。只返回主题标题、文件名和身份字段。之后可复用 `readTopic` 和 `withDraft`，每次按需打开并关闭句柄。

   ```js
   const readTopic = async key => {
     await using db = await api.Library.read(await api.Storage.getLibrary("manual"))
     return (await db.get("topics", key)).text
   }
   const project = await api.Storage.getContainer("pluginDraft")
   const fs = api.ContainerFS
   const withDraft = async (path, mode, use, create = false) => {
     const file = await fs.getFile(project, path, {create})
     const url = await fs.open(file, mode)
     try { return await use(url) }
     finally { await fs.close(url) }
   }
   const identity = await withDraft("manifest.library", ["read"], async url => {
     await using db = await api.Library.read(url)
     const {id, packageName, presetId, entry} = await db.get("manifest", "root")
     return {id, packageName, presetId, entry}
   })
   const sections = (await readTopic("development")).split("\n").filter(s => s.startsWith("#"))
   return {identity, files: (await fs.entries(project)).map(f => f.name), sections}
   ```

3. **写服务。** 在 `index.ts` 声明接口，给每个方法写 JSDoc，并注册实现。 清单描述的写法见 [Skill 描述](skills-settings.md#skill-description)。

   ```ts
   interface Reports {
       /** 去掉行首尾空白，拒绝空白报告。 */
       report(input: {line: string}): Promise<{line: string}>
   }
   const reports: Reports = {
       async report({line}) {
           line = line.trim()
           if (!line) throw new Error("请填写值班状态")
           return {line}
       }
   }
   globalThis.services = {reports}
   ```

4. **写文档。** 首次创建 `guide.library` 时建立 `documentation` 仓库。编辑现有文档时省略版本和升级参数，保留其他字段，按键更新。

   ```js
   return await withDraft("guide.library", ["read","write"], async url => {
     await using edit = await api.Library.transform(url)
     if (edit.version === 0) await (await edit.upgrade(1)).createStore("documentation")
     await edit.put("documentation", {body:"用 report 提交一行值班状态。"}, "root")
     await edit.finish()
     return {saved:true}
   }, true)
   ```

5. **声明导出和权限。** 把以下字段合入 `manifest` 仓库的 `root` 记录，保留原来的身份和入口。将示例中的 `example.duty` 换成当前草稿的 `packageName`。例子只允许同一可信组的插件调用。调用方需在签名清单中设置相同的 groupId，并由同一张证书签名。需要允许 ChatAgent 时，在 `access` 中加入 `"agents":["chat"]`。

   ```json
   {
     "groupId": "example.duty",
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"Reports", "description":"提交值班状态。",
       "service":{ "type": "action", "href": "minirp://actions/example.duty/reports" },
       "documentation":{ "type": "asset", "href": "minirp://assets/example.duty/guide" },
       "access":{"plugins":["protected"]}
     }]
   }
   ```

6. **检查和验证。** 确认草稿的所有文件句柄已关闭。调用 `await (await api.Skills.open("PluginDev")).pluginDebug({})` 验证编译、清单、文档和入口加载。部署后从获得授权的插件调用 `const actions = await api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })`，用返回的 `actions.report` 分别提交正常和空白输入。再用另一个受信组的插件确认该 Skill 不可见、调用被拒绝。另测同组不同证书的安装应被拒绝。参见[打包和部署](packaging.md)。

## 按任务读内置文档

用 `await readTopic("skills")` 查阅[授权与导出](foundations.md)和[内置 Skill 索引](host-skills.md)。`schema` 主题提供清单 Schema，`sdk-types` 提供 TypeScript 声明。具体方法的签名、参数类型和用法保存在相应 Skill 的文档 Library。

## TypeScript 开发与发布

新草稿默认使用 `index.ts`。脚本入口用 `.ts`，模块入口用 `.mts`。调试和发布时会分别编译成 `.js` 和 `.mjs`，只改写包内清单。相对导入写编译后的扩展名，例如从 `index.mts` 导入 `format.ts` 时写 `import { format } from "./format.js"`。只用于类型的引用请写 `import type`。插件在自己的 V8 环境中运行 JavaScript。智能体的 `exec` 使用 PsychoScript。

[TypeScript 示例](../../examples/typed-actions/plugin/) 可以直接打包。编译时擦除类型并检查输出语法。需要严格的类型检查时，在仓库根目录执行以下命令。

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

## 多文件 JavaScript

在模块入口 `index.mts` 里用 `import {format} from "./format.js"` 引用 `format.ts`。发布后清单入口是 `index.mjs`，两个编译后的文件都在签名包中。导入路径区分大小写。入口负责将服务注册到 `globalThis.services`，将本包内部的 Hook 处理函数注册到 `globalThis.handlers`。对外开放 Hook 时，按[插件与 Skill](foundations.md)在服务接口中声明只读的事件字段，并在 Skill 中配置 `access`。

## 在预设中委派插件开发

在预设对话里，PresetAgent 用 `Subagents` 的 `subagentSpawn` 创建子代理。必填的 `template` 是 SQLite Library 模板的 Asset URL。内置 Agent 也由相同的模板记录构造。角色决定可用权限，名称与指令不能扩大权限。Copilot 使用独立的 `copilot` 角色。插件在清单的 `agentTemplates` 数组列出本包公开的 `application/vnd.sqlite3` Assets，模板包含 `role`、`name` 和 `instructions`。内置插件开发模板是 `minirp://assets/minirp.base/agent-plugin`。 (`*.library`, `store = "template"`, `key = "root"`)

每个需要时间的操作都必须提供等待最终结果的 Promise。默认在完成时兑现，失败或取消时拒绝。后台操作若先返回回执，必须同时提供凭任务 ID 等待结果的方法，说明如何取消、重复等待和处理已结束的任务。进度 Hook 只用于展示进度。不要让 Agent 反复查询状态。

在同一次 `exec` 中等待 Promise。独立任务可用 `Promise.all` 并行。激活 `Subagents` 后，用 `subagentSpawn` 的 `run` 收集 `watchRun({run})`。Flow 回放已有终态，发出终态报告后结束。退出读取仅释放读者，取消工作用 `cancelRun({run})`。普通消息仍可单独送达。宿主支持在同一会话重开后回放终态。

```js
const workers = await api.Skills.open("Subagents")
const { run } = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-plugin"},
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const update of workers.watchRun({run})) {
  if (update.status !== "running") return update
}
```

PresetAgent 通过 `api.Storage.getContainer("preset")` 获取预设容器。读 `catalog.library` 的 `catalog/root` 查看可用模板，把所选 URL 写入 `preset.library` 的 `preset/root` 记录中对应的 `agentTemplates[role]`。编辑 `templates/<role>.library` 中的 `template/root` 时，宿主在当前预设保存副本。PresetAgent 和 PluginAgent 都通过 `Library` 的 `api.Storage.getLibrary("manual")` 阅读同一本文档。父代理可用 `api.Communications.subscribeFlow({flow: workers.watchRun({run})})` 将终态报告送入自己的 Inbox。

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

同一预设中的 PresetAgent 和 PluginAgent 可以传递 Asset URL，共用容器 `/workspace`。PresetAgent 可只读查看收到的草稿 Asset，按实际使用结果提出修改。由原 PluginAgent 更新项目关联的源文件并复测。PluginAgent 可用宿主 `Curl` 技能将下载保存为 Asset，也可通过 `SearchFull` 的 `realSearch` 和 `openUrl`，使用应用配置的搜索、抓取服务和本地浏览器回退。

首次部署的作用域仅包含当前预设，更新会沿用已配置的作用域。委派要求卸载时，`pluginUninstall` 移除安装的插件，项目草稿仍可编辑。

## 接手旧版项目

先定位原来的工作进程和草稿，核对插件身份。预设 Agent 和插件 Agent 的升级路径必须能在目标插件完全停用时运行。只迁移本项目，保留其他插件、用户数据、签名及作用域。先用隔离数据测试，再由预设 Agent 验证实际引用的资源和入口。发生中断时先核查已经生效的操作，再继续。详见[升级旧插件](packaging.md#升级旧插件)。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/getting-started.md) · [English](../i18n/en/plugins/getting-started.md) · [日本語](../i18n/ja/plugins/getting-started.md) · [한국어](../i18n/ko/plugins/getting-started.md) · [Español](../i18n/es/plugins/getting-started.md) · [Français](../i18n/fr/plugins/getting-started.md) · [Deutsch](../i18n/de/plugins/getting-started.md)
<!-- /doc-languages -->
