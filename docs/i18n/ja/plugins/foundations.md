# プラグインと Skill

すべての公開機能は標準の Skill モデルを使います。Skill 名は PascalCase、Action・Hook・引数は camelCase です。利用できる機能が不明な場合は `api.Skills.list()` を実行し、有効化後の契約を `inspect(url)` で確認します。呼び出しには `open(url)` を使います。Agent は一覧の SkillURL をモデル用の `activateSkill` に渡します。プラグインは許可された Skill を直接検索できます。Assets は対象の Agent で既定で有効です。

## Ripgrep：検索と編集

検索パターンと `find` の長さは 1〜1,048,576 単位です。文字列は UTF-16 コード単位、バイナリはバイト単位です。

`await api.Ripgrep.search(options)` と `await api.Ripgrep.replace(options)` を使用し、`string`、`blob`、`asset`、`path` のいずれか一つを指定します。文字列の位置は UTF-16 コード単位、バイナリはバイト単位です。Blob の MIME は保持され、Asset と PathURL はホストが認可を確認します。

大きな通常ファイルではリテラルを検索し、結果の `start`、`end`、`version` を置換に渡します。ContainerFS は範囲指定のみの編集をストリーム処理し、公開前に元のバージョンを検証します。正規表現検索と `find` 置換では最大 128 MiB の通常ファイルをメモリに読み込みます。`.library` にはレコードキーと JSON Pointer を使います。破損したライブラリはテキストとして編集できません。

検索には `pattern`、`regex`、`caseSensitive`、`before`、`after`、`limit`、`offset`、`mode` を指定できます。結果には `start`、`end` とキャプチャが含まれ、`mode: "files"` はページ単位の `files` と `fileCount` を返します。

編集はすべて元の入力に対して行います。`{start,end,replace?,expect?}` は半開区間の置換で、同じ位置なら挿入、置換値の省略は削除です。`{find,replace?,all?}` は既定で一意の一致を要求します。正規表現編集では `{find,regex:true,replace,all?}` と `$1`、`$<name>`、`$&`、`$$` を使えます。無効または競合する編集は事前検証に失敗し、`dryRun` は公開しません。ディレクトリは全対象を事前検証後、ファイルごとに原子的にコミットします。同時変更や中断時は先行ファイルがコミット済みの場合があり、エラーに失敗した PathURL が示されます。

## 1 回の呼び出しから始める

プラグインは TypeScript で開発し、公開時に JavaScript にコンパイルします。Agent は Code Mode で PsychoScript を使って有効化した Skill を呼び出します。どちらの呼び出し元も同じサービス契約を使います。

公開する機能はすべて Skill からエクスポートします。プラグインは内部ハンドラーやイベントソースも登録できます。別のプラグインが呼び出しや購読を行うには、エクスポート元の Skill のアクセスチェックを通る必要があります。URL が分かっても権限は得られません。

## プラグイン専用の Skill を宣言する

`manifest.library` の `manifest` ストアにある `root` レコードを編集します。次の例ではプラグインの識別情報とエントリーポイントを省略しています。パッケージ名は `example.reports` です。

```json
{
  "actions": {
    "services": { "reports": { "source": "index.ts", "interface": "Reports" } }
  },
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{
    "name": "Reports",
    "description": "報告を保存し、更新します。",
    "important": "認証情報を報告に含めないでください。",
    "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" },
    "access": { "plugins": ["protected"] },
    "service": { "type": "action", "href": "minirp://actions/example.reports/reports" }
  }]
}
```

各公開サービスは 1 つの Skill に属します。イベントだけを提供するサービスでは、インターフェースに読み取り専用のイベントフィールドだけを宣言します。サービスのアクセス規則は Skill の `access` で指定します。ドキュメント Library は公開リソースです。機密情報は含めないでください。

## 旧バージョンから移行する

旧形式の `skills[].exports`、`skills[].tools`、`agents`、`instructions` は公開時に拒否されます。業務処理は TypeScript のサービスメソッドに、ロールは `access.agents` に移し、手順やパラメーターの説明はドキュメント Library に記載します。`(await api.Skills.open({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })).report({line:"引き継ぎ完了"})` のように名前で直接呼び出します。メソッド名は現在の Skill 内で解決します。

