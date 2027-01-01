<a id="topic-1"></a>

# 專案結構

<!-- doc-languages -->
[简体中文](../../../project/layout.md) · **繁體中文** · [English](../../en/project/layout.md) · [日本語](../../ja/project/layout.md) · [한국어](../../ko/project/layout.md) · [Español](../../es/project/layout.md) · [Français](../../fr/project/layout.md) · [Deutsch](../../de/project/layout.md)
<!-- /doc-languages -->

| 目錄 | 內容 |
| --- | --- |
| `src/MiniRP.Core` | HarnessCore 的 C# NativeAOT 實作。負責智能體、模型協議、會話與版本化、SQLite 記憶、外掛清單驗證、Actions、Assets、事件佇列。 |
| `src/MiniRP.Protocol` | 跨專案共用的協議與 JSON 表示。 |
| `src/MiniRP.Desktop` | 內建 ASP.NET Core WebUI 的桌面宿主與平台適配。 ClearScript 提供 V8，平台負責 HTTP、瀏覽器、檔案和工具程序。 |
| `apps/desktop-web` | React 桌面介面。使用同一套工作區命令和流式事件，建置時讀取 Android 的語言與圖示資源。 |
| `apps/android` | Android Studio 工程。Kotlin 和 Compose 頁面、Paging 3、JNI 適配、Javet V8、OkHttp、系統 picker 與 WebView。 |
| `tests/MiniRP.Core.Tests` | HarnessCore、模型協議和外掛端到端測試。 |
| `apps/android/app/src/androidTest` | Compose UI、Paging 和 JNI 整合測試。 |
| `sdk/javascript` | 外掛作者使用的 TypeScript 宣告、URL helper 和 manifest Schema。 |
| `sdk/MiniRP.Plugin.Tool` | 生成憑證、打包、簽名及驗籤命令。 |
| `examples/stream-assets` | 可簽名執行的外掛範例。 |
| `eng` | NativeAOT、桌面和 Android 建置入口。 |
| `assets/branding` | 品牌圖片及圖示來源記錄。 |

在 `sdk/javascript/declarations/` 維護型別宣告，在 `skill-types.mjs` 指定所屬 Skill。修改內建契約後，從儲存庫根目錄執行 `npm run generate --prefix sdk/javascript`，更新 `index.d.ts`、按 Skill 分組的 `skill-types.json` 和 C# 投影。執行 `npm run check --prefix sdk/javascript` 和 Core 迴歸測試驗證契約。

智能體在 HarnessCore 中共用一套會話與工具執行機制。UI 透過 C ABI 收發 JSON 命令和事件，大資源透過獨立的原始位元組傳輸入口交付。外掛宣告由同一個核心解析，Android 與桌面僅提供 V8 和平台 I/O。

Android 由 ViewModel 持有介面狀態，Compose 隨生命週期收集。對話列表用訊息和 Markdown 塊的穩定 key 定位，抽屜使用 Paging 3 從 SQLite 目錄分批讀取。頁面導航使用 Navigation Compose 型別路由，返回手勢由 AndroidX 和 Material3 元件處理。

本機工作區資料、附件、外掛包、憑證與建置產物均由 [.gitignore](../../../../.gitignore) 排除。SDK 原始碼、範例原始碼、依賴鎖檔案和建置配置納入版本控制。

房間檔案格式、舊 JSON 轉換與備份路徑請見[工作區移轉](workspace-identifiers.md)。Android 與 WebUI 如何讀取及自動補齊歷程請見[執行流程](runtime.md)。
