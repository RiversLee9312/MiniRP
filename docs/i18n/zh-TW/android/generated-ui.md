<a id="topic-1"></a>

# Android 互動式回覆

<!-- doc-languages -->
[简体中文](../../../android/generated-ui.md) · **繁體中文** · [English](../../en/android/generated-ui.md) · [日本語](../../ja/android/generated-ui.md) · [한국어](../../ko/android/generated-ui.md) · [Español](../../es/android/generated-ui.md) · [Français](../../fr/android/generated-ui.md) · [Deutsch](../../de/android/generated-ui.md)
<!-- /doc-languages -->

ChatAgent 在 Android 上能按需啟用 `interactive-ui` 技能。技能的說明由實際執行的 OpenUI 元件庫生成。智能體可以主動用 OpenUI 排版，在同一條回覆的任意段落之間插入多個獨立介面。預設在正文直接顯示並接受操作。僅當智能體在起始圍欄寫明 `openui-lang collapsed` 時，該介面才以預覽顯示，點開後面板佔滿可用高度，內容可在面板內捲動。應用隨模型流更新對應的聊天條目。這個流程沿用已配置的模型和流式協議。

PresetAgent 成功儲存新預設後會顯示「回到首頁」卡片。該按鈕返回目前預設的首頁，方便開始新對話。預設智能體或外掛智能體仍在工作時，按鈕保留目前會話並提示使用者等待。

OpenUI 提供佈局、圖表、表格、富文字、表單、滑塊、選擇器、繪圖和本地計算等元件。地圖使用 MapLibre，與可繫結的地點選擇聯動。地圖的可選連線表示地點的順序概覽。模型使用使用者提供或搜尋驗證過的座標與圖片 URL。

聊天 Markdown 和 OpenUI 卡片中的表格都會換行顯示長欄位標題和單元格。列數較多時，可以在表格內部橫滑檢視其餘列。

`$变量` 儲存介面狀態，`@Set` 與 `@Reset` 更新介面，公式和資料篩選在本地求值。使用者觸發 `@ToAssistant` 時，宿主把可讀文字作為使用者訊息，並附上本次表單欄位和顯式上下文。使用 `$变量` 繫結的表單將要提交的值顯式寫入上下文，例如 `@ToAssistant("比较我的方案", {plan: $plan})`。介面程式存入對話，分支時一起保留此前的介面。未提交的輸入和本地狀態在應用本次執行期間快取。

實現位於 `apps/android/genui`。Gradle 用該目錄的 npm 鎖檔案建置 APK 內的靜態資源。聊天、載入狀態和展開面板由 Compose 管理。獨立的 WebView 渲染 OpenUI，載入固定的本地頁面，並透過限定來源的訊息通道接收介面事件。頁面只執行隨 APK 打包的程式碼。允許使用者開啟 HTTPS 連結，地圖需要網路獲取街道底圖。

PluginAgent 可以在釋出前用同一個 WebView 離線渲染自己的草稿卡片，重新讀取診斷、介面文字和控制項，並重放互動。表單和連結操作會記錄在預覽結果中，支援影像輸入的模型還能直接檢視渲染後的 PNG。測試入口見[外掛聯動指南](../plugins/automation.md#topic-4)。

可以用以下請求驗證：

- 「做一個可以調整人數和天數的旅行預算計算機，調整時立即重算總額。」
- 「比較三種方案，用可切換顯示的圖表和表格，最後讓我選一個。」
- 「找出三個適合步行到達的景點，用地圖展示地點，允許點選切換詳情。」

[Open Intelligent UI](https://github.com/thesysdev/open-intelligent-ui) · [OpenUI Lang](https://github.com/thesysdev/openui) · [MapLibre GL JS](https://maplibre.org/maplibre-gl-js/docs/)