インストール済みの署名付きパッケージを更新するときは、短い ID、パッケージ名、署名証明書を維持します。古いパッケージは更新まで無効です。更新後、旧 `db` API を使っていたスコープに初めて `api.Storage.getContainer("plugin", scope)` でアクセスすると、そのスコープのデータが移行されます。`api.ContainerFS` で `data.library` を開き、`api.Library` の `entries` ストアを元のキーで読み取り、更新します。移行したレコードには `content`、`revision`、`updatedAt` が含まれます。ホストは移行を検証してから切り替え、復元用に旧データベースを残します。`session`、`chat`、`room`、`preset` は現在の呼び出しコンテキストで決まります。既存の `state.library` も別途開けます。

認可されたリソースを返す場合、AssetURL または AssetURL の配列を返すメソッド名を `assetResults` に列挙します。ホストは実際に返されたリソースを検証し、入力リソースへのアクセスを現在の呼び出しに限定します。プラグインストレージ内の開いたファイルを返すには、ハンドルに `read` と `ownership` の両方が必要です。ホストは呼び出しの終了前に内容を読み取り専用のスナップショットへコピーします。現在の Agent は 7 日間読み取れます。Media や Network が生成した一時出力も同様に返せます。作業コンテナーとホストが管理するファイルは、この方法で再委譲できません。

カード表示では、`display` のキーにメソッド名を使い、翻訳済みのタイトルと読み取り専用カードを参照する `presentation` を設定します。`assetResults` と `display` が参照するメソッドは、サービス契約に定義されている必要があります。`stateEntries` と `cards` は引き続き公開する状態の投影とカードを制限します。

## アクセス範囲を選ぶ

- `access.plugins` は `private`、`protected`、`public`、指定の `{packageName, signer}` を受け付けます。signer は 64 桁の SHA-256 証明書フィンガープリントです。旧 `*` は公開を意味します。`same-signer` は双方がグループ未指定の場合のみ従来の証明書照合を使い、それ以外は同じグループも必要です。
- `access.visibility` は追加制限です。`private` は自身のみ、`protected` は同じ信頼グループ、`public` でも役割またはプラグインの許可、プリセット範囲、リソース権限が必要です。
- プラグインの `groupId` は逆ドメイン形式で、既定はパッケージ名です。ホストは証明書フィンガープリントを検証し、異なる署名者の同一グループを拒否します。プリセットも同形式のグループを指定できますが、信頼はそのプリセット内に限られます。既定は UUID で分離され、コピーや名前一致では権限を得ません。`base` は予約済みです。
- サービスメソッドは `(input, api)` を受け取ります。`api.Harness.selfUUID` と `callerUUID` は現在の主体と直接の呼び出し元、`execution` と `callerExecution` は各実行を識別します。`await api.Harness.getCaller()` または `await api.Harness.getExecution(id)` で現在または直接上流を確認します。入れ子の呼び出しはさらに上流の権限を継承しません。UUID は認証情報ではありません。
- `access.agents` に Agent のロールを列挙します。このフィールドがない場合、Agent は Skill を参照できません。一覧にあるロールの Agent が Skill を有効化すると利用できます。
- 両方を組み合わせられます。ランタイムは署名、インストール状態、プリセットのスコープも確認します。AssetURL を渡す場合は、Asset 自体のアクセス規則も適用されます。

## プラグインで Skill を見つけて使う

サービスでは Action を Promise を返すメソッドとして、ストリームを読み取り専用フィールドとして宣言します。SDK の `HookField` を明示的にインポートします。メソッドは `current()` と `next()` のみです。SDK の Flow アダプターは標準の非同期反復プロトコルを実装します。

ホストは文字列リテラルをストリーム検索し、大文字小文字、前後の文脈、ページ分割に対応します。非常に長い文脈行はメモリに保持されます。正規表現検索と置換にはリソース単位のサイズ制限があります。正規表現は JavaScript 形式ですが、一部の境界的な式はホストとローカルで異なる場合があります。

