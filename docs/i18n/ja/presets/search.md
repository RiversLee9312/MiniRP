<a id="topic-1"></a>

# ウェブ検索

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · [English](../../en/presets/search.md) · **日本語** · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · [Français](../../fr/presets/search.md) · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## ウェブ検索の仕組み

プリセット共通の `search_enabled` はプリセット全体で使うウェブ検索の唯一のスイッチで、既定では有効です。有効にすると、チャットの人物、EnvAgent、PresetAgent は統一された `Search` スキルで実際のウェブページを調べられます。検索と取得の設定およびキャッシュを共有し、別の検索エージェントへ委任しません。無効にすると `Search` スキル、`search`、`openUrl` は使えなくなりますが、既存の検索キャッシュは Room またはプリセット単位で引き続き読め、有効に戻すと再利用できます。

検索は設定済みの検索 API（DeepSeek、Tavily、Exa、Brave Search）にのみ問い合わせ、未設定または失敗した場合は Mwmbl のキー不要な検索 API を試します。ホストはクエリを書き換えず、ローカルブラウザーで検索エンジンを操作しません。`search({query, limit?})` は完全な結果レコードを返し、`limit` は最大件数です（1〜50、既定 8）。実際の件数はこれより少ないことがあり、Tavily と Brave Search は 1 回のリクエストで最大 20 件を返します。結果とページ本文は読み取り専用の `searchCache` Library と管理対象 Asset に書き込まれ、Agent やプラグインはキャッシュを直接書き込めません。

`openUrl({url, backend?})` はページの Markdown を読み取ります。既定の `auto` はまずキャッシュを再利用し、ホストの取得方針に従って設定済みの取得 API（DeepSeek、Tavily、Exa）を呼びます。API が失敗した、空の本文を返した、または切り詰めを明示した場合に限り、モデルを使わないローカルブラウザーへフォールバックします。`backend` で `api`、`local`、`api_then_local` を明示できます。ローカルブラウザーはページの JavaScript を実行して本文全体を取得し、モデルによるクリック、スクロール、検索エンジン操作、本文の捏造は行いません。ローカル取得は本文 DOM と同一オリジンの埋め込みフレームが安定するまで一定時間だけ待機します。読み取れない埋め込みフレームは `partial`、待機タイムアウトは `unknown` となり、完全とは扱いません。デスクトップ版はローカルページ取得に隔離ブラウザープロファイルを使用します。Android は現在隔離ブラウザープロファイルを提供しないため、自動取得は API のみを使用し、明示的な `local` を拒否します。デスクトップ版のローカル本文抽出は Defuddle 0.19.13 でテンプレートのノイズを取り除き、GFM テーブル、絶対リンク、長い本文全体を保持します。同一オリジンの埋め込みフレームの本文は結果の末尾に追加されます。

PresetAgent はプリセット作成時にウェブ検索を許可するか尋ね、選択を `preset.library` の真偽値 `search_enabled` に保存します。明確な選択や委任がある場合はそのまま採用し、未決の場合だけ尋ねます。旧プリセットの `agentic_search` は true でも false でも検索を許可していたため、読み取り時に `search_enabled = true` へ移行し、元ファイルのバックアップを残します。

<a id="topic-3"></a>

### 設定の範囲

- `templates/chat.library → template → root → instructions` に、人物やゲームマスターの振る舞い、話し方、決められること、プレイヤーとの境界を書きます。
- 検索結果とページは外部の証拠です。世界設定は `world.summary`、`world.rules`、`canon`、段階方針に記録します。チャットへの指示は人物の視点で書き、舞台裏の設定は世界とプリセット設定に残します。
- `search_enabled` はプリセット全体で共有する唯一のウェブ検索スイッチで、役割や会話モードごとに委任しません。無効にしても既存キャッシュは読め、有効に戻すと検索を再開できます。
