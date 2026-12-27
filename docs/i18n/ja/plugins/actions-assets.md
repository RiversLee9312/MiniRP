<a id="topic-1"></a>

# Actions、Assets、プラットフォーム I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · **日本語** · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Actions & Hooks

公開結果には camelCase を使います。`api.Text.read` の `nextOffset` が `null` になるまで、その値を次の開始位置に指定します。`api.Pdf.renderPage` は元の寸法を `sourceWidth` と `sourceHeight` で返します。`api.Actions.publishOutput` はすべての入力について完全なテキストを `output` で返し、サイズによって Asset に変換しません。サイズに基づく Asset 保存は `exec` のモデル向け投影だけが行います。Code Mode の `api.Skills.inspect` は `displayName` を返します。

プラグイン専用の場合も、ドキュメント付きの Skill を通じて TypeScript サービスを公開します。Stub は Promise を返すメソッドと、イベントの発生源となる読み取り専用の Hook を持ちます。ローカルハンドラーは非公開です。ホストは呼び出し時と配信時に権限を確認します。

イベントを発行できるのは所有者だけです。購読側は `actions.subscriptions` で HookURL を自分の Skill の Action に対応付けます。通知には名前付きの Asset URL を 16 件まで含められます。結果とエラーはメソッドの Promise で受け取ります。

サービスの ActionURL で Stub を取得し、その読み取り専用フィールドから Hook を読み取ります。Hook の URL は購読先を示します。Harness と組み込みプラグインも同じ登録・バインドの規則に従います。購読側は `actions.subscriptions` で自身の型付き Action をバインドします。

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    refresh(): Promise<void>
    readonly ready: HookField<number>
}
const reports = api.Actions.stub<Reports>("minirp://actions/example.reports/reports")
await reports.refresh()
const latest = await reports.ready.current()
const state = api.Hooks.stateFlow(reports.ready)
const events = api.Hooks.sharedFlow(reports.ready)
```

[Skills](skills-settings.md) · [API](README.md) · [SDK](../../../../sdk/javascript/index.d.ts)

送信元または受信側がプリセットへのアクセス権を失うと、そのプリセットの配信待ちイベントは取り消されます。権限を戻しても過去のイベントは再送されません。エージェントは対象のプラグインの Hook を再購読してください。他の許可済みプリセットの購読は続きます。

<a id="topic-3"></a>

### 長いツール出力

ページ本文やログをタイトル、終了コード、出典 URL と一緒に返せます。Code Mode スクリプトは結果全体を受け取り、返す前に絞り込みや結合ができます。`api.Actions.publishOutput` も完全なテキストを `{output}` で返し、サイズによって Asset に変換しません。`exec` の最終結果がモデルの予算を超えるとプレビューを返します。Asset にアクセスできるセッションには、`api.Ripgrep.search` で検索できる完全な結果の URL も返します。モデルに見える結果プレビューは永続化された `exec` 出力（exec output）とは別です。後者は生成順の JSONL（`log.verbose`、`log.err`、`err`、`result`）で、セッションデータベースに 7 日間保存されます。長すぎるブロックや区間は同じ投影から短いプレビューと読み取り専用 Asset URL を返します。完全な内容は既存の読み取り専用 `api.Ripgrep.search` または権限のある `api.Assets.openRead` で区間ごとに読め、所有セッション、確定済み範囲、権限、寿命を確認します。詳しくは [Code Mode ガイド](codemode.md) を参照してください。

```js
return {
  source: page.url,
  output: page.markdown,
};
```

ストリーミング Action は `AsyncIterable<T>` で進捗を返し、この実行内で `for await` により収集します。標準 Action は `StateFlow<T>` や `SharedFlow<T>` を直接返すこともできます。Flow は現在の実行に紐づき、イテレーターを終えると読み手だけが解放されます。通常の AsyncIterable は復元可能な Flow ではありません。

<a id="topic-4"></a>

## Assets

`api.Ripgrep.search` と `api.Ripgrep.replace` では、テキストの `string`、バイト列の `blob`、許可された AssetURL の `asset`、ファイルまたはディレクトリの PathURL の `path` から 1 つだけ指定します。`before` と `after` は一致範囲全体の前後の行数です。`edits` には結果の `path`、`version`、終端を含まない範囲をそのまま使います。位置の単位は UTF-16 コード単位またはバイトです。`.library` では `store`、`key`、`pointer` も保持し、許可されたレコードだけを編集してください。`dryRun: true` で確認できます。変更はファイルごとに確定します。

Asset URL は `minirp://assets/<packageName>/<id>` です。マニフェストの各項目に `id`、`type`、`mimeType` と任意の `accessibility` を指定します。

