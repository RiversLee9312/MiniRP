<a id="topic-1"></a>

# Actions、Assets、プラットフォーム I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · **日本語** · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

プラグインは Action URL で呼び出しの入口を、Asset URL でリソースを提供します。Skill がモデルに公開するツールは宣言済みの Action URL を参照できます。プラグインからその URL を直接呼ぶと通常の Action 権限が適用されます。

<a id="topic-2"></a>

## Actions

- Hook URL は `minirp://hooks/<packageName>/<id>` です。
- イベントソース URL は `minirp://hooks/<packageName>/<id>` です。宣言したパッケージだけが発行できます。

MiniRP は `minirp://` URL を生成します。旧署名パッケージ内の `minichat://` 形式も使え、Actions はどちらの形式でも同じイベントソースに照合できます。サードパーティ製パッケージの識別には引き続き `packageName` と証明書を使います。
- 購読側と呼び出し先はそれぞれの権限で動きます。ホストが `event.sender` に呼び出し元のパッケージ名を設定します。`event.url` は今回の Hook またはイベントソース URL で、`event.name` はそれぞれ `actions.invoke` または `actions.publish` です。
- バイナリは `event.assets` の名前付き URL 参照で渡します。受信側が URL を開く際に自身の ID でアクセス権を検証します。通常の JSON Hook の引数は各ホストのイベント構造に従います。

| API | 引数と結果 |
| --- | --- |
| `actions.invoke({url, assets?})` | 自身または他のプラグインが宣言した Hook を起動します。`{accepted:true}` はキューへの受理を示します。対象が使用不能、URL が不正、アクセス権不足、キュー満杯の場合は拒否します。 |
| `actions.publish({url, assets?})` | 自身が宣言したイベントを発行します。`{accepted:true, subscribers}` を返し、数は正常にキューに入った購読者数です。 |
| `actions.publishOutput({text, name?, mime?})` | Skill ツールの Action からテキスト結果を公開します。Unicode コードポイント 8192 個までは `{output}`、超過時は `{asset_url, size, instruction}` を返します。既定のファイル名は `tool-output.txt`、型は `text/plain` です。 |
| `assets` 引数 | `{report:"minirp://assets/com.example.notes/report"}` の形で、呼び出しごとに名前付き URL を最大 16 個渡せます。 |
| プラットフォーム Action | 組み込み設定から `minirp://hooks/minirp.app/language`、`providers`、`models`、`plugins` を開けます。ルーティングはクライアントが行います。 |

Actions は非同期配信です。返答が必要なら二つ目の Hook またはイベントソースをプロトコルに定め、まずデータ Asset を公開してから URL を受信者に渡します。ネストした転送は 8 段までです。

<a id="topic-3"></a>

### 長いツール出力

ページ本文、コマンドログ、生成したレポートを `api.actions.publishOutput` に渡します。結果は終了コード、タイトル、出典 URL などの要約フィールドとまとめられます。一時 Asset は完全な UTF-8 本文を最大 128 MiB 保持し、このエージェントセッションだけが読めます。7 日後にホストが回収します。エージェントは `assets` で検索し、返信にダウンロードリンクも載せられます。ユーザーに共有済みのリンクは公開時点のファイルを保持します。

```js
return {
  source: page.url,
  ...await api.actions.publishOutput({
    text: page.markdown,
    name: "webpage.md",
    mime: "text/markdown",
  }),
};
```

バックグラウンド操作は許可済みの出力 Asset URL と `db_key` を先に返せます。`running`、`failed`、`success` で状態を示し、出力を書き終えてから更新します。エージェントは `db_watch` でキーを購読し、`db_read` で現在の状態を読みます。プラグイン独自の進捗は Skill の `stateEntries` に項目を宣言すると監視可能な会話 DB の投影が得られます。

<a id="topic-4"></a>

## Assets

Asset URL は `minirp://assets/<packageName>/<id>` です。マニフェストの各項目に `id`、`type`、`mimeType` と任意の `accessibility` を指定します。

