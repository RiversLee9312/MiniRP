# プラグインと Skill

すべての公開機能は標準の Skill モデルを使います。Skill 名は PascalCase、Action・Hook・引数は camelCase です。利用できる機能が不明な場合は `api.Skills.list()` を実行し、有効化後の契約を `inspect(url)` で確認します。呼び出しには `open(url)` を使います。Agent は一覧の SkillURL をモデル用の `activateSkill` に渡します。プラグインは許可された Skill を直接検索できます。Assets は対象の Agent で既定で有効です。

## 公開名

- プラグインのパッケージ名は、ASCII の小文字、数字、ピリオドを 1～150 文字使用します。先頭と末尾は英小文字か数字にします。有効な例は `example.reports2`、`7tools`、`example..reports` です。ホストは `base`、`minirp`、`minichat` と、後者 2 つで始まるドット区切りの名前空間を予約しています。
- Skill、宣言した型、インポートした型とそのローカルエイリアスには `RoomReports` や `SavedLine2` のように PascalCase (`[A-Z][A-Za-z0-9]*`) を使います。Action、Hook、メソッド、引数、フィールドには `readReport`、`onReport`、`roomId` のように camelCase (`[a-z][A-Za-z0-9]*`) を使います。先頭の英字以降には ASCII の英字と数字のみ使用できます。`room_reports`、`Saved_Line`、`room-id` は無効です。
- `api.Library` の `Library` は Skill 名です。`Selector` は型とコンストラクターの名前です。`constructor`、`[Symbol.asyncIterator]`、TypeScript のインデックスシグネチャは言語の構文です。
- ホストは旧名で署名済みのパッケージも識別できます。旧名にアンダースコアが含まれるパッケージを公開するには、規則に沿った新しい名前が必要です。パッケージ名は署名された ID の一部なので、URL と依存関係の宣言も更新してください。

## Ripgrep：検索と編集

検索パターンと `find` の長さは 1〜1,048,576 単位です。文字列は UTF-16 コード単位、バイナリはバイト単位です。

`await api.Ripgrep.search(options)` と `await api.Ripgrep.replace(options)` を使用し、`string`、`blob`、`asset`、`path` のいずれか一つを指定します。文字列の位置は UTF-16 コード単位、バイナリはバイト単位です。Blob の MIME は保持され、Asset と PathURL はホストが認可を確認します。

大きな通常ファイルではリテラルを検索し、結果の `start`、`end`、`version` を置換に渡します。ContainerFS は範囲指定のみの編集をストリーム処理し、公開前に元のバージョンを検証します。正規表現検索と `find` 置換では最大 128 MiB の通常ファイルをメモリに読み込みます。`.library` にはレコードキーと JSON Pointer を使います。破損したライブラリはテキストとして編集できません。

検索には `pattern`、`regex`、`caseSensitive`、`before`、`after`、`limit`、`offset`、`mode` を指定できます。結果には `start`、`end` とキャプチャが含まれ、`mode: "files"` はページ単位の `files` と `fileCount` を返します。

編集はすべて元の入力に対して行います。`{start,end,replace?,expect?}` は半開区間の置換で、同じ位置なら挿入、置換値の省略は削除です。`{find,replace?,all?}` は既定で一意の一致を要求します。正規表現編集では `{find,regex:true,replace,all?}` と `$1`、`$<name>`、`$&`、`$$` を使えます。無効または競合する編集は事前検証に失敗し、`dryRun` は公開しません。ディレクトリは全対象を事前検証後、ファイルごとに原子的にコミットします。同時変更や中断時は先行ファイルがコミット済みの場合があり、エラーに失敗した PathURL が示されます。

## 1 回の呼び出しから始める

プラグインは TypeScript で開発し、公開時に JavaScript にコンパイルします。Agent は Code Mode で PsychoScript を使って有効化した Skill を呼び出します。どちらの呼び出し元も同じ Skill 契約を使います。

公開する機能はすべて Skill からエクスポートします。プラグインは内部ハンドラーやイベントソースも登録できます。別のプラグインが呼び出しや購読を行うには、エクスポート元の Skill のアクセスチェックを通る必要があります。URL が分かっても権限は得られません。

## プラグイン専用の Skill を宣言する

`manifest.library` の `manifest` ストアにある `root` レコードを編集します。次の例ではプラグインの識別情報とエントリーポイントを省略しています。パッケージ名は `example.reports` です。

