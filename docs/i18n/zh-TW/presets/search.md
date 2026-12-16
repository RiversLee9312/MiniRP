<a id="topic-1"></a>

# 智能體搜尋

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · **繁體中文** · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · [Français](../../fr/presets/search.md) · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 智能體搜尋是什麼

開啟後，聊天角色需要查東西時，會把查詢交給一個專門負責查資料的智能體。它可以查真實網頁，也會按預設的設定整理已經確認的資料和世界裡能找到的資訊，再把結果交給角色。例如你在一座虛構港口查停航時間，角色拿到的是它能搜到的通告，使用者不必跟著檢視每一步。群像裡，每個角色有自己的搜尋會話。為群像配置預設時，繼續讀 `rooms` 主題中的人物生命週期、Chat 關係和外掛狀態約定。

關閉後，聊天角色自己決定怎麼搜、怎麼看網頁、怎麼核對資料。少一道分工，角色也會直接承擔研究和設定的一致性。兩個選項都能查網頁，開關決定的是誰負責查和整理。具體能否瀏覽網頁還取決於網路和已配置的搜尋或抓取服務。

如果你希望角色維持視角、世界資料逐步浮現，或者研究流程比較複雜，可以開。如果你希望一個主持人直接處理規則查詢，或者對話不太需要搜東西，可以關。PresetAgent 應先問你的偏好，再寫配置。

<a id="topic-3"></a>

### 配置分工

- `templates/chat.library → template → root → instructions` 寫角色或主持人的行為、表達方式、可以做的決定和與玩家的邊界。
- `templates/search.library → template → root → instructions` 寫證據的範圍、可信度和呈現方式。單角色強調它能接觸的來源，群像強調角色視角和聊天邊界，桌遊強調規則、變體和場景資料的區別。
- `world.summary`、`world.rules`、`canon` 和階段策略用來記錄世界設定。開啟智能體搜尋時，給聊天角色的自訂指令要從角色視角寫。把幕後設定放在世界和搜尋配置裡。
- 對話先確定體驗，再確定初始角色、聊天和開場。PresetAgent 可以在最後簡短複述，等使用者確認後完成建立。
