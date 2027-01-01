<a id="topic-1"></a>

# 外掛開發

<!-- doc-languages -->
[简体中文](../../../plugins/README.md) · **繁體中文** · [English](../../en/plugins/README.md) · [日本語](../../ja/plugins/README.md) · [한국어](../../ko/plugins/README.md) · [Español](../../es/plugins/README.md) · [Français](../../fr/plugins/README.md) · [Deutsch](../../de/plugins/README.md)
<!-- /doc-languages -->

從[外掛與 Skill](foundations.md)開始，宣告外掛 Skill 、設定存取規則並探索 Skill。請參閱 [Library 與容器檔案](library.md)以瞭解儲存、授權、交易和索引。

所有公開的 Action、Hook 和事件都必須由 Skill 匯出，即使使用者只有其他外掛。註冊的本機處理函式預設為私有。探索、呼叫或傳送事件時，宿主都會檢查 Skill 的存取權限。

在預設對話中告訴 PresetAgent 你想建立或修改哪個外掛。PresetAgent 會用 `PluginDev` 管理草稿。從[在預設的外掛專案中開發](getting-started.md#topic-2)開始，跟著一個值班狀態例子查文件、編輯檔案和測試 Action。在自己的編輯器中開發，請從[本地環境和範例](getting-started.md#topic-5)開始。

涉及多個智能體、狀態和卡片時，參考[完整聯動範例](automation.md)。已有原始碼時，看[打包、安裝與除錯](packaging.md)。釋出後，從[真實入口驗證已部署的外掛](packaging.md#topic-6)。

## 內建 Skill

[內建 Skill 索引](host-skills.md)列出每項 API 的用途、權限和文件 Library。在應用程式中可以從 `api.Storage.getLibraryAssetURL("manual", {})` 的 `skills` 主題進入。

<a id="topic-2"></a>

## API 參考

- [執行時、清單與事件](runtime.md)介紹執行順序、權限和宿主事件。
- [本地化](runtime.md#topic-6)涵蓋清單翻譯、呼叫語言和執行時文案。
- [Actions、Assets 與平台 I/O](actions-assets.md)涵蓋跨外掛事件、分塊資源、網路和檔案選擇。
- [Harness API](harness.md)涵蓋預設、聊天、房間、角色會話和模型請求。
- [資料庫與結構化狀態](state.md)涵蓋作用域、修訂、只讀投影和 OpenUI 卡片。
- [技能與設定](skills-settings.md)涵蓋智能體工具、Asset 回傳值和設定宣告。

[SDK 型別](../../../../sdk/javascript/index.d.ts) · [清單 Schema](../../../../sdk/javascript/manifest.schema.json) · [預設設計](../presets/README.md)

- [Code Mode 執行指南](codemode.md)

- [MiniRP 內建外掛 SDK](sdk.md)
