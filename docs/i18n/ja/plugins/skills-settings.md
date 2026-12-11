<a id="topic-1"></a>

# スキルと設定

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · **日本語** · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

スキルの宣言は `{name, title?, description, agents, instructions?, tools?, hooks?}` です。複数のツールを持つことも、指示だけを提供することもできます。各ツールは所属スキルの `tools` に宣言します。`agents` には `chat`、`env`、`preset`、`search`、`fetch`、`temporary` を指定できます。組み込み base は `plugin` にもスキルを提供します。ツールの宣言は `{name, title?, description, parameters, handler, returnType?, presentation?}` で、`parameters` は最上位が `type:"object"` の JSON Schema、`handler` は自パッケージの Hook URL です。モデルから見える名前は `plugin_<id>_<name>` で最大 64 文字、同一プラグイン内で一意です。

スキルとツールにはユーザー向けの `title` を設定できます。`i18n.locales` で `/skills/0/title` または `/skills/0/tools/0/title` によりタイトルを翻訳します。モデル呼び出し、Action、アーカイブには安定した `name` を使い続けます。

最初にスキルの説明が表示されます。`activate_skill` で有効にしてから、次のモデルリクエストでツールを呼び出せます。ホストは宣言先の Action に `event.name = "skill.tool"` と `skill`、`tool`、`arguments` を渡します。プラグインから `actions.invoke` で同じ URL を呼ぶと `actions.invoke` イベントになり、通常の Action 権限が適用されます。`skills[].hooks` は `skill.activated`、`turn.started`、`turn.finished`、`tool.started`、`tool.finished` をバインドでき、コールバック値はすべて自パッケージの Actions Hook URL です。

Code Mode は既定で有効です。基本システムプロンプトに使い方が含まれ、最初のリクエストから `exec` で新しい V8 環境で JavaScript を実行できます。`activate_skill({names: ["skill-id"]})` は複数のスキルの説明を読み込み、次のリクエストから各ツールを `exec` で使えるようにします。`skills[skillId][toolName](args)` と `inspect_skill(skillId)` は Promise を返します。詳細は組み込みの Code Mode ライブラリを参照できます。

`returnType` の既定は `"json"` です。`"asset-url"` の場合、ハンドラーは Asset URL の文字列または文字列配列（例：`return [api.assets.url("report"), api.assets.url("cover")]`）を返します。ホストは各リソースへのアクセスを検証し、呼び出し元のエージェントセッションに権限を与えます。読み取りのたびに署名、可視性、プリセットのスコープを再確認します。

メッセージの添付とツールのリソースは Asset URL でエージェントに渡ります。添付の URI は `minirp://assets/minirp.attachments/<id>` の形式です。モデルは `assets` を有効化するか、URL をそのまま他のツール引数に渡せます。受信ツールは `api.assets.open(url)` または `api.assets.read(url)` で読みます。ワークスペースの添付や転送されたリソースの権限は今回の呼び出しに限ります。ツールは `returnType: "asset-url"` を宣言し、渡された URL を同じエージェントに返せます。

ホストはセッションの能力に応じてツールを公開します。Asset URL を返すツールは Asset を読めるセッションに、カード生成ツールは表示に対応する Chat、Env、Preset セッションに公開します。呼び出し時にはインストール状態と現在のプリセットでの可用性を再確認します。