- `type: "file"` には ZIP 内の `path` を指定します。ホストは検証済みのエントリを読み、URL をファイルパスとして解釈しません。パスは ASCII 英数字、ピリオド、ハイフン、アンダースコア、区切りの `/` のみで、各セグメントは空にできません。
- `type: "dynamic"` では `handler: {handler: "name"}` で同じパッケージ内のハンドラーを指定します。ハンドラーが受け取る `asset.requested` には `url`、`request`（読み取り引数）、`sender`（呼び出し元パッケージまたはホストの `null`）、添付プレビュー時の `attachment` が入ります。`Uint8Array`、`ReadableStream<Uint8Array>`、またはそれらの Promise を返します。
- 既定の `private` は所有プラグインとホストのみです。`protected` には有効な `groupId` と検証済み X.509 証明書フィンガープリントの両方の一致が必要です。`public` は他のプラグインの読み取りを許可します。パッケージ名、証明書主体、公開鍵の一致は指紋検証の代わりになりません。

<a id="topic-5"></a>

### Asset の変更を購読する

Asset 宣言で `listenable: true` を設定し、`changeEvent` に同じパッケージの標準 Skill が公開する HookURL を指定します。Asset ごとに専用の Hook を使います。購読側は `actions.subscriptions` で、自分のパッケージの Skill にある `Promise<void>` を返す Action に結び付けます。

```json
{
  "actions": {
    "services": { "notes": { "source": "index.ts", "interface": "Notes" } },
    "subscriptions": [{
      "source": {"type":"hook","href":"minirp://hooks/com.example.notes/notes-changed"},
      "target": {"service": { "type": "action", "href": "minirp://actions/com.example.notes/notes" },"method":"refresh"}
    }]
  },
  "skills": [{
    "name": "Notes",
    "description": "Watch note changes.",
    "access": {"plugins": ["same-signer"]},
    "service": {"type":"action","href":"minirp://actions/com.example.notes/notes"},
    "documentation": {"type":"asset","href":"minirp://assets/com.example.notes/guide"}
  }],
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "mimeType": "application/vnd.sqlite3", "accessibility": "public"
  }, {
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": { "type": "hook", "href": "minirp://hooks/com.example.notes/notes-changed" }
  }]
}
```

```ts
interface Notes {
    /** This Asset's committed revision changed. */
    readonly notesChanged: HookField<AssetChangedEvent>;
    /** Refresh the local notes view. */
    refresh(input: { name: string; url: AssetURL; source: HookURL; sender: string;
        reason: string; size?: number; assets: { asset: AssetURL } }): Promise<void>;
}
```

書き込み可能な Asset の新しい版を正常にコミットすると、ホストが `asset.changed` を配信します。動的 Asset の所有者はデータ更新後に `await api.Assets.notifyChanged(api.Assets.url("summary"))` を呼べます。手動通知は宣言済みの動的 Asset に限り、このイベントソースのイベントはホストが生成します。

Action は `url`、`source`、`sender`、`assets.asset`、`reason` を受け取ります。書き込みの理由は `write` で、新しい内容の `size` を伴います。動的通知の理由は `invalidate` です。イベントに含まれる URL は該当プリセットの最新内容に解決されます。変更時のプリセットと言語で、そのプリセットの読み取り権限を持つ購読者だけに配信します。配信前に通知対象の全静的な購読者のキュー領域を予約し、いずれかが満杯ならその購読者だけをスキップせず通知の発行を失敗させます。`notifyChanged` は成功時にキューへ入った購読者数を返します。

