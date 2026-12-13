# Library とコンテナーのファイル

Library は 1 つずつ独立した SQLite ファイルです。署名済みパッケージ内のドキュメントやテンプレートには `application/vnd.sqlite3` を使います。プラグインは読み取り権限がある AssetURL を `api.library.open(url)` に渡して読み取り専用スナップショットを開けます。パッケージのテンプレートは `template` ストアの `root` レコードに入ります。読み取り後は `await db.close()` を呼びます。バージョンの更新や書き込みトランザクションには書き込み可能なファイルハンドルが必要です。

次の例では Promise とトランザクションコールバックを使い、プラグインの非公開ディレクトリに 1 件記録します。オブジェクトストアやインデックスの追加、削除ができるのは、`upgrade` によるバージョン更新時だけです。トランザクションコールバックが例外を投げるとロールバックし、正常に戻るとコミットします。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.storage.plugin()
    const file = await api.containerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.containerFS.open(file, ["read", "write"])
    try {
        const db = await api.library.open(asset, {
            version: 1,
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            return await db.transaction("notes", "readwrite", async tx => {
                const notes = tx.objectStore("notes")
                await notes.put({ id: "today", title: "夜空", body: "最初の星" })
                return await notes.search("最初の")
            })
        } finally { await db.close() }
    } finally { await api.containerFS.close(asset) }
}
```

- `ContainerURL` はストレージコンテナーを、`FileURL` はファイルを識別します。どちらも元の所有者に属します。プラグインの識別にはパッケージ名と署名証明書を使います。
- `containerFS.open` は既定で読み取り専用です。書き込みハンドルが開いている間、同じファイルの別の読み取り、書き込みハンドルは開けません。呼び出しの終了時にホストは残りのハンドルを解放し、未コミットのトランザクションを中止します。
- `assets.open` はバイトストリームを返します。`assets.write` は Blob、ArrayBuffer、Uint8Array、バイトストリームを受け取り、完了時にファイルをアトミックに置き換えます。データベースを開いている間はファイルに直接書き込まないでください。
- 別のプラグインにリソースを共有するには、`assets.grant(asset, packageName, ["read"])` が返す URL を使います。付与した権限は発行時のプリセットでのみ有効です。アクセスのたびに、元の所有者、中間の再委譲者、受信者の署名による識別情報、有効状態、プリセットのスコープを確認します。権限の再委譲には `ownership` と渡す権限のそれぞれが必要です。付与を取り消すと下流の付与も取り消されます。受信者への通知前に書き込みハンドルを閉じてください。
- `store.openCursor(range, direction)` は非同期反復子を返します。インデックスには `unique` と `multiEntry` を指定できます。文字列フィールドは FTS5 に自動で登録され、3 文字未満の検索は短い文字列の照合になります。ベクトルインデックスでは `dimensions` を明示し、`index.nearest(vector, limit)` で厳密なコサイン類似度検索をします。

## テキスト埋め込みとベクトルインデックス

モデル設定で、テキスト埋め込み専用の OpenAI 互換プロバイダーとモデルを選びます。埋め込みは既定で無効で、両方の割り当てモードでこの設定を共用します。明示的に呼び出した場合だけ指定したテキストをプロバイダーへ送ります。プラグインには `model` 権限の宣言が必要です。Agent は `await skills.library.embed({text})` を使います。

```ts
const vector = await api.library.embed("港の潮汐")
const results = await db.transaction("notes", "readonly", tx =>
    tx.objectStore("notes").index("similarity").nearest(vector, 5))
```

アップグレードトランザクション内で `store.createIndex("similarity", "vector", {dimensions: vector.length})` を呼んでインデックスを作り、各レコードに `vector` を書き込みます。埋め込みのネットワークリクエストはトランザクションの外で待ちます。埋め込みモデルを変えた場合は、既存レコードのベクトルを作り直し、検索にも同じモデルを使います。

## Linux 作業コンテナー

`workspace.execute` を宣言した署名付きプラグインは、作業コンテナーを持つ Agent が Action を呼び出している間、そのコンテナーにアクセスできます。権限は Linux 作業ディレクトリ全体とコマンド実行に及びます。信頼できるプラグインにのみ付与してください。プレビュー、通常のバックグラウンド通知、作業コンテナーがないセッションはコマンドを実行できません。プラグインの非公開ストレージの ContainerURL も実行には使えません。

```ts
const workspace = await api.storage.workspace()
await api.workspace.shell(workspace, "printf ready > status", { seconds: 10 })
const file = await api.containerFS.getFile(workspace, "status")
const asset = await api.containerFS.open(file, ["read", "write"])
try {
    const {text} = await api.text.read(asset)
    if (text === "ready") await api.assets.write(asset, await api.text.encode("done"))
} finally {
    await api.containerFS.close(asset)
}
```

ContainerFS は `/workspace` 内の通常のファイルとディレクトリに相対パスでアクセスし、境界外へのパスやシンボリックリンクは拒否します。ファイルの読み取りは開いた時点のバージョンのスナップショットを使います。書き込みや Library のコミット後の内容はシェルから確認できます。シェルがファイルを変更した場合は、以前のハンドルを閉じ、開き直して変更をマージしてから再試行します。複数の読み取りは同時に行えますが、書き込みは排他的です。1 回のファイル転送は最大 128 MiB です。作業コンテナー内のファイルは `ownership` を指定できず、直接再委譲できません。

作業コンテナーの URL は現在の呼び出しに限り有効です。プラグインデータに保存しても実行権限は延長されません。呼び出されるサービスはそれぞれ実行権限を宣言する必要があります。

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · **日本語** · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