```json
{
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{"type": "asset", "href": "minirp://assets/example.reports/guide"}]
}
```

各 Skill に対して、同じパッケージ内に公開の読み取り専用 Library を 1 つ用意します。`manifest.skills` にはその AssetURL だけを列挙します。各 Library には 6 個のテーブルが必要です。

名前とアクセス権は `metadata/root`、呼び出し契約は `actions` と `hooks`、型の定義と参照は `exportedTypes` と `importedTypes`、カードは `cards` に格納します。`guide` に `{library,table}` を指定すると、別の Library の記事を参照できます。

型の宣言と参照には `package.Skill.Type` を使います。両テーブルのキーは `id` と同じで、例えば `example.reports.Reports.ShiftReport` です。別名は TypeScript ソース内だけで使います。

SDK や同じパッケージの型には `{id}` を使います。外部パッケージの場合、`dotnet run --project sdk/MiniRP.Plugin.Tool -- type identify <provider.plugin> <package.Skill.Type>` が `{id, signer, version, digest}` を出力します。元の署名済みアーカイブを `type-dependencies/<package>.plugin` に置きます。パッケージの作成時と読み込み時に署名者、`metadata.version`、署名された型依存関係のダイジェストを照合し、Action の引数や戻り値、Hook の値の RPC 検証を生成します。実行時にも使うパッケージは `dependencies` に記述します。

`metadata/root`

```json
{
  "name": "Reports", "version": 1, "title": "Reports", "summary": "Save and refresh reports.",
  "important": "Keep credentials out of reports.",
  "access": { "plugins": ["protected"] }
}
```

## 旧バージョンから移行する

実装は `globalThis.skills.Reports`、ローカルのコールバックは `globalThis.handlers` に登録します。所有者は `api.Hooks.source(skillUrl)` で Hook を発行します。

インストール済みの署名付きパッケージを更新するときは、短い ID、パッケージ名、署名証明書を維持します。古いパッケージは更新まで無効です。更新後、旧 `db` API を使っていたスコープに初めて `api.Storage.getContainerAssetURL("plugin", {scope:scope})` でアクセスすると、そのスコープのデータが移行されます。`api.ContainerFS` で `data.library` を開き、`api.Library` の `entries` ストアを元のキーで読み取り、更新します。移行したレコードには `content`、`revision`、`updatedAt` が含まれます。ホストは移行を検証してから切り替え、復元用に旧データベースを残します。`session`、`chat`、`room`、`preset` は現在の呼び出しコンテキストで決まります。既存の `state.library` も別途開けます。

`actions/<name>.assetResult` → `true` · `AssetURL` / `AssetURL[]`

`actions/report` の `"presentation":{"arguments":"report-input","result":"report-output"}` から、同じ Skill Library の `cards` にある読み取り専用カードを参照します。片方のフィールドだけでも指定できます。

## アクセス範囲を選ぶ

- `access.plugins` は `private`、`protected`、`public`、指定の `{packageName, signer}` を受け付けます。signer は 64 桁の SHA-256 証明書フィンガープリントです。旧 `*` は公開を意味します。`same-signer` は双方がグループ未指定の場合のみ従来の証明書照合を使い、それ以外は同じグループも必要です。
- `access.visibility` は追加制限です。`private` は自身のみ、`protected` は同じ信頼グループ、`public` でも役割またはプラグインの許可、プリセット範囲、リソース権限が必要です。
- プラグインの `groupId` は逆ドメイン形式で、既定はパッケージ名です。ホストは証明書フィンガープリントを検証し、異なる署名者の同一グループを拒否します。プリセットも同形式のグループを指定できますが、信頼はそのプリセット内に限られます。既定は UUID で分離され、コピーや名前一致では権限を得ません。`base` は予約済みです。
- Skill メソッドは `(input, api)` を受け取ります。`api.Harness.selfUUID` と `callerUUID` は現在の主体と直接の呼び出し元、`execution` と `callerExecution` は各実行を識別します。`await api.Harness.getCaller()` または `await api.Harness.getExecution(id)` で現在または直接上流を確認します。入れ子の呼び出しはさらに上流の権限を継承しません。UUID は認証情報ではありません。
- `access.agents` に Agent のロールを列挙します。このフィールドがない場合、Agent は Skill を参照できません。一覧にあるロールの Agent が Skill を有効化すると利用できます。
- 両方を組み合わせられます。ランタイムは署名、インストール状態、プリセットのスコープも確認します。AssetURL を渡す場合は、Asset 自体のアクセス規則も適用されます。