<a id="topic-6"></a>

### 動的テキストを公開して読む

例の `com.example.notes` をマニフェストの `packageName` に置き換えます。`actions.handlers` に `"summary": "summary"` を宣言し、次の `Assets` 宣言を追加します。

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler": {"handler":"summary"}}
```

入口にハンドラーを登録します。ホストは `api` を第 2 引数として渡します。補助モジュールでも `api` を引数として受け取れます。

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.Text.encode("Ready");
    },
};
```

公開後、PresetAgent は現在のプラグインプロジェクトで `api.Ripgrep.search` を使い `minirp://assets/com.example.notes/summary` を開いて `Ready` を照合します。読み取りは現在のプリセットにインストールされたハンドラーを実行します。Assets は許可された Agent で既定で有効になり、プロジェクトの自己検査から利用できるのはこのプロジェクトがインストールした公開リソースだけです。

| API | 引数と結果 |
| --- | --- |
| `api.Assets.url(id)` | 自パッケージのリソース URL を同期生成します。ID の構文が不正なら例外を送出します。 |
| `api.Assets.openRead(url, options?)` | `{name, mimeType, length, body, close}` を返します。長さが不明なら `null`、`body` は WHATWG 読み取り可能バイトストリームです。既定 reader、BYOB reader、非同期反復、キャンセルに対応し、消費・解放・キャンセルは呼び出し側が行います。 |
| `api.Assets.openWrite(url)` | 標準の `WritableStream<Uint8Array>` を返します。閉じるとアトミックに置き換え、abort で変更を破棄します。writer、pipeTo、await using に対応します。 |
| `api.Assets.read(url, options?)` | `{mimeType, bytes:Uint8Array}` を返します。小さいリソース向けで最大 8 MiB です。それ以上は `open` を使います。 |

エージェントは許可済み Asset URL をスキルのツールに渡せます。この場合 `api.Assets.openRead` と `api.Assets.read` は今回の引数で渡したワークスペースの添付や他のツールのリソースも開けます。ホストは開く際に元の権限を再確認します。詳細は[スキルの文書](skills-settings.md)にあります。

許可済み Asset に Markdown 返信からリンクすると、タップでシステムの保存画面が開きます。OpenUI の `Link` も同様にダウンロードでき、`Image` は PNG、JPEG、GIF、WebP、AVIF などのラスター画像を読み込めます。読み取りは該当返信またはカードに限定されます。セッションで作ったファイルと共有したファイルの版は Room またはセーブと一緒にエクスポートされます。

`Search` は取得ページや検索項目に、読み取り専用の管理対象検索キャッシュ Asset URL を提供します。本文は Markdown、項目は JSON です。キャッシュは現在の Room またはプリセットの `searchCache` 読み取り専用 Library に保存され、ホストが完全なレコードを標準 Library トランザクションで書き込みます。分岐と保存ファイルは対応するデータベースのスナップショットを保持します。旧 `research` アドレスと旧調査 Asset は引き続き読めます。キャッシュ済みリソースは Room またはプリセットのセーブと一緒にエクスポートされます。ホストは本文を内容ハッシュで保存し、インポート時に検証します。

<a id="topic-7"></a>

## プリセットのチャット背景

プリセット所有の署名済みプラグインで画像、GIF、短い動画を Asset として宣言します。マニフェストの `presetId` をプリセット UUID に一致させ、スコープにそのプリセットを含めてください。プリセット担当エージェントは `PresetEditing` の `catalog.library` でリソースを探し、`appearance.background_url` で背景に設定します。一般的な形式は PNG、JPEG、WebP、GIF、MP4、WebM です。動画は消音でループします。