Harness と組み込みプラグインも同じ契約に従います。公開 C# Action と読み取り専用の `SkillHook<T>` は、所有する Skill に登録します。検出、バインド、実行、読み取り、購読では、登録された契約で現在の呼び出し元の権限を確認します。ショートカットも同じ認可済み Stub を使います。内部アドレスや特権で登録や認可を迂回することは禁止です。

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** 報告を保存して保存した値を返します。 */
    report(input: { line: string }): Promise<{ line: string }>
    /** 保存後に最新の報告を発行します。 */
    readonly ready: HookField<{ line: string }>
}
```

発行側プラグインは `globalThis.services.reports` に `report` を実装します。自分のサービス URL から書き込み専用の `StateSource<T>` を取得します。各フィールドで呼び出せるのは `emit` だけです。ホストが状態を受け取ると Promise が完了し、読み取り側の処理は待ちません。

```ts
const service = {type:"action", href:"minirp://actions/example.reports/reports"} as const
const output = api.Hooks.source<Reports>(service)
await output.ready.emit({ line: "引き継ぎ完了" })
```

利用側プラグインは `api.Actions.stub<Reports>(service)` または `await api.Skills.open<Reports>(skill.url)` で同じ Stub を取得します。Action の結果やエラーは `async` と `await` で扱います。

```ts
const reports = api.Actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "引き継ぎ完了" })
const after = await update
```

`current()` は現在値を読み取り、最初の発行前は `undefined` を返します。`next()` は呼び出し後に発行される値を待ちます。状態はプリセット、プラグインのインストールインスタンス、フィールドごとに分離され、メモリー内だけに保持されます。再読み込みや再起動で消えるため、永続化が必要な場合は Library に書き込みます。

## ストリームの読み取り方法を選ぶ

```ts
for await (const report of api.Hooks.stateFlow(reports.ready)) {
    if (report.line === "引き継ぎ完了") break
}
```

- `stateFlow(field)` には `current()` があります。最初の反復で既存の状態を取得し、その後は等しい値をまとめます。読み取りが追いつかない場合は最新の状態だけが届きます。
- `sharedFlow(field)` は最初に次の項目を要求した時点から新しい値を受け取ります。重複を保持し、現在値は再送しません。反復子ごとに最大 64 個の値を保持し、元の順序と先頭部分を保ちます。バッファーが満杯になった後に新しい値が届いた場合、バッファー済みの先頭部分を読み終えたところで `FlowGapError`（`code: "flow_gap"`、`needsResync: true`、`skipped` はスキップされた件数）を送出してその反復子を閉じ、欠落を業務値として yield しません。`stateFlow` は引き続き最新状態に集約します。
- `break` または反復子の `return()` で読み取りを終了します。プラグインの呼び出しや 1 回の `exec` が終わると、ホストが残りの読み取りを解放します。ホットストリームは自動では終了しません。

`current()` は最新の状態を返します。最初の発行前は `undefined` です。`next()` は新しい値を待ちます。`api.Hooks.stateFlow(field)` は現在の状態と集約後の更新、`api.Hooks.sharedFlow(field)` は重複を含む新規イベントを返します。ターンをまたぐ通知では、ホストが対応する Flow を `api.Communications.subscribeFlow({flow})` に渡し、解除用の `id` を控えます。解除は `unsubscribeFlow({id})` です。同じセッションを開き直すと購読が復元され、権限と一時停止の条件を満たすと通知によって Agent が起動します。

```ts
const reports = await api.Skills.open({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const flow = api.Hooks.sharedFlow(reports.ready)
const {id} = await api.Communications.subscribeFlow({flow})
return id
```

Room または Preset Library の `Library.watch` Shared 購読で、観測履歴が保持ウィンドウを超えた場合、epoch がリセットされた場合、または履歴が不連続になった場合、Inbox には位置情報だけを含むギャップ通知が届きます。`kind: "gap"`、`needsResync: true`、`reason` は `"retention"`、`"epoch"` または `"discontinuity"` です。業務ペイロードは含まれず、`flows` Library にもそのギャップの偽値はありません。ホストは通知を発行した後、その購読のカーソルを現在のリビジョンへ進めます。呼び出し側は現在の Library を読み直してから、後続のイベントを消費します。Hook journal のグローバル `seq` が異なるソース間で飛ぶのは正常で、数字の非連続だけではギャップを誤報しません。

## 引数と戻り値のバリアントを区別する

1 つのメソッドシグネチャに 2～32 種類のオブジェクトを指定できます。各種類に固有の必須フィールドを設けるか、共通の必須フィールドに種類ごとに異なるリテラルを指定します。

```ts
type Source = { string: string } | { blob: Blob } | { asset: AssetURL } | { path: PathURL }
type Result = { kind: "ok", size: number } | { kind: "error", message: string }
interface Inspector {
  inspect(input: Source): Promise<Result>
}
```

プラグインと Code Mode は共通の契約を使います。必須フィールドの欠落、複数の種類の混在、余分なフィールドは許可されません。URL はリソースの種類を示すだけで、アクセス権は付与しません。バイナリデータは Blob、Uint8Array、ArrayBuffer のいずれかで直接渡します。

## 静的な購読

受信側の `actions.subscriptions` で、フィールドの URL をそのパッケージが宣言する Action に対応付けます。フィールドの URL と契約はドキュメント Library の `hooks/<fieldName>` から取得します。この例のキーは `hooks/ready` です。例の `receive(input: {line: string}): Promise<void>` は受信側の `archive` サービスに属します。このサービスにも Skill、アクセス規則、ドキュメントが必要です。プリミティブ値や配列は `{value: T}` として Action に渡します。

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"service":{ "type": "action", "href": "minirp://actions/example.reader/archive" },"method":"receive"}
}]
```

ランタイムは配信キュー、タイムアウト、例外をプラグインごとに管理します。静的な Hook 通知を発行する前に、すべての配信予定リスナーのキュー領域を予約します。いずれかのキューが満杯なら、発行は副作用を生じる前に失敗するため呼び出し側は再試行でき、通知が受理されたのに静的な購読をスキップする状況は起こりません。購読が発行側の RPC 権限や Asset の権限を追加することはありません。

ホストのライフサイクルイベントも、`actions.subscriptions` によって受信パッケージ内の `Promise<void>` を返す Action に対応付けます。例えば `minirp://hooks/minirp.app/chat-loaded` を `observe(input: {name: string})` に割り当てます。ホストはプリセットのスコープと権限から参照可能なフィールドを選び、ハンドラーが引数で指定したものを配信します。従来のマニフェストの `hooks` バインディングはローカルコールバック用に残ります。両方を同じイベントに宣言すると、型付き購読が優先されます。

## 必要なドキュメントを読む

ドキュメント Library は四つのストアを使います。`documentation/root` に空でないガイド、`actions/<actionName>` に Action の契約、`hooks/<fieldName>` に `event:` 接頭辞なしの Hook の契約、`properties/<propertyName>` にローカルの読み取り専用プロパティを置きます。作成者は `description`、任意の `usage`、文字列配列の `examples` を記述し、公開時にパッケージャーがコンパイル済み TypeScript サービスから契約フィールドを補完します。欠落、余分、改名、不一致のレコードは拒否されます。バージョン 3 は旧 `methods` ストアを読みません。

```ts
await using doc = await api.Library.read(skill.documentation)
return await doc.get("actions", "report")
```

Library のスコープは `await using` で管理します。読み取りに `api.Library.read(url)`、編集に `api.Library.transform(url)` を使います。スコープを抜けると `await using` が自動的に `finish()` を呼び、成功した編集を確定します。Library 操作が失敗した場合はトランザクションを取り消します。URL は `api.Storage.getLibrary(kind, scope)` またはドキュメントの参照から取得し、ホストが使用時に権限を再確認します。

[組み込み Skill 一覧](host-skills.md)、[ファイルと Library](library.md)、[パッケージ化と署名検証](packaging.md)も参照してください。

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · **日本語** · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
