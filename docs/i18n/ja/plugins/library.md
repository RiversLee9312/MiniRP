# Library とコンテナーのファイル

`api.Storage.listLibraries()` で利用できるライブラリとパラメーター付きクエリを確認します。`kind` と `scope` を `getLibraryAssetURL` に渡すと AssetURL を取得できます。提供元が監視に対応する場合、`Library.watch(url)` は確定済みの変更を通知します。`read` で読み直します。復元可能な Flow は `Communications.subscribeFlow({flow})` で Inbox に配信できます。

Library のスコープは `await using` で管理します。読み取りに `api.Library.read(url)`、編集に `api.Library.modify(url)` を使います。スコープを抜けると `await using` が自動的に `finish()` を呼び、成功した編集を確定します。Library 操作が失敗した場合はトランザクションを取り消します。URL は `api.Storage.getLibraryAssetURL(kind, scope)` またはドキュメントの参照から取得し、ホストが使用時に権限を再確認します。

マニュアルの `knowledge` テーブルでは `id` で章を検索できます。各行には `id`、`title`、`summary`、`content` があり、任意で `order` を指定できます。

```js
await using manual = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))
const [chapter] = await Selector.where(Selector.key().eq("development")).select(manual.tables.knowledge).result()
return chapter.content
```

`getLibraryAssetURL("catalog", {})` で得られる公開知識カタログの `entries` ストアは AssetURL オブジェクトをキーに使います。各レコードには `assetUrl: AssetURL`、`library: AssetURL`、`title`、`description`、`writable` が含まれます。読み取り、検索、権限のある編集にはエントリの `assetUrl` オブジェクトをそのまま渡します。`library` は所属 Library のインデックス Asset を指します。

`await api.Storage.getLibraryAssetURL("flows", {})` は、現在の実行から参照できる通知だけを含む読み取り専用の Library を返します。

空の Library は `Library.init(url, schema)` で初期化します。`Library.upgrade(url)` でアップグレードを開始し、`mutableSchema()` の変更を記述順に適用します。スキーマ変更のコミット時にホストがバージョンを進めます。`finish()` はトランザクションをコミットし、`cancel()` は変更を取り消します。主キーは必須で一意です。

`select` は遅延評価され、`await selected.result()` でデータを読み取ります。`await transform.apply(selected)` は直ちに書き込みを実行して対象件数を返します。`finish()` でトランザクションを確定します。

```js
const rows = [{name:"R1", ohms:100, count:3}, {name:"R2", ohms:220, count:0}]
const r = Selector.itemTemplate(rows)
const inStock = Selector.where(r.ohms.gte(100)).where(r.count.gt(0))
const selected = inStock.orderBy(r.ohms, "asc").offset(0).limit(10).select(rows)
const before = await selected.result()
await Transform.set(r.count, r.count.sub(1)).apply(selected)
await Transform.insert({name:"R3", ohms:330, count:5}).apply(rows)
await Transform.delete().apply(Selector.where(r.count.eq(0)).select(rows))
```

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainerAssetURL("plugin", {})
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const view = await api.Library.read(asset)
        const version = view.schema().version
        await view.finish()
        const allowed = {status:"allowed"} as const
        const text = (unique = false) => ({
            type:"string" as const, optional:false, unique, constraints:null,
            access:{read:allowed, insert:allowed, update:allowed}
        })
        const schema = {version:1, access:{read:allowed, modify:allowed, upgrade:allowed, watch:allowed},
            tables:{notes:{
                primaryKey:"id", fields:{id:text(true), title:text(), body:text()},
                access:{read:allowed, insert:allowed, update:allowed, remove:allowed,
                    removeAll:allowed, rows:Selector.all()},
                indexes:{title:{kind:"key" as const, keyPath:"title", unique:true, multiEntry:false}}
            }}}
        await using edit = version === 0
            ? await api.Library.init(asset, schema)
            : await api.Library.modify(asset)
        const notes = edit.tables.notes
        const today = Selector.where(Selector.key().eq("today")).select(notes)
        const note = {id:"today", title:"Night sky", body:"The first star"}
        if ((await today.result()).length)
            await Transform.set(Selector.value(), note).apply(today)
        else
            await Transform.insert(note).apply(notes)
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL` はストレージコンテナーを、`PathURL` はファイルまたはディレクトリを識別します。どちらも元の所有者に属します。プラグインの識別にはパッケージ名と署名証明書を使います。
- PresetAgent は `PluginDev.projectOpen({id})` で既存の下書きを開くか、`projectCreate({name})` で新規作成します。`api.Storage.getContainerAssetURL("pluginDraft", {})` で現在のプロジェクトのコンテナーを取得し、ContainerFS で `manifest.library` を開いて、`manifest` ストアの `root` キーを読み取ります。
- `getDirectory(container, "")` はルートの PathURL を返し、`stat(path)` はファイルまたはディレクトリを調べます。`rename(path, newName)` は同じ親内で名前を変更し、`move` と同じロック・競合規則に従います。ルートと管理対象ファイルは名前を変更できません。
- `api.ContainerFS.open` は既定で読み取り専用です。書き込みハンドルが開いている間、同じファイルの別の読み取り、書き込みハンドルは開けません。呼び出しの終了時にホストは残りのハンドルを解放し、未コミットのトランザクションを中止します。
- `api.Assets.openRead` は読み取り可能なバイトストリーム、`api.Assets.openWrite` は書き込み可能なバイトストリームを返します。閉じるとアトミックに置き換えます。データベースを開いている間は直接ファイルに書き込まないでください。
- 別のプラグインにリソースを共有するには、`api.Assets.grant(asset, packageName, ["read"])` が返す URL を使います。付与した権限は発行時のプリセットでのみ有効です。アクセスのたびに、元の所有者、中間の再委譲者、受信者の署名による識別情報、有効状態、プリセットのスコープを確認します。権限の再委譲には `ownership` と渡す権限のそれぞれが必要です。付与を取り消すと下流の付与も取り消されます。受信者への通知前に書き込みハンドルを閉じてください。
- `LibraryKey` には文字列、数値、型付き URL オブジェクト、および `["entry", assetUrl]` のような複合キーを使用できます。URL キーはオブジェクト全体を `Selector.key().eq(assetUrl)` に渡します。個別の Library でキー型を制限できます。

## キー範囲、全文検索、ベクトルクエリ

Library のテーブルに対する `result()` はレコードの配列を返します。キーの完全一致検索では、一致したレコードが先頭に入ります。一致がなければ空の配列になります。次のページを取得するには、前のページの最後のキーを `afterKey` に指定します。

```js
await using db = await api.Library.read(url)
const papers = db.tables.papers
const key = Selector.key()
const value = Selector.value()
const page = await Selector.where(key.gt(afterKey))
    .orderBy(key).limit(20).select(papers).result({key, value})
