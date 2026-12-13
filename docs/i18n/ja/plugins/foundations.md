# プラグインと Skill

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
    "name": "reports",
    "description": "報告を保存し、更新します。",
    "important": "認証情報を報告に含めないでください。",
    "documentation": "minirp://assets/example.reports/guide",
    "access": { "plugins": ["same-signer"] },
    "service": "minirp://actions/example.reports/reports"
  }]
}
```

各公開サービスは 1 つの Skill に属します。イベントだけを提供するサービスでは、インターフェースに読み取り専用のイベントフィールドだけを宣言します。サービスのアクセス規則は Skill の `access` で指定します。ドキュメント Library は公開リソースです。機密情報は含めないでください。

## 旧バージョンから移行する

旧形式の `skills[].exports`、`skills[].tools`、`agents`、`instructions` は公開時に拒否されます。業務処理は TypeScript のサービスメソッドに、ロールは `access.agents` に移し、手順やパラメーターの説明はドキュメント Library に記載します。`skills["room-status-status"].report({line:"引き継ぎ完了"})` のように名前で直接呼び出します。メソッド名は現在の Skill 内で解決します。

インストール済みの署名付きパッケージを更新するときは、短い ID、パッケージ名、署名証明書を維持します。古いパッケージは更新まで無効です。更新後、旧 `db` API を使っていたスコープに初めて `storage.plugin(scope)` でアクセスすると、そのスコープのデータが移行されます。`containerFS` で `data.library` を開き、`library` の `entries` ストアを元のキーで読み取り、更新します。移行したレコードには `content`、`revision`、`updatedAt` が含まれます。ホストは移行を検証してから切り替え、復元用に旧データベースを残します。`session`、`chat`、`room`、`preset` は現在の呼び出しコンテキストで決まります。既存の `state.library` も別途開けます。

認可されたリソースを返す場合、AssetURL または AssetURL の配列を返すメソッド名を `assetResults` に列挙します。ホストは実際に返されたリソースを検証し、入力リソースへのアクセスを現在の呼び出しに限定します。プラグインストレージ内の開いたファイルを返すには、ハンドルに `read` と `ownership` の両方が必要です。ホストは呼び出しの終了前に内容を読み取り専用のスナップショットへコピーします。現在の Agent は 7 日間読み取れます。Media や Network が生成した一時出力も同様に返せます。作業コンテナーとホストが管理するファイルは、この方法で再委譲できません。

カード表示では、`display` のキーにメソッド名を使い、翻訳済みのタイトルと読み取り専用カードを参照する `presentation` を設定します。`assetResults` と `display` が参照するメソッドは、サービス契約に定義されている必要があります。`stateEntries` と `cards` は引き続き公開する状態の投影とカードを制限します。

## アクセス範囲を選ぶ

- `access.plugins` は `"same-signer"`、特定の `{packageName, signer}`、明示的な `"*"` を受け付けます。署名のフィンガープリントは SHA-256 を 64 桁の 16 進数で表した値です。
- `access.agents` に Agent のロールを列挙します。このフィールドがない場合、Agent は Skill を参照できません。一覧にあるロールの Agent が Skill を有効化すると利用できます。
- 両方を組み合わせられます。ランタイムは署名、インストール状態、プリセットのスコープも確認します。AssetURL を渡す場合は、Asset 自体のアクセス規則も適用されます。

## プラグインで Skill を見つけて使う

サービスでは Action を Promise を返すメソッドとして、ストリームを読み取り専用フィールドとして宣言します。SDK の `AsyncIterable` を明示的にインポートします。メソッドは `current()` と `next()` のみです。SDK の Flow アダプターは標準の非同期反復プロトコルを実装します。

```ts
import type { AsyncIterable } from "@minirp/plugin-sdk"