- `view_url_metadata` は URL のパッケージ名、リソース ID、出所、MIME 型、既知のバイト数、変更を監視できるかどうかを調べます。
- `watch_asset({url})` は現在のセッションに読み取り権限があり `listenable: true` を宣言した Asset を購読し、宣言済みイベントソースを返します。解除は `unwatch_asset({url})` です。
- `grep` は生テキストまたは添付ハンドラーの抽出テキストを検索します。`pattern` は既定で ripgrep の正規表現、`literal: true` はリテラル一致です。行番号、一致した列、前後の行を返します。`from_line` は 1 起点で、`next_line` から続きを検索できます。
- `raw_grep` は生バイトを検索します。一行 32 バイトまで、各バイトを空白で区切り、8 バイトごとに ` | ` でグループ化します。正規表現は一行の HEX 表示にマッチします。`literal: true` は `50 4B 03 04` のような入力を連続バイトとして扱い、行やチャンクの境界をまたげます。`from_offset`、`next_offset`、`match_offset` は 0 起点の生バイト単位です。
- 画像は `view_image`、音声全体は `view_video`、動画全体は `view_audio` で確認します。動画全体は Gemini のメディア入力で送ります。
- `view_video_frame` は `start_ms` で動画フレームを取得します。`view_video_audio_clip` は `start_ms` と `duration_ms` で音声トラックを取得し、既定では先頭から 10 秒、1 回最大 30 秒です。`view_pdf_page` は 1 起点の `page` を指定してページを描画します。
- `view_pdf_metadata`、`view_image_metadata`、`view_video_metadata` はそれぞれ PDF、画像、動画のファイル属性を返します。フィールドはプラットフォームとファイルで取得可能な属性によります。

どちらの検索ツールも `context` で前後それぞれ最大 5 行を取得できます。`limit` は既定 20 行で、結果には出力長の制限もあります。`pattern: "^"` でテキストや HEX を順に閲覧できます。

画像、動画フレーム、PDF ページ、OpenUI のカード画像は長辺 4096 ピクセルまでです。任意の `viewport: {x, y, width, height}` は元画像の左上を原点とし、画像、フレーム、カードは元のピクセル、PDF はページポイントを使います。先に領域を切り抜くか直接描画してから出力サイズを制限します。`source_width` と `source_height` は切り抜き前の範囲を示します。PDF 全ページのプレビューは 1400 ピクセル、選択領域は 4096 まで描画できます。カードの既定画像は小さいプレビューサイズを使います。

`assets` は現在のセッションに許可された書き込み可能 Asset を変更します。サードパーティ製プラグインは署名マニフェストに `writable: true` を宣言し、編集は現在のプリセットのコピーに反映します。調査 Asset の編集は現在の分岐の版を更新します。