プリセットは `appearance` に保存されます。`background_url` は宣言済み Asset URL、`background_blur` は既定で有効、`theme_color` は `#RRGGBB` で背景由来のテーマ色を上書きできます。アニメーション画像と動画はプレビューのフレームから色を取得し、再生中は色を維持します。`background_url` または `theme_color` に空文字列を渡すと対応する値を消去します。背景のぼかしは Android 12 以降に対応します。チャットは明暗テーマに応じて背景の明るさも調整します。背景リソースは所有プラグインと一緒にエクスポートされます。

**HEIF → JPEG** この例は背景専用のプラグインにのみ使います。PresetAgent に新しいプロジェクトを作成するか、対象のプロジェクトを開くよう依頼します。PresetAgent がそのプロジェクトで FFmpeg、PluginDev、Library、Assets を有効にし、添付ファイルの実際の AssetURL を指定します。デバッグ後に許可を得て公開し、プリセットのカタログで URL を確認します。

```js
async function installBackgroundFile(src) {
  const fs = api.ContainerFS
  const root = await api.Storage.getContainer("pluginDraft")
  const file = await fs.getFile(root, "postcard.jpg", {create:true, mime:"image/jpeg"})
  const dst = await fs.open(file, ["read","write"])
  try {
    const r = await api.FFmpeg.run({readAssets:[src], assetUrl:dst,
      args:["-nostdin","-y","-v","error","-i",src.href,"-frames:v","1","-c:v","mjpeg","-q:v","2","-f","image2pipe","pipe:1"]})
    if (r.exitCode !== 0) throw new Error(r.stderr)
  } finally { await fs.close(dst) }
  const url = await fs.open(await fs.getFile(root,"manifest.library"), ["read","write"])
  try {
    await using db = await api.Library.transform(url)
    const m = await db.get("manifest","root")
    const asset = {id:"postcard",type:"file",path:"postcard.jpg",mimeType:"image/jpeg",accessibility:"public"}
    m.assets = [...(m.assets || []).filter(a => a.id !== asset.id), asset]
    await db.put("manifest",m,"root")
    await db.finish()
    return {type:"asset", href:"minirp://assets/" + m.packageName + "/" + asset.id}
  } finally { await fs.close(url) }
}
return await installBackgroundFile({type:"asset", href:"REPLACE_WITH_ATTACHMENT_ASSET_URL"})
```

メインの Asset に `backgroundVariants` を追加し、`square`、`landscape`、`portrait` に同じプラグイン内の Asset ID を指定して画面比率ごとの背景を用意できます。三つは任意です。表示領域に合わせて切り替え、縦横が近ければ正方形、該当なしならメインを使います。`catalog.library` はメイン Asset の `variants` に各 URL を列挙します。`background_url` は常にメイン Asset URL を保存し、参照する画像もプラグインに同梱します。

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

- `api.Assets.describe(url)` は許可されたリソースの MIME 型、出所、名前、既知のサイズを返します。
- `await api.Text.encode(text, {encoding?})` は `Uint8Array` を、`await api.Text.decode(bytes, {encoding?})` は文字列を返します。`.trim()` などの文字列メソッドを使う前に Promise を待ちます。UTF-8、UTF-16LE、UTF-16BE に対応し、1 回 64 KiB までです。不正な文字列はエラーになります。`await api.Text.read(url, {encoding?, offset?, length?})` は添付ハンドラーによる抽出テキストを優先してページ読み取りし、ファイルは BOM でエンコーディングを選べます。
- `api.FFmpeg.run(command)` · `api.FFprobe.run(command)` · `api.Curl.run(command)` — Linux ワークスペースを起動せずにホストで FFmpeg と ffprobe を実行します。引数には許可された Asset URL を使い、入出力を宣言します。
- `{args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?}` → `{exitCode, stderr?, assetUrl?, writtenAssets, bytes, output?, timedOut?}`
- `api.Pdf.metadata(url)` はページ数などを調べます。`api.Pdf.renderPage(url, {page?})` は 1 起点のページ番号で単一ページを PNG に描画し、`api.Pdf.createPage(imageUrl)` は一枚の画像から単一ページ PDF を生成します。