interface Reports {
    /** 報告を保存して保存した値を返します。 */
    report(input: { line: string }): Promise<{ line: string }>
    /** 保存後に最新の報告を発行します。 */
    readonly ready: AsyncIterable<{ line: string }>
}
```

発行側プラグインは `globalThis.services.reports` に `report` を実装します。自分のサービス URL から書き込み専用の `StateSource<T>` を取得します。各フィールドで呼び出せるのは `emit` だけです。ホストが状態を受け取ると Promise が完了し、読み取り側の処理は待ちません。

```ts
const service = "minirp://actions/example.reports/reports"
const output = api.hooks.source<Reports>(service)
await output.ready.emit({ line: "引き継ぎ完了" })
```

利用側プラグインは `api.actions.stub<Reports>(service)` または `await api.skills.open<Reports>(skill.url)` で同じ Stub を取得します。Action の結果やエラーは `async` と `await` で扱います。

```ts
const reports = api.actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "引き継ぎ完了" })
const after = await update
```

`current()` は現在値を読み取り、最初の発行前は `undefined` を返します。`next()` は呼び出し後に発行される値を待ちます。状態はプリセット、プラグインのインストールインスタンス、フィールドごとに分離され、メモリー内だけに保持されます。再読み込みや再起動で消えるため、永続化が必要な場合は Library に書き込みます。

## ストリームの読み取り方法を選ぶ

```ts
for await (const report of api.hooks.stateFlow(reports.ready)) {
    if (report.line === "引き継ぎ完了") break
}
```

- `stateFlow(field)` には `current()` があります。最初の反復で既存の状態を取得し、その後は等しい値をまとめます。読み取りが追いつかない場合は最新の状態だけが届きます。
- `sharedFlow(field)` は最初に次の項目を要求した時点から新しい値を受け取ります。重複を保持し、現在値は再送しません。反復子ごとに最大 64 個の値を保持し、満杯になると最も古い値を捨てます。
- `break` または反復子の `return()` で読み取りを終了します。プラグインの呼び出しや 1 回の `exec` が終わると、ホストが残りの読み取りを解放します。ホットストリームは自動では終了しません。

Agent も Skill を有効化した後、同じ Stub とフィールドを使います。Code Mode では `hooks.stateFlow` と `hooks.sharedFlow` を使います。ターンをまたいで通知を受けるには、communications Skill で購読、購読解除を明示します。通知と現在値は別に管理されます。

```ts
const info = await inspect_skill("example-reports")
const reports = actions.stub(info.service)
await hooks.watch(reports.ready)
// 購読を解除するには次を呼び出します await hooks.unwatch(reports.ready)
```

## 静的な購読

受信側の `actions.subscriptions` で、フィールドの URL をそのパッケージが宣言する Action に対応付けます。サービス名とフィールドの URL はドキュメント Library の `methods` ストアから取得します。この例のキーは `event:ready` です。例の `receive(input: {line: string}): Promise<void>` は受信側の `archive` サービスに属します。このサービスにも Skill、アクセス規則、ドキュメントが必要です。プリミティブ値や配列は `{value: T}` として Action に渡します。

```json
{
  "minirp://hooks/example.reports/ready": {
    "service": "minirp://actions/example.reader/archive",
    "method": "receive"
  }
}
```

ランタイムは配信キュー、タイムアウト、例外をプラグインごとに管理します。キューが満杯ならその静的配信をスキップします。購読が発行側の RPC 権限や Asset の権限を追加することはありません。

ホストのライフサイクルイベントも、`actions.subscriptions` によって受信パッケージ内の `Promise<void>` を返す Action に対応付けます。例えば `minirp://hooks/minirp.app/chat-loaded` を `observe(input: {name: string})` に割り当てます。ホストはプリセットのスコープと権限から参照可能なフィールドを選び、ハンドラーが引数で指定したものを配信します。従来のマニフェストの `hooks` バインディングはローカルコールバック用に残ります。両方を同じイベントに宣言すると、型付き購読が優先されます。

## 必要なドキュメントを読む

ドキュメント Library の `documentation` ストアの `root` レコードには空でない説明が必要です。例えば `{"body":"更新後は ready イベントで購読者に通知します。"}` です。使用方法、制約、例もこの Library に記載します。公開時にホストが TypeScript インターフェース、JSDoc、Hook の参照先を署名付きコピーの `methods` ストアへ書き込み、作成者の他のストアは保持します。`methods` はコンパイラー用です。RPC はメソッド名で、Hook は `event:ready` のようなキーで調べます。

```ts
const doc = await api.library.open(skill.documentation)
try {
    return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("report"))
} finally {
    await doc.close()
}
```

Agent はまず `activate_skill` を呼び、次の `exec` で `await inspect_skill(id)` を使ってドキュメントの URL を取得します。必要なレコードは `skills.library.transaction` で読み取ります。モデル用ツールを提供するのは、メタ Skill の skill-management と codemode だけです。

[組み込み Skill 一覧](host-skills.md)、[ファイルと Library](library.md)、[パッケージ化と署名検証](packaging.md)も参照してください。

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · **日本語** · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