`assets` を使えるセッションは一時セッションも含めてリソースを購読でき、購読はセッションごとに保存します。[Asset の変更イベント](actions-assets.md#topic-5)に従い、次のモデルリクエスト前に通知します。リクエスト間の複数の変更は最新にまとめます。配信時に権限とプリセットのスコープを再検証し、待機中なら次のリクエストで通知します。

`search` は `search` と `open_url` を、検索を委任する ChatAgent および EnvAgent、PresetAgent、PluginAgent に提供します。`search-full` はさらに `real_search`、`real_fetch`、`virtual_search`、`cache_page`、`cache_search_results` を提供し、検索を委任しない ChatAgent、SearchAgent、BrowserAgent が使います。一ターンにはどちらか一方だけを割り当てます。SearchAgent は `search-workflow` で呼び出し元に結果を提出し、自分で検索する ChatAgent は結果をキャッシュして回答を続けられます。

BrowserAgent は `browser` で移動、アクセシビリティツリーの確認、ページ操作、Markdown 収集を行います。取得タスクは `browser-fetch-workflow` の `finish_fetch`、検索結果タスクは `browser-search-workflow` の `finish_search` を使い、どちらも `fail_request` を提供します。

永続セッションは `assets` の有効化後にセッション所有ファイルも管理できます。`create_asset` にファイル名と任意の MIME 型を指定し、UTF-8 テキスト、許可済み Asset URL、空の内容から書き込み可能ファイルを作成します。`list_assets`、`rename_asset`、`delete_asset` で管理し、`text_edit`、`bin_patch`、`container.import_asset` で内容を更新します。返信では `[下载报告](minirp://assets/minirp.agent/<uuid>)` に作成時の実際の URL を入れて共有できます。リンクは公開時のファイル名と版を保持します。

`text_edit` は `old_string` を正確に置換し、重複時にはより広い文脈または明示的な `replace_all` が必要です。`bin_patch` は `offset` で `old_hex` と照合してから `new_hex` を書き込みます。書式は `raw_grep` の空白と `|` 区切りを使います。二種類の書き込み可能 Asset の対応する版はセーブから復元できます。

各表示ツールは `url` を受け取ります。対応モデルにはメディアを送り、返された `sample_url` は次のツール引数に使えます。ホストはモデルの入力モダリティ宣言とプロトコルの制限を使い、宣言がなければプロトコルが対応する型に従います。サンプリングには Android でシステムコンポーネント、デスクトップで PATH 上の Poppler の `pdftoppm`、`pdfinfo` と FFmpeg の `ffmpeg`、`ffprobe` を使い、メタデータも読みます。

現在のモデルが画像または音声を受け取れず、対応する説明用モデルを設定している場合、表示ツールは `source_url` とテキストの `description` を返します。

<a id="topic-3"></a>

## ツールトレースの表示

`skills[].tools[]` に `presentation` を追加すると Android と WebUI のツールトレースに読み取り専用 OpenUI カードを表示できます。`arguments` と `result` は引数と結果のカードをそれぞれ指定し、一方だけでも構いません。値は同じ署名マニフェストの最上位 `cards` にある `id` です。返信用とは別のカードを宣言できます。トレース用カードには `state` を指定しません。

たとえば `report` ツールで `"presentation": {"arguments":"report-input", "result":"report-output"}` を宣言し、同じマニフェストに対応するカードを宣言します。

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` は今回の引数または結果です。JSON として解析したオブジェクト、配列、数値、真偽値、文字列、`null` を渡します。テキスト結果は文字列になります。例では引数に `line`、結果に `value.line` が含まれます。
- `$tool` はホストが与える完全なツール名（例：`plugin_room-status_report`）。`$phase` は `arguments` または `result` です。
- `$title` は現在の言語で解決したタイトルで、そのまま表示できます。`$locale` は今回の表示リクエストの言語タグで、省略時は空文字列です。
- カードで `labels` を宣言すると `$labels.<key>` で翻訳済みのフィールド見出しとヒントを読めます。通常返信のカードも同じ[カードのローカライズ契約](state.md#topic-4)を使います。
- トレース用コンポーネントには `Badge`、`Card`、`Chart`、`Col`、`Divider`、`Row`、`Table`、`Text`、`Title`、`ToolFacts` があります。読み取り専用ページではアクションを無効化し、CSP がネットワーク、画像、Asset、Worker をブロックします。純粋な式で表示値を計算できます。引数と結果はデータとして渡し、署名したカードの OpenUI プログラムを固定してください。
- モデルには従来のツール定義と戻り値を渡し、原文の引数と結果はコピーできます。未宣言、カード利用不能、描画失敗、ツールエラー、表示上限超過の場合は元のテキストまたは JSON を表示します。

実際のチャットから呼び、トレースを展開して引数、結果、原文コピーを個別に確認します。エラーや描画不能のカードでも原文が読めてコピーできること、狭い画面やスマートフォンで長いフィールドが読めることを確認します。完全なマニフェストは[ターミナルの状態サンプル](../../../../examples/room-status/plugin/manifest.json)にあります。

`ToolFacts(rows, status, note, more, less)` は読み取り専用トレース用で、`{label, value, mono?}` 形式のフィールドを最大 18 個指定できます。見出しと値はプレーンテキストで、`mono` で値を等幅にできます。テキストは選択でき、長いフィールドは個別に展開できます。`status` と `note` は空なら非表示、`more` と `less` は展開・折りたたみの文言です。カードの `$labels` で翻訳できます。

<a id="topic-4"></a>

## 設定

`settings.get({key})` は `settings` 権限を必要とし、自パッケージが宣言した値保持ノードを読み、文字列、真偽値、または既定の `null` を返します。書き込みはホストが行い、変更時に自パッケージの `settings.changed` が発生します。

<a id="topic-5"></a>

### Secret Storage

署名マニフェストの `permissions` に `secrets` を宣言します。通常設定には鍵 ID を保存し、実行時に `api.secretStorage` で鍵の値を読みます。ID は 1～128 文字の ASCII 小文字、数字、ハイフンです。

- `getSecret(id)` は文字列を返し、ID がなければ `null` を返します。
- `setSecret(id, secret)` は最大 16 KiB の UTF-8 文字列を書き込みまたは置換します。
- `listSecrets()` は保存済みの鍵名を ID 順に返します。
- `deleteSecret(id)` は指定した鍵を削除し、繰り返し実行しても安全です。

呼び出しは非同期です。鍵はワークスペース、パッケージ名、署名 ID で分離し、プリセットのスコープに従います。草稿からインストール済みプラグインの鍵にはアクセスできません。鍵はローカルに保存し、プリセット・セッションのエクスポートから除外します。値は認証時にだけ読み取ります。ツールや Action の結果と通常ログには操作に必要な機密性のない情報だけを含めてください。

```js
const id = await api.settings.get({ key: "credential" });
const token = typeof id === "string" && id ? await api.secretStorage.getSecret(id) : null;
```

Base の検索・取得設定も同じストレージを使い、サービス名を鍵 ID にします。Windows は現在のユーザーの DPAPI、Android は Android Keystore、Linux はユーザー専用設定ディレクトリ内の鍵による暗号化を使います。

Android とデスクトップは HarnessCore 組み込みの同じ `minirp.base` 設定宣言を使います。グループ、ページ順、取得オプション、ライセンスはこの宣言で提供します。モデル、プロバイダー、プラットフォーム専用設定はリンクから各ホストのエディターを開きます。

| ノード `type` | フィールドと動作 |
| --- | --- |
| `group` | `items` で同じ見出し配下の子ノードを宣言します。 |
| `page` | `items` で独立して開けるサブページを宣言します。 |
| `boolean` | `default` は真偽値で、スイッチを表示します。 |
| `choice` | `options:[{value,title}]`、項目数は 1～20。`default` で既定値を指定できます。 |
| `text` | `default` は文字列、`multiline:true` で複数行にできます。最大 16000 文字。 |
| `link` | `url` は Actions Hook URL。クリックすると Action を配信します。 |
| `markdown` | `content` には MIME 型 `text/markdown` の Asset ID を指定します。`markdown` にインラインテキストも指定できます。Android の読み込み上限は 256 KiB。 |
| `openui` | `assetUrl` は自パッケージが宣言した `text/plain` Asset を指します。静的・動的リソースを読み込み、一覧内に OpenUI を描画します。マニフェストが保持するのはリソースのアドレスのみです。 |

各ノードの `key` はパッケージ内で一意にし、Markdown 以外は `title` も指定します。[マニフェストのローカライズ](runtime.md#topic-6)でタイトル、説明、インライン Markdown、選択肢の見出しを翻訳できます。既存の `titles` 言語マッピングも使えます。各グループは最大 50 項目、ネストは 5 段までです。ホスト内部の設定バインディングは組み込みプラグインに限ります。

Android は任意の `icon` で設定アイコンを表示できます（例：`"icon": "minirp://assets/example.minichat.roomstatus/settings-icon"`）。URL は自パッケージの `assets` に宣言した PNG、JPEG、WebP で、非公開 Asset も使えます。静的・動的どちらもホストの Asset ストリームとスコープ検証を通り、Android は最大 256 KiB 読み込みます。

OpenUI 設定項目は Asset のスコープと可視性に従います。ホストはカードに文字列状態の `$appPlatform` と `$appVersion` を渡し、アプリのプラットフォームとバージョンを表示できます。
