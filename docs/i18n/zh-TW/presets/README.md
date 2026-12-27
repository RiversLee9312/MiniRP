<a id="topic-1"></a>

# 預設

<!-- doc-languages -->
[简体中文](../../../presets/README.md) · **繁體中文** · [English](../../en/presets/README.md) · [日本語](../../ja/presets/README.md) · [한국어](../../ko/presets/README.md) · [Español](../../es/presets/README.md) · [Français](../../fr/presets/README.md) · [Deutsch](../../de/presets/README.md)
<!-- /doc-languages -->

選擇「建立預設」後，PresetAgent 會先問你想體驗什麼。你可以給一個想法、一段開場或幾條已經確定的規則。它會逐項確認對話方式和搜尋偏好，並把名稱、世界設定、角色、初始聊天和智能體指令寫進預設。

- [對話方式與房間](modes.md)對比單角色、群像和桌遊主持。
- [網頁搜尋](search.md)解釋預設搜尋開關、統一查證方式和角色視角。
- [世界與外掛聯動](workflows.md)把對話、事件、規則和狀態卡組合成完整體驗。

- [和使用者一起製作預設](preset-creation.md)

- [寫出自然的角色對白](roleplay-dialogue.md)

## 匯入與升級

匯入角色卡時，先確認開場和角色口吻。旁白、GM 裁決和幕後世界交給 EnvAgent。匯入帶 Copilot 的群像時，把不同場景和交流範圍拆成同一房間內的多條聊天，讓同一人物在各處延續自己的記憶。

舊存檔格式會在啟動時自動遷移。若預設還需要人工檢查，點「升級預設」進入預設編輯器。空輸入框會預填可修改的提示，既有草稿會保留。送出後，PresetAgent 會檢查範本和相依項目，自行開啟受影響的外掛草稿，並在修復時保留原本的套件識別碼、簽署者、作用域及部署記錄。舊版 `PluginAgent` 工作程序僅保留為唯讀歷史。通過驗證後再開始新聊天。遇到缺失素材或簽名時，請保留舊專案和存檔，提供缺失的原始檔，勿將金鑰發進聊天。