- `type: "file"` には ZIP 内の `path` を指定します。ホストは検証済みのエントリを読み、URL をファイルパスとして解釈しません。パスは ASCII 英数字、ピリオド、ハイフン、アンダースコア、区切りの `/` のみで、各セグメントは空にできません。
- `type: "dynamic"` は自パッケージの Actions `handler` URL です。ハンドラーが受け取る `asset.requested` には `url`、`request`（読み取り引数）、`sender`（呼び出し元パッケージまたはホストの `null`）、添付プレビュー時の `attachment` が入ります。`Uint8Array`、`ReadableStream<Uint8Array>`、またはそれらの Promise を返します。
- 既定の `private` は所有プラグインとホストのみがアクセスできます。`protected` は同一の X.509 証明書で署名したパッケージにも許可し、`public` は他のプラグインも読み取れます。同じパッケージ名、証明書サブジェクト、公開鍵では同じ証明書フィンガープリントの検証を代替できません。

<a id="topic-5"></a>

### Asset の変更を購読する

Asset 宣言で `listenable: true` を設定し、`changeEvent` を自パッケージの `actions.events` に宣言した Event URL に向けます。Asset ごとに専用の変更イベントソースを使います。購読側は `actions.subscriptions` でこの Event URL を自身の Hook URL に結び付けます。所有者も同様に購読できます。

```json
{
  "actions": {
    "events": ["notes-changed"],
    "handlers": { "refresh": "refresh" },
    "subscriptions": {
      "minirp://hooks/com.example.notes/notes-changed": "minirp://hooks/com.example.notes/refresh"
    }
  },
  "assets": [{
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": "minirp://hooks/com.example.notes/notes-changed"
  }]
}
```

書き込み可能な Asset の新しい版を正常にコミットすると、ホストが `asset.changed` を配信します。動的 Asset の所有者はデータ更新後に `await api.assets.notifyChanged(api.assets.url("summary"))` を呼べます。手動通知は宣言済みの動的 Asset に限り、このイベントソースのイベントはホストが生成します。

Hook は `url`、`source`、`sender`、`assets.asset`、`reason` を受け取ります。書き込みの理由は `write` で、新しい内容の `size` を伴います。動的通知の理由は `invalidate` です。イベントに含まれる URL は該当プリセットの最新内容に解決されます。変更時のプリセットと言語で、そのプリセットの読み取り権限を持つ購読者だけに配信します。有界キューが満杯ならその購読者への通知をスキップします。`notifyChanged` は受理された購読者数を返します。

<a id="topic-6"></a>

### 動的テキストを公開して読む

例の `com.example.notes` をマニフェストの `packageName` に置き換えます。`actions.handlers` に `"summary": "summary"` を宣言し、次の `assets` 宣言を追加します。

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/com.example.notes/summary"}
```

入口にハンドラーを登録します。ホストは `api` を第 2 引数として渡します。補助モジュールでも `api` を引数として受け取れます。

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.text.encode("Ready");
    },
};
```

公開後、担当の PluginAgent が `assets` を有効化し、`grep` で `minirp://assets/com.example.notes/summary` を開いて `Ready` を照合します。読み取りは現在のプリセットにインストールされたハンドラーを実行します。プロジェクトの自己検査から利用できるのは、このプロジェクトがインストールした公開リソースだけです。

| API | 引数と結果 |
| --- | --- |
| `assets.url(id)` | 自パッケージのリソース URL を同期生成します。ID の構文が不正なら例外を送出します。 |
| `assets.open(url, options?)` | `{mimeType, length, body}` を返します。長さが不明なら `null`、`body` は WHATWG 読み取り可能バイトストリームです。既定 reader、BYOB reader、非同期反復、キャンセルに対応し、消費・解放・キャンセルは呼び出し側が行います。 |
| `assets.read(url, options?)` | `{mimeType, bytes:Uint8Array}` を返します。小さいリソース向けで最大 8 MiB です。それ以上は `open` を使います。 |

エージェントは許可済み Asset URL をスキルのツールに渡せます。この場合 `assets.open` と `assets.read` は今回の引数で渡したワークスペースの添付や他のツールのリソースも開けます。ホストは開く際に元の権限を再確認します。詳細は[スキルの文書](skills-settings.md)にあります。

許可済み Asset に Markdown 返信からリンクすると、タップでシステムの保存画面が開きます。OpenUI の `Link` と `@OpenUrl` も同様にダウンロードでき、`Image` は PNG、JPEG、GIF、WebP、AVIF などのラスター画像を読み込めます。読み取りは該当返信またはカードに限定されます。セッションで作ったファイルと共有したファイルの版は Room またはセーブと一緒にエクスポートされます。

