<a id="topic-1"></a>

# 開始開發外掛

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · **繁體中文** · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## PluginAgent 第一次接手草稿

假設委派要求是讓角色能回報值班狀態。先挑一次可驗證的呼叫，例如輸入含空白的「 已交班 」時，應收到「已交班」。圍繞這次操作查文件、編輯原始碼並測試。

1. **查契約。** 啟用 `library`，下次請求透過 `exec` 呼叫 `skills.library.read_manual`。例如用 `{"topic":"schema","query":"stateEntries","length":1000}` 查清單欄位，用 `{"topic":"state","query":"state.library","length":1000}` 查狀態更新。返回的 `next_offset` 可作為下次的 `offset`，繼續讀時保留 `topic`、省略 `query`。`found:false` 表示未找到這串文字，可換欄位名或主題。
2. **開啟分配給你的原始碼。** `plugin-dev` + `assets` + `library`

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

3. **編寫服務。** 在 `index.ts` 宣告介面，為每個方法寫 JSDoc 並註冊實作。

   ```ts
   interface Reports {
       /** 移除行首尾空白，拒絕空白報告。 */
       report(input: {line: string}): Promise<{line: string}>
   }
   const reports: Reports = {
       async report({line}) {
           line = line.trim()
           if (!line) throw new Error("請填寫值班狀態")
           return {line}
       }
   }
   globalThis.services = {reports}
   ```

4. **編寫文件。** 使用 `containerFS.getFile({container,path:"guide.library",create:true})` 建立檔案。開啟後將 AssetURL 傳給下方交易。只有建立新檔案時才建立倉庫。編輯現有文件時使用 `readwrite` 和 `put`。完成後關閉控制代碼。

   ```js
   await skills.library.transaction({
       url, store:"documentation", mode:"versionchange", version:1,
       operations:[{op:"createStore"}, {op:"put", key:"root", value:{
           body:"以 report 提交一行值班狀態。例如傳入 {line:' 已交班 '}，會收到 {line:'已交班'}。"
       }}]
   })
   ```

5. **宣告匯出與權限。** 將欄位合併到 `manifest/root`，保留原有的身分和進入點。將 `example.duty` 換成草稿的 `packageName`。範例只允許使用相同簽署憑證的外掛。若要開放 ChatAgent，在 `access` 加入 `"agents":["chat"]`。

   ```json
   {
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"提交值班狀態。",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["same-signer"]}
     }]
   }
   ```

6. **從已安裝的入口驗證。** 用 `skills.containerFS.close({container,path:"."})` 關閉專案控制代碼。呼叫 `plugin_debug({})` 驗證編譯、資訊清單、文件和進入點。發布後，從已授權的外掛呼叫 `api.skills.open<Reports>("minirp://skills/example.duty/duty")`，再以有效及空白輸入呼叫傳回 Stub 的 `report`。另外用不同簽署憑證的外掛確認無法探索或呼叫該 Skill。參閱[打包與部署](packaging.md)。

<a id="topic-3"></a>

## 按任務查閱內建文件

`read_manual` 的 `skills` 主題包含[匯出與授權](foundations.md)和[內建 Skill 索引](host-skills.md)。`schema` 提供資訊清單 Schema，`sdk-types` 提供 TypeScript 宣告，`sdk` 提供內附的輔助程式。個別方法的簽章與型別在各 Skill 的文件 Library。

<a id="topic-5"></a>

## 使用 TypeScript 開發與發布

新草稿預設使用 `index.ts`。指令碼用 `.ts`，模組用 `.mts`。除錯、發布時會編譯成 `.js` 或 `.mjs`，並且只改寫套件內的資訊清單。相對匯入使用編譯後的副檔名。只匯入型別時使用 `import type`。外掛的 JavaScript 在專屬的 V8 isolate 中執行，Agent 的 `exec` 使用 PsychoScript。在儲存庫根目錄安裝 SDK 相依套件並另外執行型別檢查。

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### 從範例開始

[最小 TypeScript 範例](../../../../examples/typed-actions/plugin/)包含具型別的服務、Hook 和文件 Library。[串流範例](../../../../examples/stream-assets/plugin/)示範動態資源與靜態訂閱。

<a id="topic-4"></a>

## 多檔案 JavaScript

在 `index.mts` 用 `import {format} from "./format.js"` 匯入 `format.ts`。簽署包包含 `index.mjs` 和已編譯的模組。匯入路徑區分大小寫。服務註冊到 `globalThis.services`，內部 Hook 處理函式註冊到 `globalThis.handlers`。匯出 Hook 時，在服務介面宣告唯讀事件欄位，並設定 Skill 的 `access`。參閱[外掛與 Skill](foundations.md)。

<a id="topic-7"></a>

## 在預設中委派外掛開發

PresetAgent 以 `subagents` 的 `subagent_spawn` 建立子代理。必填的 `template` 是 SQLite Library 範本的 Asset URL。內建 Agent 使用同樣的範本記錄。角色決定可用權限，名稱和指令不能擴大權限。Copilot 使用 `copilot` 角色。外掛在 `agentTemplates` 列出本套件公開的 `application/vnd.sqlite3` Assets，在 `template/root` 提供 `role`、`name` 和 `instructions`。內建開發範本為 `minirp://assets/minirp.base/agent-plugin`。

PresetAgent 使用 `skills["preset-editing"].getContainer({})` 取得預設容器。在 `catalog.library` 的 `catalog/root` 讀取範本清單，將選取的 URL 存入 `preset.library` 的 `preset/root` 記錄中對應的 `agentTemplates[role]`。編輯 `templates/<role>.library` 的 `template/root` 時，宿主將副本儲存在目前預設。兩個 Agent 都使用 `library` 的 `read_manual`。完成報告送至上層 Agent 的 Inbox。

以 `send_message` 傳送後續指令，將子代理 ID 填入 `to`。使用 `chat_send` 發布聊天訊息。兩者的 `attachments` 都接受已授權的 Asset URL，並賦予接收者讀取權。

若要新增檔案，先使用 `create_asset` 建立來源 Asset，再以 `skills.containerFS.getFile({container,path,create:true,source})` 取得 FileURL。用 `open({file})` 取得 AssetURL，使用後呼叫 `close({url})`。`remove({file})` 移除草稿檔案，保留來源 Asset。

同一預設的 PresetAgent 和 PluginAgent 可以傳遞 Asset URL 並共用 `/workspace`。PresetAgent 可以唯讀存取收到的草稿 Asset 並提出修改。原 PluginAgent 在同一專案更新程式並複測。PluginAgent 可使用 `curl` 儲存下載內容，或使用 `search` Skill 的 `search` 和 `open_url` 呼叫已設定的搜尋與擷取服務及本機瀏覽器備援。

首次安裝只包含目前的預設。更新沿用已設定的作用域。`plugin_uninstall` 移除安裝的副本，草稿仍可編輯。
