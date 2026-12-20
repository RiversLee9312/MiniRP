# Library とコンテナーのファイル

`api.Storage.listLibraries()` で利用できるライブラリとパラメーター付きクエリを確認します。`kind` と `scope` を `getLibrary` に渡すと AssetURL を取得できます。提供元が監視に対応する場合、`Library.watch(url)` は確定済みの変更を通知します。`read` で読み直します。復元可能な Flow は `Communications.subscribeFlow({flow})` で Inbox に配信できます。

Library のスコープは `await using` で管理します。読み取りに `api.Library.read(url)`、編集に `api.Library.transform(url)` を使います。スコープを抜けると `await using` が自動的に `finish()` を呼び、成功した編集を確定します。Library 操作が失敗した場合はトランザクションを取り消します。URL は `api.Storage.getLibrary(kind, scope)` またはドキュメントの参照から取得し、ホストが使用時に権限を再確認します。

マニュアルの `index` ストアの `root` レコードには各トピックの `key`、`title`、`sections`、`assetUrl: AssetURL` が含まれます。`topics` ストアはトピックのテキストキーを使い、`text` と `assetUrl: AssetURL` を保持します。

`getLibrary("catalog")` で得られる公開知識カタログの `entries` ストアは AssetURL オブジェクトをキーに使います。各レコードには `assetUrl: AssetURL`、`library: AssetURL`、`title`、`description`、`writable` が含まれます。読み取り、検索、権限のある編集にはエントリの `assetUrl` オブジェクトをそのまま渡します。`library` は所属 Library のインデックス Asset を指します。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        await using edit = await api.Library.transform(asset)
        if (edit.version === 0) {
            const schema = await edit.upgrade(1)
            await schema.createStore("notes", { keyPath: "id" })
            await schema.createIndex("notes", "title", "title", { unique: true })
        }
        const notes = edit.store("notes")
        await notes.put({ id: "today", title: "Night sky", body: "The first star" })
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL` はストレージコンテナーを、`PathURL` はファイルまたはディレクトリを識別します。どちらも元の所有者に属します。プラグインの識別にはパッケージ名と署名証明書を使います。
- `getDirectory(container, "")` はルートの PathURL を返し、`stat(path)` はファイルまたはディレクトリを調べます。`rename(path, newName)` は同じ親内で名前を変更し、`move` と同じロック・競合規則に従います。ルートと管理対象ファイルは名前を変更できません。
- `api.ContainerFS.open` は既定で読み取り専用です。書き込みハンドルが開いている間、同じファイルの別の読み取り、書き込みハンドルは開けません。呼び出しの終了時にホストは残りのハンドルを解放し、未コミットのトランザクションを中止します。
- `api.Assets.openRead` は読み取り可能なバイトストリーム、`api.Assets.openWrite` は書き込み可能なバイトストリームを返します。閉じるとアトミックに置き換えます。データベースを開いている間は直接ファイルに書き込まないでください。
- 別のプラグインにリソースを共有するには、`api.Assets.grant(asset, packageName, ["read"])` が返す URL を使います。付与した権限は発行時のプリセットでのみ有効です。アクセスのたびに、元の所有者、中間の再委譲者、受信者の署名による識別情報、有効状態、プリセットのスコープを確認します。権限の再委譲には `ownership` と渡す権限のそれぞれが必要です。付与を取り消すと下流の付与も取り消されます。受信者への通知前に書き込みハンドルを閉じてください。
- `store.iterate(range, direction)` は非同期反復子を返します。インデックスには `unique` と `multiEntry` を指定できます。文字列フィールドは FTS5 に自動で登録され、3 文字未満の検索は短い文字列の照合になります。ベクトルインデックスでは `dimensions` を明示し、`index.nearest(vector, limit)` で厳密なコサイン類似度検索をします。
- `LibraryKey` には文字列、数値、標準の `TypedURL<URLType>` オブジェクト、および `["entry", assetUrl]` のような複合配列キーを使用できます。読み取り、書き込み、範囲境界（`only`、`lower`、`upper`）、カーソルで共通のキー型を使います。URL キーにはオブジェクトを渡し、カーソルが返す `key` と `primaryKey` はその後の検索にも使えます。個別の Library でキー型を制限できます。
- 同じ読み書きトランザクションで行を削除するには `for await (const row of store.iterate()) await store.delete(row.primaryKey)` を使います。インデックスカーソルはインデックスキーと主キーの組から再開するため、現在の行を削除しても次の行は飛ばされません。キーの変更で行が未走査の範囲に移ると、同じ行が再び現れることがあります。

## 確定済みの変更を購読する

許可された `memory` と現在のセッションの `history` では、変更と対応する Inbox 通知が同じトランザクションで保存されます。通知で Agent を起動でき、同じセッションを開き直すと配信が続きます。

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 通知と `api.Communications.inboxStatus()` の購読情報では、Library のソースは `{type:"library", url:AssetURL}` です。`source.type === "library"` の場合は `source.url` をそのまま `api.Library.read` に渡します。

履歴をインポートしても過去の通知は送信されません。履歴通知を受けて生成した応答は履歴で読め、ライブ Flow でも監視できます。その応答は同じ履歴購読には再配信されないため、Agent が繰り返し起動することを防ぎます。

`world`、`facts`、ルーム単位の `research` は現在アクセスが許可されているルームを監視します。プリセット単位の `research` と `knowledge` は現在アクセスが許可されているプリセットのリソースを監視します。同じセッションを開き直すと購読が再開され、関連する変更がコミットされたときに `invalidate` を発行します。キャッシュに未登録の調査ドラフトは通知を発行しません。ルームとプリセットの各監視ソースでは直近 64 件の変更リビジョンを補完できます。通知後は `await using` と `Library.read` で最新のレコードを読みます。

`chats` Library も `Library.watch(url)` による永続購読に対応します。一覧ビューと管理ビューは呼び出し元に見えるチャット一覧とメンバーの変更を監視します。`history` ビューはさらに、特定の Chat UUID に属する閲覧許可済みの履歴を監視します。`current:true` を指定しても得られた URL は選択時の Chat に固定されます。`query`、`before`、`limit` は読み取りだけに影響します。通知は許可された投影のコミット済みリビジョンを伝え、他者のプライベートチャットや参加前の閲覧できないメッセージへのアクセス境界を守ります。権限やメンバー資格、許可されたロールが失われると購読は無効になります。再参加後は新たに購読します。有効な購読は同じセッションを開き直すとリビジョンを補完できます。分岐には監視登録を引き継ぎません。

他の投影では `Storage.listLibraries()` の `watch` モード、提供元が対応する機能、現在の権限を確認します。Inbox での購読には復元可能なソースが必要です。

## テキスト埋め込みとベクトルインデックス

モデル設定で、テキスト埋め込み専用の OpenAI 互換プロバイダーとモデルを選びます。埋め込みは既定で無効で、両方の割り当てモードでこの設定を共用します。明示的に呼び出した場合だけ指定したテキストをプロバイダーへ送ります。プラグインには `model` 権限の宣言が必要です。Agent は `await api.Library.embed(text)` を使います。

```ts
const vector = await api.Library.embed("港の潮汐")
await using db = await api.Library.read(asset)
return await db.store("notes").index("similarity").nearest(vector, 5)
```

アップグレードトランザクション内で `schema.createIndex("notes", "similarity", "vector", {dimensions: vector.length})` を呼んでインデックスを作り、各レコードに `vector` を書き込みます。埋め込みのネットワークリクエストはトランザクションの外で待ちます。埋め込みモデルを変えた場合は、既存レコードのベクトルを作り直し、検索にも同じモデルを使います。

## Linux 作業コンテナー

作業コンテナーは Alpine Linux 3.25 ARM64（`aarch64`）を使用します。更新時に既存のファイル、チェックポイント、分岐は保持されます。旧 x86-64 ELF、Python のネイティブ拡張、npm のネイティブ依存関係は必要に応じて Linux ARM64 向けに再ビルドしてください。

`workspace.execute` を宣言した署名付きプラグインは、作業コンテナーを持つ Agent が Action を呼び出している間、そのコンテナーにアクセスできます。権限は Linux 作業ディレクトリ全体とコマンド実行に及びます。信頼できるプラグインにのみ付与してください。プレビュー、通常のバックグラウンド通知、作業コンテナーがないセッションはコマンドを実行できません。プラグインの非公開ストレージの ContainerURL も実行には使えません。

`Workspace.shell(input)` は現在の実行内で結果を待ちます。バックグラウンドで実行するには `Workspace.startShell(input)` を使い、戻り値の `id` を `watchShell({id})` または `waitShell({id})` に渡します。Agent は `Communications.subscribeFlow({flow})` でセッションの Inbox に Flow を購読できます。読み取りを終えるとリーダーが解放されます。ジョブ自体の取り消しには `cancelShell({id})` を使います。出力の AssetURL にも権限が適用されます。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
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

作業コンテナーの URL は現在の呼び出しに限り有効です。プラグインデータに保存しても実行権限は延長されません。呼び出されるサービスはそれぞれ実行権限を宣言する必要があります。

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · **日本語** · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