`search` と `search-full` は取得ページや検索項目の非公開 Asset URL を提供します。本文は Markdown、項目は JSON で、どちらも `assets` で表示・編集できます。権限は現在のセッションがツール結果から受け取り、分岐はスナップショットの版を使います。仮の候補は調査ターンのみ有効で、キャッシュ済みのリソースは Room やプリセットのセーブに含まれます。ホストは本文を内容ハッシュで保存し、インポート時に検証します。

<a id="topic-7"></a>

## プリセットのチャット背景

プリセット所有の署名済みプラグインで画像、GIF、短い動画を Asset として宣言します。マニフェストの `presetId` をプリセット UUID に一致させ、スコープにそのプリセットを含めてください。プリセット担当エージェントは `preset-editing` の `list_chat_backgrounds` でリソースを探し、`configure_chat_appearance` で背景に設定します。一般的な形式は PNG、JPEG、WebP、GIF、MP4、WebM です。動画は消音でループします。

プリセットは `appearance` に保存されます。`background_url` は宣言済み Asset URL、`background_blur` は既定で有効、`theme_color` は `#RRGGBB` で背景由来のテーマ色を上書きできます。アニメーション画像と動画はプレビューのフレームから色を取得し、再生中は色を維持します。`background_url` または `theme_color` に空文字列を渡すと対応する値を消去します。背景のぼかしは Android 12 以降に対応します。チャットは明暗テーマに応じて背景の明るさも調整します。背景リソースは所有プラグインと一緒にエクスポートされます。

メインの Asset に `backgroundVariants` を追加し、`square`、`landscape`、`portrait` に同じプラグイン内の Asset ID を指定して画面比率ごとの背景を用意できます。三つは任意です。表示領域に合わせて切り替え、縦横が近ければ正方形、該当なしならメインを使います。`list_chat_backgrounds` はメイン Asset の `variants` に各 URL を列挙します。`background_url` は常にメイン Asset URL を保存し、参照する画像もプラグインに同梱します。

```json
{
  "assets": [
    {
      "id": "harbor",
      "type": "file",
      "path": "harbor-square.webp",
      "mimeType": "image/webp",
      "backgroundVariants": {
        "square": "harbor",
        "landscape": "harbor-wide",
        "portrait": "harbor-tall"
      }
    },
    {"id": "harbor-wide", "type": "file", "path": "harbor-wide.webp", "mimeType": "image/webp"},
    {"id": "harbor-tall", "type": "file", "path": "harbor-tall.webp", "mimeType": "image/webp"}
  ]
}
```

<a id="topic-8"></a>

## リソースの表示と変換

- `api.assets.describe(url)` は許可されたリソースの MIME 型、出所、名前、既知のサイズを返します。
- `await api.text.encode(text, {encoding?})` は `Uint8Array` を、`await api.text.decode(bytes, {encoding?})` は文字列を返します。`.trim()` などの文字列メソッドを使う前に Promise を待ちます。UTF-8、UTF-16LE、UTF-16BE に対応し、1 回 64 KiB までです。不正な文字列はエラーになります。`await api.text.read(url, {encoding?, offset?, length?})` は添付ハンドラーによる抽出テキストを優先してページ読み取りし、ファイルは BOM でエンコーディングを選べます。
- `api.image.metadata(url)` は寸法と利用可能な形式情報を調べます。`api.image.decode(url)` は `AssetBody` と `width`、`height`、`pixel_format:"rgba8"` を返します。ストリームは行順の RGBA バイトです。`api.image.encode(url, {format?, quality?})` は元画像を PNG、JPEG、WebP に変換します。デコードと再エンコードの長辺は 2048 ピクセルまでです。
- `api.media.videoMetadata(url)` は動画の属性を調べます。`api.media.decodeFrame(url, {start_ms?})` は PNG を出力します。`api.media.decodeAudio(url, {start_ms?, duration_ms?})` は音声や動画の音声トラックの一部を PCM WAV で読み、`api.media.encodeAudio` でも同じ区間を PCM WAV に出力できます。`api.media.encodeVideo` は同じ時間指定で H.264/AAC MP4 を返します。既定 10 秒、最大 30 秒です。
- `api.pdf.metadata(url)` はページ数などを調べます。`api.pdf.renderPage(url, {page?})` は 1 起点のページ番号で単一ページを PNG に描画し、`api.pdf.createPage(imageUrl)` は一枚の画像から単一ページ PDF を生成します。