const matches = await Selector.where(value.matchesText("電子部品"))
    .limit(20).select(papers).result({key, value})
```

`matchesText` はレコードのテキスト値からフレーズを探します。特定の文字列フィールドだけを検索するには `Selector.field("title").matchesText(phrase)` を使います。

ベクトル検索には、テーブルの `indexes` に `semantic: {kind: "vector", keyPath: "embedding", dimensions: 3}` のようなインデックスを追加し、`embedding` を `array` フィールドとして宣言します。コサイン類似度の式を使って絞り込み、並べ替え、スコアを取得できます。ベクトルの次元は宣言と一致し、各成分は有限値で、ノルムは 0 以外である必要があります。インデックスの定義は `db.schema()` で取得できます。

```js
const score = Selector.field("embedding").cosineSimilarity([1, 0, 0])
const ranked = await Selector.where(score.ne(null))
    .orderBy(score, "desc").limit(10).select(papers).result({key, value, score})
```

## プリセットとテンプレートの編集（PresetEditing）

`PresetEditing` は `api.Storage.getContainerAssetURL("preset", {})` で現在のプリセットのコンテナーを取得します。コンテナーが一覧するのは `preset.library`、`templates/<role>.library`、`catalog.library` だけです。これらはホストが管理する実際の SQLite Library で、所有権、ファイル名、名前変更はホストが管理します。元のバイト列は Assets や LibraryFile として直接公開されず、標準の `api.Library.modify(url)` または `api.Library.read(url)` で読み書きし、編集のたびにファイルハンドルを閉じます。`preset.library` の `preset` ストアと `templates/<role>.library` の `template` ストアは `"root"` キーの編集可能な作業版を保持し、ホスト専用の `runnable` ストアが最後に検証済みの実行版を保持します。編集ロールから `runnable` は見えず、変更もできません。`catalog.library` は読み取り専用の `catalog` ストア（キー `"root"`）を一つだけ持ち、ホストが利用可能なテンプレートとインストール済み背景から `templates` と `backgrounds` の一覧を生成します。

`select` は遅延評価され、`await selected.result()` でデータを読み取ります。`await transform.apply(selected)` は直ちに書き込みを実行して対象件数を返します。`finish()` でトランザクションを確定します。

```js
await using db = await api.Library.modify(url)
const selected = Selector.where(Selector.key().eq("root")).select(db.tables[store])
const [doc] = await selected.result()
update(doc)
await Transform.set(Selector.value(), doc).apply(selected)
await db.finish()
return db.diagnostic
```

プリセットとテンプレートの Library にはホストが固定した複合権限が適用され、ファイルハンドルのアクセス、`LibraryPolicy` のストア読み書き規則、フィールドの読み書き規則、レコードスキーマがまとめて検査されます。`preset` ストアでは宣言済みのプリセットフィールドを編集できますが、`id` や `agentTemplateAssets` などの識別・ホストフィールドは編集ロールから書き換えられません。`template` ストアで編集できるのは `name` と `instructions` だけで、`role`、`url`、識別フィールドはホストが管理します。初回編集ではプリセット所有のテンプレートコピーを作成し、`agentTemplates[role]` を更新します。呼び出し元はロールを選べず、ストアの作成・削除、`root` レコードの削除・クリア、`runnable` の読み書きもできません。`catalog` は編集ロールには読み取り専用で、書き込みは拒否されます。カタログファイル自体もホストが元のバイト列を管理し、破損時は `.before-catalog-repair` を保持して現在利用可能なリソースから再構築します。

古い `.json` プリセットの初回読み取りでは `preset.library` を作成し、元の JSON は変わりません。`runnable` のない古いプリセットやテンプレート Library は初回オープン時に二つのストア構造へ移行され、元のバイト列をそれぞれ `preset.library.before-preset-editing` または `templates/<role>.library.before-template-editing` に保存します。古いセッションの一時編集は作業版へ移行し、元のステージレコードはアーカイブとして保持されます。埋め込みの古い `agentTemplateAssets` を `templates/<role>.library` へ移行するとき、既存のプリセット Library は `preset.library.before-template-assets` バックアップを保持します。既存のテンプレートファイルが優先され、上書きされません。テンプレートの構造移行、破損修復、再割り当てでは `templates/<role>.library.before-template-editing`、`.before-template-repair`、`.before-template-reassignment` の元の写しを、プリセットの破損修復では `preset.library.before-repair` を保持します。既存のバックアップは上書きされず、破損ファイルは隔離され、ほかのプリセットは引き続き使えます。

組み込みテンプレートは公開テンプレート API から引き続き利用できます。各ロールは `minirp://assets/minirp.base/agent-<role>` の公開 `application/vnd.sqlite3` テンプレート Library を持ち（たとえば `subagentSpawn` には `agent-temporary` を使えます）、レコードは従来どおり `template/root` の `url`、`role`、`name`、`instructions` です。プラグインマニフェストの `agentTemplates` も同じテンプレート解決入口で、自パッケージの公開テンプレート Library を列挙できます。

