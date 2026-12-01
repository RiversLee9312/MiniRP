<a id="topic-1"></a>

# 外掛開發

<!-- doc-languages -->
[简体中文](../../../plugins/README.md) · **繁體中文** · [English](../../en/plugins/README.md) · [日本語](../../ja/plugins/README.md) · [한국어](../../ko/plugins/README.md) · [Español](../../es/plugins/README.md) · [Français](../../fr/plugins/README.md) · [Deutsch](../../de/plugins/README.md)
<!-- /doc-languages -->

在預設對話裡，可以請 PresetAgent 委派外掛開發。PluginAgent 從[第一次接手草稿](getting-started.md#topic-2)開始，跟著一個值班狀態例子查文件、編輯檔案和測試 Action。在自己的編輯器中開發，請從[本地環境和範例](getting-started.md#topic-5)開始。

涉及多個智能體、狀態和卡片時，參考[完整聯動範例](automation.md)。已有原始碼時，看[打包、安裝與除錯](packaging.md)。釋出後，從[真實入口驗證已部署的外掛](packaging.md#topic-6)。

<a id="topic-2"></a>

## API 參考

- [執行時、清單與事件](runtime.md)介紹執行順序、權限和宿主事件。
- [本地化](runtime.md#topic-6)涵蓋清單翻譯、呼叫語言和執行時文案。
- [Actions、Assets 與平台 I/O](actions-assets.md)涵蓋跨外掛事件、分塊資源、網路和檔案選擇。
- [Harness API](harness.md)涵蓋預設、聊天、房間、角色會話和模型請求。
- [資料庫與結構化狀態](state.md)涵蓋作用域、修訂、只讀投影和 OpenUI 卡片。
- [技能與設定](skills-settings.md)涵蓋智能體工具、Asset 回傳值和設定宣告。

[SDK 型別](../../../../sdk/javascript/index.d.ts) · [清單 Schema](../../../../sdk/javascript/manifest.schema.json) · [預設設計](../presets/README.md)