結果はその呼び出し内で消費できる `AssetBody` です。動的 Asset ハンドラーは `body` を返し、スキルのツールは `returnType: "asset-url"` で URL を返せます。Android はシステムの画像、音声、PDF API と MP4 用の Media3 Transformer を使います。デスクトップは PATH の FFmpeg、Poppler、PDF 作成用の `img2pdf` を使います。変換にも Asset 権限、サイズ、時間、プラグイン呼び出しの制限が適用されます。

`image.preview`、`media.decodeFrame`、`pdf.renderPage` は任意の `viewport` を受け取り、元と出力の寸法を返します。Android は領域デコードと PDF の部分描画、デスクトップは FFmpeg の切り抜きと Poppler 描画を使用します。[Android の領域デコード](https://developer.android.com/reference/android/graphics/BitmapRegionDecoder) · [Android の PDF 部分描画](https://developer.android.com/reference/android/graphics/pdf/PdfRenderer.Page) · [FFmpeg crop フィルター](https://ffmpeg.org/ffmpeg-filters.html#crop)

言語境界を越す生バイトは一回 64 KiB までで、TypedArray のビュー範囲を保持します。動的生成は 128 MiB、`options` のシリアライズサイズは 8 KiB、1 呼び出しのストリームは 16 本、Asset ネストは 8 段までです。開いたハンドルは未読でも 5 分後に閉じて枠を返します。所有プラグインの更新・削除時はアプリが開いた古いハンドルを取り消します。
<a id="topic-9"></a>

## HTTP、Picker、添付

| API | 権限 | 引数と結果 |
| --- | --- | --- |
| `http.request` | `http` | `{url,method?,headers?,body?,timeout_ms?}` → `{status,headers,body}`。GET、HEAD、POST、PUT、PATCH、DELETE に対応し既定は GET。要求本文は 256 Ki 文字、UTF-8 応答は 1 MiB、タイムアウトは 1～30 秒（既定 15 秒）。3xx も通常どおり返します。 |
| `picker.media` | `picker` | `{type?}`。型は `image`、`video`、`both`。Android はシステムの Photo Picker を使用します。 |
| `picker.file` | `picker` | `{mimeTypes?}`。特定 MIME 型またはワイルドカードを指定できます。Android はシステムの文書選択、デスクトップ対話モードはファイル選択を使います。 |
| `attachments.open` | 現在の呼び出しのファイル権限 | `{id}` → `assets.open` と同じストリーム構造。ユーザー選択または添付処理イベントで許可されたファイルだけを開けます。MIME は Picker や添付イベントが与えた型に従います。 |

Picker は `{files:[{id,name,mime}]}` を返し、キャンセル時は `files` が空になります。CLI stdio モードには対話型 Picker はありません。ファイル ID はホストの参照であり、権限を受け取った呼び出し内のみで開けます。

添付形式は `{id,name,mimeTypes,handler,thumbnail?}` を宣言します。ハンドラーは `event.attachment` からファイルを取得し、モデルに最大 64000 文字の `{text}` を返します。変換した添付はリクエスト内ではテキストで表し、元のファイルは会話とともに保存します。`thumbnail` は PNG、JPEG、WebP のいずれかの非公開画像 Asset ID です。ホストが動的リソースに添付参照をバインドし、UI が必要時に Asset URL で取得して個別に表示します。

## 知識ライブラリ

署名済みプラグインは `libraries` でライブラリを宣言し、`asset` と `entries` で公開 Asset を参照します。`access.read` と `access.write` に Agent の役割を指定します。`"*"` は全役割、空の配列は許可なしです。読み取りを省略すると全役割が閲覧でき、書き込みを省略すると読み取り専用になります。編集には読み取り権限と、対象プリセットで有効なプラグイン、および `"writable": true` が必要です。`search_library` は編集の可否を返します。`read_library_entry` で読み、`write_library_entry` で更新します。長文は `assets` の `grep` で読めます。`cache_library_research` は検索結果とページを元の範囲で保存します。世界の事実は Room や分岐に保存され、EnvAgent は事実とプリセットの知識を編集できます。

追加の指示は `send_message` の `to` に子の ID を指定して送ります。チャットへの投稿には `chat_send` を使います。どちらも `attachments` に許可済み Asset URL の配列を指定すると、受信側に読み取り権限を付与します。
