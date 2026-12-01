<a id="topic-1"></a>

# 工作區標識與舊檔遷移

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · **繁體中文** · [English](../../en/project/workspace-identifiers.md) · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · [Español](../../es/project/workspace-identifiers.md) · [Français](../../fr/project/workspace-identifiers.md) · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

核心為每個 Preset、Room 和 Chat 分配小寫 UUID。普通對話的 Room 和 Chat 共用 UUID。群像每個 Room 有自己的 UUID，內部各條 Chat 在建立時也各自獲得 UUID。外掛透過 [Harness API](../plugins/harness.md) 或 Environment 獲取實際 ID。名稱和角色標籤用於顯示與搜尋。

舊版工作區首次啟動時，宿主在開啟目錄資料庫、會話和外掛前遷移。遷移計劃儲存在工作區的 `identity-migration.json`，完成後會標記。宿主移動會話檔案與 SQLite 恢復檔案，更新分支、預設會話、世界、作用域、卡片與訂閱的已知引用，並從遷移後的記錄重建列表索引。改寫前的 JSON 儲存在 `identity-backup/`。重新啟動會繼續未完成的計劃。

宿主能識別並遷移它管理的儲存位置和欄位。外掛業務資料如果自己儲存了舊 ID，作者可以透過列表介面或目前事件上下文重新取得 UUID，再更新業務條目。遇到同名資料庫衝突或無法確定歸屬時，宿主會保留原檔案，歸屬由外掛作者結合資料恢復。