## プラグインで Skill を見つけて使う

`await api.Skills.open(nameOrURL)` で Skill を開きます。同名の Skill がある場合は完全な SkillURL を指定します。Hook はクライアントの読み取り専用フィールドです。

ホストは文字列リテラルをストリーム検索し、大文字小文字、前後の文脈、ページ分割に対応します。非常に長い文脈行はメモリに保持されます。正規表現検索と置換にはリソース単位のサイズ制限があります。正規表現は JavaScript 形式ですが、一部の境界的な式はホストとローカルで異なる場合があります。

Harness と組み込みプラグインも同じ契約に従います。公開 C# Action と読み取り専用の `SkillHook<T>` は、所有する Skill に登録します。検出、バインド、実行、読み取り、購読では、登録された契約で現在の呼び出し元の権限を確認します。ショートカットも同じ認可済み Skill クライアント を使います。内部アドレスや特権で登録や認可を迂回することは禁止です。

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** 報告を保存して保存した値を返します。 */
    report(input: { line: string }): Promise<{ line: string }>
    /** 保存後に最新の報告を発行します。 */
    readonly ready: HookField<{ line: string }>
}
```

実装は `globalThis.skills.Reports`、ローカルのコールバックは `globalThis.handlers` に登録します。所有者は `api.Hooks.source(skillUrl)` で Hook を発行します。

```ts
const skillUrl = {type:"skill",href:"minirp://skills/example.reports/Reports"} as const
const output = api.Hooks.source<Reports>(skillUrl)
await output.ready.emit({ line: "引き継ぎ完了" })
```

`await api.Skills.open(nameOrURL)` で Skill を開きます。同名の Skill がある場合は完全な SkillURL を指定します。Hook はクライアントの読み取り専用フィールドです。

```ts
const reports = await api.Skills.open<Reports>(skillUrl)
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

`actions.subscriptions` · `source: HookURL` → `target: {skill: SkillURL, method: string}`

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"skill":{"type":"skill","href":"minirp://skills/example.reader/Archive"},"method":"receive"}
}]
```

ランタイムは配信キュー、タイムアウト、例外をプラグインごとに管理します。静的な Hook 通知を発行する前に、すべての配信予定リスナーのキュー領域を予約します。いずれかのキューが満杯なら、発行は副作用を生じる前に失敗するため呼び出し側は再試行でき、通知が受理されたのに静的な購読をスキップする状況は起こりません。購読が発行側の RPC 権限や Asset の権限を追加することはありません。

ホストのライフサイクルイベントも、`actions.subscriptions` によって受信パッケージ内の `Promise<void>` を返す Action に対応付けます。例えば `minirp://hooks/minirp.app/chat-loaded` を `observe(input: {name: string})` に割り当てます。ホストはプリセットのスコープと権限から参照可能なフィールドを選び、ハンドラーが引数で指定したものを配信します。従来のマニフェストの `hooks` バインディングはローカルコールバック用に残ります。両方を同じイベントに宣言すると、型付き購読が優先されます。

## 必要なドキュメントを読む

SDK の共通型は `await api.Skills.inspect("CodeMode")` で、他の型は権限のある Skill 名を指定して調べます。`exportedTypes` と `importedTypes` は完全なキー `package.Skill.Type` で検索します。

```ts
await using doc = await api.Library.read(skill.documentation)
return (await Selector.where(Selector.key().eq("report")).select(doc.tables.actions).result())[0]
```

Library のスコープは `await using` で管理します。読み取りに `api.Library.read(url)`、編集に `api.Library.modify(url)` を使います。スコープを抜けると `await using` が自動的に `finish()` を呼び、成功した編集を確定します。Library 操作が失敗した場合はトランザクションを取り消します。URL は `api.Storage.getLibraryAssetURL(kind, scope)` またはドキュメントの参照から取得し、ホストが使用時に権限を再確認します。

[組み込み Skill 一覧](host-skills.md)、[ファイルと Library](library.md)、[パッケージ化と署名検証](packaging.md)も参照してください。

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · **日本語** · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
