# 內建 Skill 索引

用 `api.Skills.list()` 查看目前外掛可用的 Skill 和文件。表中列出 SDK 屬性及區分大小寫的 URL 後綴。將後綴接在 `minirp://skills/minirp.api/` 後即可呼叫 `api.Skills.open()`。

```ts
const probe = await api.Skills.open("minirp://skills/minirp.api/ffprobe")
const result = await probe.run({args:["-v","error","-show_format","-of","json",url], readAssets:[url]})
```

## 依用途查找

| SDK | URL | 基本用途 | 資訊清單權限 | 文件 Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | 查詢目前主體、直接呼叫者及執行身分 | 依資源授權 | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | 搜尋與局部取代文字、二進位資料及授權資源 | 依資源授權 | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `skills` | 探索與開啟 Skill | 依資源授權 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `storage` | 查找儲存容器 | 依資源授權 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `workspace` | 執行 Linux 工作區指令 | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `containerFS` | 管理檔案與控制代碼 | 依資源授權 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `library` | 開啟資料庫並執行交易 | 依資源授權 | [`library.library`](minirp://assets/minirp.api/library) |
| `api.Assets` | `assets` | 讀取、寫入及授權資源 | 依資源授權 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `text` | 編碼與解碼文字 | 依資源授權 | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `ffmpeg` | 透過宿主 FFmpeg 處理媒體 | 依資源授權 | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `ffprobe` | 讀取媒體串流、編碼和時長 | 依資源授權 | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `curl` | 透過宿主 cURL 傳輸資料 | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `pdf` | 讀取與產生 PDF | 依資源授權 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `hooks` | 發出狀態、消費熱流及訂閱宿主生命週期事件 | 依資源授權 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `actions` | 使用 RPC Stub | 依資源授權 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `attachments` | 讀取此呼叫的附件 | 依資源授權 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `picker` | 選擇檔案或媒體 | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `secrets` | 保管、授權及使用憑證 | `secrets` 與 `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `harness` | 執行已授權的工作階段操作 | 依方法檢查 `harness.read`、`harness.write` 或 `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## 讀取方法簽章

在 `methods` 倉庫依名稱查詢方法的用途與完整簽章。簽章引用的 SDK 型別位於同一個 Library 中，讀取 `documentation` 倉庫下 `root` 記錄的 `types` 欄位即可。例如，`types.NativeCommand` 列出 FFmpeg 指令可用的欄位。

```ts
const info = (await api.Skills.list()).find(s => s.url === "minirp://skills/minirp.api/ffprobe")
if (info) {
    const doc = await api.Library.openDB(info.documentation)
    try {
        const tx = doc.transaction("methods", "readonly")
        const result = await tx.store.get("run")
        await tx.done
        return result
    } finally {
        await doc.close()
    }
}
```

內建 `hooks` Skill 會匯出宿主事件。透過 `api.Skills.list()` 找到它的文件 Library，再從 `methods` 倉庫讀取 `event:chat-loaded` 等記錄。以 `actions.subscriptions` 將宿主或外掛事件的 URL 對應到本套件宣告的具型別 Action。舊的 `hooks` 欄位仍支援宿主事件的本機回呼。

Agent 可從 `api.Storage.getLibrary("manual")` 的 `api` 主題查閱索引，再於 Code Mode 中直接讀取文件記錄。

```js
const db = await api.Library.openDB("minirp://assets/minirp.api/ffprobe")
const tx = db.transaction("methods")
const method = await tx.store.get("run")
await tx.done; await db.close()
return method
```

FFmpeg 和 cURL 直接在宿主執行，無需 Linux 工作區。FFmpeg 能在裝置和格式支援時使用硬體加速。若要存取網路，請在資訊清單中宣告允許的來源。

標有 `@agentSkill` 的受保護主機服務僅在對應的內建 Skill 呼叫期間可見。主機會在列出服務、開啟文件和執行方法時檢查呼叫來源。開發和子代理操作會使用主機已驗證的動作和參數，處理函式無法改選其他動作。

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · **繁體中文** · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
