# Library とコンテナーのファイル

Library は 1 つずつ独立した SQLite ファイルです。署名済みパッケージ内のドキュメントやテンプレートには `application/vnd.sqlite3` を使います。プラグインは読み取り権限がある AssetURL を `api.Library.openDB(url)` に渡して読み取り専用スナップショットを開けます。パッケージのテンプレートは `template` ストアの `root` レコードに入ります。読み取り後は `await db.close()` を呼びます。バージョンの更新や書き込みトランザクションには書き込み可能なファイルハンドルが必要です。

次の例はプラグインの非公開ディレクトリに 1 件記録します。オブジェクトストアとインデックスの追加・削除は `upgrade` によるバージョン更新時だけ可能です。`db.transaction` はトランザクションを同期的に返します。操作後に `tx.done` を待って自動コミットを確認し、明示的にロールバックするには `tx.abort()` を呼びます。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const db = await api.Library.openDB(asset, 1, {
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            const tx = db.transaction("notes", "readwrite")
            const notes = tx.store
            await notes.put({ id: "today", title: "夜空", body: "最初の星" })
            const results = await notes.search("最初の")
            await tx.done
            return results
        } finally { await db.close() }
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL` はストレージコンテナーを、`PathURL` はファイルまたはディレクトリを識別します。どちらも元の所有者に属します。プラグインの識別にはパッケージ名と署名証明書を使います。
- `getDirectory(container, "")` はルートの PathURL を返し、`stat(path)` はファイルまたはディレクトリを調べます。`rename(path, newName)` は同じ親内で名前を変更し、`move` と同じロック・競合規則に従います。ルートと管理対象ファイルは名前を変更できません。
- `api.ContainerFS.open` は既定で読み取り専用です。書き込みハンドルが開いている間、同じファイルの別の読み取り、書き込みハンドルは開けません。呼び出しの終了時にホストは残りのハンドルを解放し、未コミットのトランザクションを中止します。
- `api.Assets.open` はバイトストリームを返します。`api.Assets.write` は Blob、ArrayBuffer、Uint8Array、バイトストリームを受け取り、完了時にファイルをアトミックに置き換えます。データベースを開いている間はファイルに直接書き込まないでください。
- 別のプラグインにリソースを共有するには、`api.Assets.grant(asset, packageName, ["read"])` が返す URL を使います。付与した権限は発行時のプリセットでのみ有効です。アクセスのたびに、元の所有者、中間の再委譲者、受信者の署名による識別情報、有効状態、プリセットのスコープを確認します。権限の再委譲には `ownership` と渡す権限のそれぞれが必要です。付与を取り消すと下流の付与も取り消されます。受信者への通知前に書き込みハンドルを閉じてください。
- `store.iterate(range, direction)` は非同期反復子を返します。インデックスには `unique` と `multiEntry` を指定できます。文字列フィールドは FTS5 に自動で登録され、3 文字未満の検索は短い文字列の照合になります。ベクトルインデックスでは `dimensions` を明示し、`index.nearest(vector, limit)` で厳密なコサイン類似度検索をします。
- 同じ読み書きトランザクションで行を削除するには `for await (const row of store.iterate()) await store.delete(row.primaryKey)` を使います。インデックスカーソルはインデックスキーと主キーの組から再開するため、現在の行を削除しても次の行は飛ばされません。キーの変更で行が未走査の範囲に移ると、同じ行が再び現れることがあります。

## テキスト埋め込みとベクトルインデックス

モデル設定で、テキスト埋め込み専用の OpenAI 互換プロバイダーとモデルを選びます。埋め込みは既定で無効で、両方の割り当てモードでこの設定を共用します。明示的に呼び出した場合だけ指定したテキストをプロバイダーへ送ります。プラグインには `model` 権限の宣言が必要です。Agent は `await api.Library.embed(text)` を使います。

```ts
const vector = await api.Library.embed("港の潮汐")
const tx = db.transaction("notes", "readonly")
const results = await tx.store.index("similarity").nearest(vector, 5)
await tx.done
```

アップグレードトランザクション内で `store.createIndex("similarity", "vector", {dimensions: vector.length})` を呼んでインデックスを作り、各レコードに `vector` を書き込みます。埋め込みのネットワークリクエストはトランザクションの外で待ちます。埋め込みモデルを変えた場合は、既存レコードのベクトルを作り直し、検索にも同じモデルを使います。

## Linux 作業コンテナー

`workspace.execute` を宣言した署名付きプラグインは、作業コンテナーを持つ Agent が Action を呼び出している間、そのコンテナーにアクセスできます。権限は Linux 作業ディレクトリ全体とコマンド実行に及びます。信頼できるプラグインにのみ付与してください。プレビュー、通常のバックグラウンド通知、作業コンテナーがないセッションはコマンドを実行できません。プラグインの非公開ストレージの ContainerURL も実行には使えません。

ホストが現在の呼び出しに対応するワークスペースを選びます。プラグインと Agent は同じ形式で、`command` と任意の `seconds`、`memoryMiB`、`async` を 1 つのオブジェクトにまとめて渡します。同期実行では `exitCode` と `output`、バックグラウンド実行では `status`、`dbKey`、`assetUrl` が返ります。ContainerURL が必要なのはファイル操作のみです。`await api.Workspace.waitShell({dbKey: job.dbKey})` で同じセッションのジョブの終了を待ち、最終状態と出力の Asset URL を取得します。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await api.Assets.write(asset, await api.Text.encode("done"))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS は `/workspace` 内の通常のファイルとディレクトリに相対パスでアクセスし、境界外へのパスやシンボリックリンクは拒否します。ファイルの読み取りは開いた時点のバージョンのスナップショットを使います。書き込みや Library のコミット後の内容はシェルから確認できます。シェルがファイルを変更した場合は、以前のハンドルを閉じ、開き直して変更をマージしてから再試行します。複数の読み取りは同時に行えますが、書き込みは排他的です。1 回のファイル転送は最大 128 MiB です。作業コンテナー内のファイルは `ownership` を指定できず、直接再委譲できません。

作業コンテナーの URL は現在の呼び出しに限り有効です。プラグインデータに保存しても実行権限は延長されません。呼び出されるサービスはそれぞれ実行権限を宣言する必要があります。

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · **日本語** · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
