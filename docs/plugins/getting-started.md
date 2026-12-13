# 开始开发插件

## PluginAgent 第一次接手草稿

假设委派要求是「让角色能报告值班状态」。先验证一次调用，例如提交带空格的「 已交班 」后，得到「已交班」。围绕这一次操作查文档、改源码和测试。遇到字段或行为不确定，先查一段原文，再用一个输入试出来。

1. **查契约。** 激活 `library`。下一次请求用 `exec` 调用 `skills.library.read_manual`。例如用 `{"topic":"schema","query":"stateEntries","length":1000}` 查清单字段，用 `{"topic":"state","query":"state.library","length":1000}` 查状态更新。返回的 `next_offset` 可作为下次的 `offset`，继续读时保留 `topic`、省略 `query`。`found:false` 表示未找到这串文字，可换字段名或主题。
2. **打开分配给你的源码。** `plugin-dev` + `assets` + `library`

   ```js
   const container = await skills["plugin-dev"].getContainer({})
   const fs = skills.containerFS
   const { files } = await fs.entries({container})
   const file = await fs.getFile({container, path:"manifest.library"})
   const url = await fs.open({file})
   const {results:[manifest]} = await skills.library.transaction({url, store:"manifest", operations:[{op:"get",key:"root"}]})
   await fs.close({url})
   return {files,manifest}
   ```
3. **写服务。** 在 `index.ts` 声明接口，给每个方法写 JSDoc，并注册实现。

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

4. **写文档。** 用 `containerFS.getFile({container,path:"guide.library",create:true})` 创建文件，打开后把返回的 AssetURL 传给以下事务。仅在首次创建时建立仓库，编辑已有文档用 `readwrite` 和 `put`。完成后关闭句柄。

   ```js
   await skills.library.transaction({
       url, store:"documentation", mode:"versionchange", version:1,
       operations:[{op:"createStore"}, {op:"put", key:"root", value:{
           body:"用 report 提交一行值班状态。例如传入 {line:' 已交班 '}，收到 {line:'已交班'}。"
       }}]
   })
   ```

5. **声明导出和权限。** 把以下字段合入 `manifest` 仓库的 `root` 记录，保留原来的身份和入口。将示例中的 `example.duty` 换成当前草稿的 `packageName`。例子只允许相同签名的插件调用。需要允许 ChatAgent 时，在 `access` 中加入 `"agents":["chat"]`。

   ```json
   {
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"提交值班状态。",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["same-signer"]}
     }]
   }
   ```

6. **检查和验证。** 用 `skills.containerFS.close({container,path:"."})` 关闭项目内的句柄。调用 `plugin_debug({})` 验证编译、清单、文档和入口加载。部署后从获得授权的插件调用 `api.skills.open<Reports>("minirp://skills/example.duty/duty")`，用返回的 `actions.report` 分别提交正常和空白输入。再用另一个签名确认该 Skill 不可见、调用被拒绝。参见[打包和部署](packaging.md)。

## 按任务读内置文档

用 `read_manual` 的 `skills` 主题查阅[授权与导出](foundations.md)和[内置 Skill 索引](host-skills.md)。`schema` 主题提供清单 Schema，`sdk-types` 提供 TypeScript 声明。具体方法的签名、参数类型和用法保存在相应 Skill 的文档 Library。

## TypeScript 开发与发布

新草稿默认使用 `index.ts`。脚本入口用 `.ts`，模块入口用 `.mts`。调试和发布时会分别编译成 `.js` 和 `.mjs`，只改写包内清单。相对导入写编译后的扩展名，例如从 `index.mts` 导入 `format.ts` 时写 `import { format } from "./format.js"`。只用于类型的引用请写 `import type`。插件在自己的 V8 环境中运行 JavaScript。智能体的 `exec` 使用 PsychoScript。

[TypeScript 示例](../../examples/typed-actions/plugin/) 可以直接打包。编译时擦除类型并检查输出语法。需要严格的类型检查时，在仓库根目录执行以下命令。

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

## 多文件 JavaScript

在模块入口 `index.mts` 里用 `import {format} from "./format.js"` 引用 `format.ts`。发布后清单入口是 `index.mjs`，两个编译后的文件都在签名包中。导入路径区分大小写。入口负责将服务注册到 `globalThis.services`，将本包内部的 Hook 处理函数注册到 `globalThis.handlers`。对外开放 Hook 时，按[插件与 Skill](foundations.md)在服务接口中声明只读的事件字段，并在 Skill 中配置 `access`。

## 在预设中委派插件开发

在预设对话里，PresetAgent 用 `subagents` 的 `subagent_spawn` 创建子代理。必填的 `template` 是 SQLite Library 模板的 Asset URL。内置 Agent 也由相同的模板记录构造。角色决定可用权限，名称与指令不能扩大权限。Copilot 使用独立的 `copilot` 角色。插件在清单的 `agentTemplates` 数组列出本包公开的 `application/vnd.sqlite3` Assets，模板包含 `role`、`name` 和 `instructions`。内置插件开发模板是 `minirp://assets/minirp.base/agent-plugin`。 (`*.library`, `store = "template"`, `key = "root"`)

PresetAgent 通过 `skills["preset-editing"].getContainer({})` 获取预设容器。读 `catalog.library` 的 `catalog/root` 查看可用模板，把所选 URL 写入 `preset.library` 的 `preset/root` 记录中对应的 `agentTemplates[role]`。编辑 `templates/<role>.library` 中的 `template/root` 时，宿主在当前预设保存副本。PresetAgent 和 PluginAgent 都通过 `library` 的 `read_manual` 阅读同一本文档。子代理完成后，报告送达父代理的 Inbox。

使用 `send_message` 发送后续指令，`to` 填子代理 ID。用 `chat_send` 发布聊天消息。二者的 `attachments` 接受已授权的 Asset URL 数组，附件向接收方授予读取权。

要添加文件，先用 `create_asset` 创建源 Asset，再调用 `skills.containerFS.getFile({container,path,create:true,source})` 得到 FileURL。用 `open({file})` 获取 AssetURL，使用后调用 `close({url})`。用 `remove({file})` 移除草稿文件，源 Asset 会保留。

同一预设中的 PresetAgent 和 PluginAgent 可以传递 Asset URL，共用容器 `/workspace`。PresetAgent 可只读查看收到的草稿 Asset，按实际使用结果提出修改。由原 PluginAgent 更新项目关联的源文件并复测。PluginAgent 可用宿主 `curl` 技能将下载保存为 Asset，也可通过 `search` 技能调用 `search` 和 `open_url`，使用应用配置的搜索、抓取服务和本地浏览器回退。

首次部署的作用域仅包含当前预设，更新会沿用已配置的作用域。委派要求卸载时，`plugin_uninstall` 移除安装的插件，项目草稿仍可编辑。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/getting-started.md) · [English](../i18n/en/plugins/getting-started.md) · [日本語](../i18n/ja/plugins/getting-started.md) · [한국어](../i18n/ko/plugins/getting-started.md) · [Español](../i18n/es/plugins/getting-started.md) · [Français](../i18n/fr/plugins/getting-started.md) · [Deutsch](../i18n/de/plugins/getting-started.md)
<!-- /doc-languages -->
