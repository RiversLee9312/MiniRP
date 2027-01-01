# 內建 Skill 索引

用 `api.Skills.list()` 查看目前外掛可用的 Skill 和文件。表中列出 SDK 屬性及區分大小寫的 URL 後綴。將後綴接在 `minirp://skills/minirp.api/` 後即可呼叫 `api.Skills.open()`。

```ts
const probe = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.api/FFprobe" })
const result = await probe.run({args:["-v","error","-show_format","-of","json",url.href], readAssets:[url]})
```

## 依用途查找

| SDK | URL | 基本用途 | 資訊清單權限 | 文件 Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | 查詢目前主體、直接呼叫者及執行身分 | 依資源授權 | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | 搜尋與局部取代文字、二進位資料及授權資源 | 依資源授權 | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `Skills` | 探索與開啟 Skill | 依資源授權 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `Storage` | 查找儲存容器 | 依資源授權 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `Workspace` | 執行 Linux 工作區指令 | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `ContainerFS` | 管理檔案與控制代碼 | 依資源授權 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `Library` | 開啟資料庫並執行交易 | 依資源授權 | [`Library.library`](minirp://assets/minirp.api/Library) |
| `api.Assets` | `Assets` | 讀取、寫入及授權資源 | 依資源授權 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `Text` | 編碼與解碼文字 | 依資源授權 | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `FFmpeg` | 透過宿主 FFmpeg 處理媒體 | 依資源授權 | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `FFprobe` | 讀取媒體串流、編碼和時長 | 依資源授權 | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `Curl` | 透過宿主 cURL 傳輸資料 | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `Pdf` | 讀取與產生 PDF | 依資源授權 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `Hooks` | 發出狀態、消費熱流及訂閱宿主生命週期事件 | 依資源授權 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `CodeMode` | `CodeMode` | `SdkModule`, `ScriptGlobals` | — | `api.Skills.inspect("CodeMode")` |
| `api.Attachments` | `Attachments` | 讀取此呼叫的附件 | 依資源授權 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `Picker` | 選擇檔案或媒體 | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `Secrets` | 保管、授權及使用憑證 | `secrets` 與 `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `Sessions` | 執行已授權的工作階段操作 | 依方法檢查 `harness.read`、`harness.write` 或 `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## 讀取方法簽章

使用 `await api.Skills.inspect("CodeMode")` 查詢 SDK 共用型別，其他型別則指定已獲授權的 Skill 名稱。透過完整的 `package.Skill.Type` 鍵查詢 `exportedTypes` 和 `importedTypes`。

```ts
const info = (await api.Skills.list()).find(s => s.url.href === "minirp://skills/minirp.api/FFprobe")
if (info) {
    await using doc = await api.Library.read(info.documentation)
    return (await Selector.where(Selector.key().eq("run")).select(doc.tables.actions).result())[0]
}
```

`hooks/onChatLoaded` → `(await api.Skills.inspect("Hooks")).hooks.onChatLoaded.url` → `actions.subscriptions[].source`

升級舊套件時，打包器可轉換受支援的舊版頂層 `hooks` 宣告。保留的綁定僅將已登記的主機生命週期事件連到此套件的回呼。標準訂閱與本機回呼綁定同一事件時，主機優先投遞給標準訂閱。

Agent 可從 `api.Storage.getLibraryAssetURL("manual", {})` 的 `api` 主題查閱索引，再於 Code Mode 中直接讀取文件記錄。

```js
await using db = await api.Library.read({type:"asset", href:"minirp://assets/minirp.api/ffprobe"})
return (await Selector.where(Selector.key().eq("run")).select(db.tables.actions).result())[0]
```

FFmpeg 和 cURL 直接在宿主執行，無需 Linux 工作區。FFmpeg 能在裝置和格式支援時使用硬體加速。若要存取網路，請在資訊清單中宣告允許的來源。

標有 `@agentSkill` 的受保護主機 Skill 僅在對應的內建 Skill 呼叫期間可見。主機會在列出 Skill 、開啟文件和執行方法時檢查呼叫來源。開發和子代理操作會使用主機已驗證的動作和參數，處理函式無法改選其他動作。

PluginDev 的除錯、發布與驗證，以及 OpenUI.preview，使用 HookURL 作為選用的 `handler`，須指定呼叫專案自身宣告的處理函式。參閱 [PluginDev](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · **繁體中文** · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