言語境界を越す生バイトは一回 64 KiB までで、TypedArray のビュー範囲を保持します。動的生成は 128 MiB、`options` のシリアライズサイズは 8 KiB、1 呼び出しのストリームは 16 本、Asset ネストは 8 段までです。開いたハンドルは未読でも 5 分後に閉じて枠を返します。所有プラグインの更新・削除時はアプリが開いた古いハンドルを取り消します。
<a id="topic-9"></a>

## HTTP、Picker、添付

| API | 権限 | 引数と結果 |
| --- | --- | --- |
| `api.Curl.run` | `http` | リクエストごとに宣言済みの HTTP(S) オリジンを 1 つ指定します。自動リダイレクト、プロキシ、ローカルパスは使えません。認証情報は Secrets で扱います。 |
| `api.Picker.media` | `picker` | `{type?}`。型は `image`、`video`、`both`。Android はシステムの Photo Picker を使用します。 |
| `api.Picker.file` | `picker` | `{mimeTypes?}`。特定 MIME 型またはワイルドカードを指定できます。Android はシステムの文書選択、デスクトップ対話モードはファイル選択を使います。 |
| `api.Attachments.open` | 現在の呼び出しのファイル権限 | `{id}` → `api.Assets.openRead` と同じストリーム構造。ユーザー選択または添付処理イベントで許可されたファイルだけを開けます。MIME は Picker や添付イベントが与えた型に従います。 |

Picker は `{files:[{id,name,mime}]}` を返し、キャンセル時は `files` が空になります。ファイル ID はホストの参照であり、権限を受け取った呼び出し内のみで開けます。

添付形式は `{id,name,mimeTypes,handler,thumbnail?}` を宣言します。ハンドラーは `event.attachment` からファイルを取得し、モデルに最大 64000 文字の `{text}` を返します。変換した添付はリクエスト内ではテキストで表し、元のファイルは会話とともに保存します。`thumbnail` は PNG、JPEG、WebP のいずれかの非公開画像 Asset ID です。ホストが動的リソースに添付参照をバインドし、UI が必要時に Asset URL で取得して個別に表示します。

## 知識ライブラリ

署名済みプラグインは公開 Library とエントリを宣言できます。`access.read` と `access.write` は Agent の役割を許可し、`"*"` は全役割、空配列は全拒否です。読み取りを省略すると読み取り可能、書き込みを省略すると読み取り専用です。書き込みには対象プリセットでの有効化と Asset の `"writable": true` も必要です。`api.Storage.getLibrary("catalog")` で許可された項目を探せます。

`getLibrary("catalog")` で得られる公開知識カタログの `entries` ストアは AssetURL オブジェクトをキーに使います。各レコードには `assetUrl: AssetURL`、`library: AssetURL`、`title`、`description`、`writable` が含まれます。読み取り、検索、権限のある編集にはエントリの `assetUrl` オブジェクトをそのまま渡します。`library` は所属 Library のインデックス Asset を指します。

`searchCache` は検索で使う Room またはプリセットの範囲を維持し、Agent とプラグインからは読み取り専用です。`await api.Library.read(await api.Storage.getLibrary("searchCache"))` で開き、`queries` は検索語ごとに完全な結果レコードを、`pages` は WebURL ごとに完全なページレコードを保持します。各レコードの `assetUrl` は対応する調査 Asset を指します。旧 `research` アドレスも読み取り専用で利用できます。新しい検索結果はホストが標準 Library トランザクションで書き込みます。

追加の指示は `api.Communications.sendMessage` の `to` に子 Agent ID を指定して送ります。チャットへの投稿には現在許可されている `chatSend` を使います。 `chatSend` と `sendMessage` の任意の `attachments` パラメーターには、許可済みの `AssetURL[]` を指定します。たとえば `[assetUrl]` の各要素は `{type:"asset",href:...}` オブジェクトで、受信者に読み取り権限を付与します。本文 `text` はテキストのままで、Markdown リンクには `assetUrl.href` を使用します。

旧 Room 保存データに含まれる文字列の `asset_urls` は移行処理で変換されます。公開メッセージ API の添付には AssetURL オブジェクトを使います。
