# 內建 Skill 索引

`api.skills.list()` 列出目前的外掛可以探索的 Skill，包含說明與文件 Library 的參照。內建 Skill 的 URL 為 `minirp://skills/minirp.api/<名稱>`。SDK 也提供同名屬性作為快捷入口。兩種入口共用相同的實作和授權。

```ts
const media = await api.skills.open("minirp://skills/minirp.api/media")
const result = await media.ffprobe({args:["-v","error","-show_format","-of","json",url], read_assets:[url]})
```

## 依用途查找

| Skill | 基本用途 | 資訊清單權限 | 文件 Library |
| --- | --- | --- | --- |
| `skills` | 探索與開啟 Skill | 依資源授權 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `storage` | 查找儲存容器 | 依資源授權 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `workspace` | 執行 Linux 工作區指令 | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `containerFS` | 管理檔案與控制代碼 | 依資源授權 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `library` | 開啟資料庫並執行交易 | 依資源授權 | [`library.library`](minirp://assets/minirp.api/library) |
| `assets` | 讀取、寫入及授權資源 | 依資源授權 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `text` | 編碼與解碼文字 | 依資源授權 | [`text.library`](minirp://assets/minirp.api/text) |
| `media` | 透過宿主 FFmpeg 處理媒體 | 依資源授權 | [`media.library`](minirp://assets/minirp.api/media) |
| `network` | 透過宿主 cURL 傳輸資料 | `http` | [`network.library`](minirp://assets/minirp.api/network) |
| `pdf` | 讀取與產生 PDF | 依資源授權 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `hooks` | 發出狀態、消費熱流及訂閱宿主生命週期事件 | 依資源授權 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `actions` | 使用 RPC Stub | 依資源授權 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `attachments` | 讀取此呼叫的附件 | 依資源授權 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `picker` | 選擇檔案或媒體 | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `secrets` | 保管、授權及使用憑證 | `secrets` 與 `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `harness` | 執行已授權的工作階段操作 | 依方法檢查 `harness.read`、`harness.write` 或 `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## 讀取方法簽章

在 `methods` 倉庫依名稱查詢方法的用途與完整簽章。簽章引用的 SDK 型別位於同一個 Library 中，讀取 `documentation` 倉庫下 `root` 記錄的 `types` 欄位即可。例如，`types.NativeCommand` 列出 FFmpeg 指令可用的欄位。

```ts
const info = (await api.skills.list()).find(s => s.url === "minirp://skills/minirp.api/media")
if (info) {
    const doc = await api.library.open(info.documentation)
    try {
        return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("ffprobe"))
    } finally {
        await doc.close()
    }
}
```

內建 `hooks` Skill 會匯出宿主事件。透過 `api.skills.list()` 找到它的文件 Library，再從 `methods` 倉庫讀取 `event:chat-loaded` 等記錄。以 `actions.subscriptions` 將宿主或外掛事件的 URL 對應到本套件宣告的具型別 Action。舊的 `hooks` 欄位仍支援宿主事件的本機回呼。

Agent 可從 `read_manual` 的 `api` 主題查閱索引，再於 Code Mode 中直接讀取文件記錄。

```js
return await skills.library.transaction({
    url: "minirp://assets/minirp.api/media", store: "methods",
    operations: [{op: "get", key: "ffprobe"}]
})
```

FFmpeg 和 cURL 直接在宿主執行，無需 Linux 工作區。FFmpeg 能在裝置和格式支援時使用硬體加速。若要存取網路，請在資訊清單中宣告允許的來源。

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · **繁體中文** · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