## 確定済みの変更を購読する

許可された `memory` と現在のセッションの `history` では、変更と対応する Inbox 通知が同じトランザクションで保存されます。通知で Agent を起動でき、同じセッションを開き直すと配信が続きます。

```js
const url = await api.Storage.getLibraryAssetURL("memory", {})
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 通知と `api.Communications.inboxStatus()` の購読情報では、Library のソースは `{type:"library", url:AssetURL}` です。`source.type === "library"` の場合は `source.url` をそのまま `api.Library.read` に渡します。購読一覧は Inbox に属し Outbox タスクではありません。完全な購読ペイロードはスクリプトが `Library.read` または `Library.watch` Flow で読みます。

Inbox の Flow 通知は、通知 ID、ソース、リビジョン、ステータスなどの位置情報だけを運びます。通知を受けたら、`await api.Storage.getLibraryAssetURL("flows", {})` と `api.Library.read` で元の値を読み取ります。`values` ストアは通知 ID をキーに完全な元の値を保存し、`notifications` ストアは `{id,source,mode,revision,status,value}` を保存します。読み取り時に現在の権限を再確認し、取り消し、署名 ID の変更、または分岐の切断点以降は読み取れません。

Room および Preset Library の `Library.watch(url)` Shared 購読で、観測履歴が保持ウィンドウを超えた場合、epoch がリセットされた場合、または履歴が不連続になった場合、位置情報だけを含むギャップ通知を受け取ります。`kind: "gap"`、`needsResync: true`、`reason` は `"retention"`、`"epoch"` または `"discontinuity"` です。業務ペイロードは含まれず、`flows` Library の `values` や `notifications` もこのギャップの偽値を生成しません。ギャップ通知の発行後、購読カーソルは現在のリビジョンへ進みます。現在の Library を読み直してから、以降のイベントを消費してください。Hook journal のグローバル `seq` が異なるソース間で飛ぶのは正常で、数字が連続しないだけでギャップを誤報することはありません。

履歴をインポートしても過去の通知は送信されません。履歴通知を受けて生成した応答は履歴で読め、ライブ Flow でも監視できます。その応答は同じ履歴購読には再配信されないため、Agent が繰り返し起動することを防ぎます。

`world`、ルーム単位の `knowledge`、ルーム単位の `searchCache`は現在許可されているルームを監視します。プリセット単位の `searchCache` とプリセット編集コンテキストの `knowledge` シードは現在許可されているプリセットのリソースを監視します。各ルームの `knowledge` は独立したスナップショットであり、その後のプリセットシードの変更はそのルームを変更せず、購読にも通知しません。同じセッションを開き直すと購読が再開され、関連する変更がコミットされたときに `invalidate` を発行します。通知はホストがキャッシュレコードをコミットした後にだけ発行されます。ルームとプリセットの各監視ソースでは直近 64 件の変更リビジョンを補完できます。通知後は `await using` と `Library.read` で最新のレコードを読みます。

`chats` Library も `Library.watch(url)` による永続購読に対応します。一覧ビューと管理ビューは呼び出し元に見えるチャット一覧とメンバーの変更を監視します。`history` ビューはさらに、特定の Chat UUID に属する閲覧許可済みの履歴を監視します。`current:true` を指定しても得られた URL は選択時の Chat に固定されます。`query`、`before`、`limit` は読み取りだけに影響します。通知は許可された投影のコミット済みリビジョンを伝え、他者のプライベートチャットや参加前の閲覧できないメッセージへのアクセス境界を守ります。権限やメンバー資格、許可されたロールが失われると購読は無効になります。再参加後は新たに購読します。有効な購読は同じセッションを開き直すとリビジョンを補完できます。分岐には監視登録を引き継ぎません。

他の投影では `Storage.listLibraries()` の `watch` モード、提供元が対応する機能、現在の権限を確認します。Inbox での購読には復元可能なソースが必要です。

## テキスト埋め込みとベクトルインデックス

モデル設定で、テキスト埋め込み専用の OpenAI 互換プロバイダーとモデルを選びます。埋め込みは既定で無効で、両方の割り当てモードでこの設定を共用します。明示的に呼び出した場合だけ指定したテキストをプロバイダーへ送ります。プラグインには `model` 権限の宣言が必要です。Agent は `await api.Library.embed(text)` を使います。

```ts
const vector = await api.Library.embed("港の潮汐")
return vector
```

## Linux 作業コンテナー

作業コンテナーは Alpine Linux 3.25 ARM64（`aarch64`）を使用します。更新時に既存のファイル、チェックポイント、分岐は保持されます。旧 x86-64 ELF、Python のネイティブ拡張、npm のネイティブ依存関係は必要に応じて Linux ARM64 向けに再ビルドしてください。

`workspace.execute` を宣言した署名付きプラグインは、作業コンテナーを持つ Agent が Action を呼び出している間、そのコンテナーにアクセスできます。権限は Linux 作業ディレクトリ全体とコマンド実行に及びます。信頼できるプラグインにのみ付与してください。プレビュー、通常のバックグラウンド通知、作業コンテナーがないセッションはコマンドを実行できません。プラグインの非公開ストレージの ContainerURL も実行には使えません。

`Workspace.shell(input)` は現在の実行内で結果を待ち、stdout と stderr を統合してゲストの出力上限まで完全に届けます。上限を超えると明確に失敗します。`Workspace.startShell(input)` は `ValueTask<ShellController,ShellOutput>` を返します。Shell のジョブは起動したセッションの Outbox が管理し、作成した `exec` が終了しても取り消されません。`task.watch()` で `SharedFlow<ShellOutput>` を、`task.readHistory({cursor?,limit?})` で履歴を（引数を省略すると既定の履歴）、`task.controller.cancel()` でキャンセル要求を扱います。`const outbox = await api.Skills.open("Outbox")` の後、`outbox.listTasks()` と `outbox.getTask({id})` で同じタスク参照を取得できます。終態には作成時に決まり完全な出力を書き込む固有の AssetURL があり、リソース権限の対象です。出力値はサイズによって Asset に置き換わりません。旧 `waitShell`、`watchShell`、`cancelShell` は削除され、`startShell` は `StateFlow` を公開しなくなりました。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainerAssetURL("workspace", {})
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await ReadableStream.from([await api.Text.encode("done")]).pipeTo(await api.Assets.openWrite(asset))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS は `/workspace` 内の通常のファイルとディレクトリに相対パスでアクセスし、境界外へのパスやシンボリックリンクは拒否します。ファイルの読み取りは開いた時点のバージョンのスナップショットを使います。書き込みや Library のコミット後の内容はシェルから確認できます。シェルがファイルを変更した場合は、以前のハンドルを閉じ、開き直して変更をマージしてから再試行します。複数の読み取りは同時に行えますが、書き込みは排他的です。1 回のファイル転送は最大 128 MiB です。作業コンテナー内のファイルは `ownership` を指定できず、直接再委譲できません。

作業コンテナーの URL は現在の呼び出しに限り有効です。プラグインデータに保存しても実行権限は延長されません。呼び出される Skill はそれぞれ実行権限を宣言する必要があります。

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · **日本語** · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
