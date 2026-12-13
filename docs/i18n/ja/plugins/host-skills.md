# 組み込み Skill 一覧

`api.skills.list()` は現在のプラグインから見つけられる Skill と、その説明、ドキュメント Library への参照を返します。組み込み Skill の URL は `minirp://skills/minirp.api/<名前>` です。SDK には同名のショートカットもあります。どちらも同じ実装と認可を使います。

```ts
const media = await api.skills.open("minirp://skills/minirp.api/media")
const result = await media.ffprobe({args:["-v","error","-show_format","-of","json",url], read_assets:[url]})
```

## 用途別に探す

| Skill | 主な用途 | マニフェストの権限 | ドキュメント Library |
| --- | --- | --- | --- |
| `skills` | Skill を見つけて開く | リソースのアクセス規則 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `storage` | ストレージコンテナーを探す | リソースのアクセス規則 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `workspace` | Linux ワークスペースでコマンドを実行する | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `containerFS` | ファイルとハンドルを管理する | リソースのアクセス規則 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `library` | データベースを開きトランザクションを実行する | リソースのアクセス規則 | [`library.library`](minirp://assets/minirp.api/library) |
| `assets` | リソースを読み書きし、アクセスを付与する | リソースのアクセス規則 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `text` | テキストをエンコード、デコードする | リソースのアクセス規則 | [`text.library`](minirp://assets/minirp.api/text) |
| `media` | ホストの FFmpeg でメディアを処理する | リソースのアクセス規則 | [`media.library`](minirp://assets/minirp.api/media) |
| `network` | ホストの cURL でデータを転送する | `http` | [`network.library`](minirp://assets/minirp.api/network) |
| `pdf` | PDF を読み取り、生成する | リソースのアクセス規則 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `hooks` | 状態の発行、ホットストリームの読み取り、ライフサイクルイベントの購読 | リソースのアクセス規則 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `actions` | RPC Stub を使う | リソースのアクセス規則 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `attachments` | 今回の呼び出しの添付を読む | リソースのアクセス規則 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `picker` | ファイルやメディアを選ぶ | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `secrets` | 認証情報の保存、認可、使用 | `secrets` と `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `harness` | 許可されたセッション操作を行う | メソッドごとに `harness.read`、`harness.write`、`model` を確認 | [`harness.library`](minirp://assets/minirp.api/harness) |

## メソッドのシグネチャを読む

`methods` ストアで名前を指定すると、メソッドの目的と完全なシグネチャを確認できます。シグネチャが参照する SDK の型は、同じ Library の `documentation` ストアにある `root` レコードの `types` フィールドで確認できます。例えば `types.NativeCommand` には FFmpeg コマンドで使えるフィールドが載っています。

```ts
const info = (await api.skills.list()).find(s => s.url === "minirp://skills/minirp.api/media")
if (info) {
    const doc = await api.library.open(info.documentation)
    try {
        return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("ffprobe"))
    } finally {
        await doc.close()
    }
}
```

ホストイベントは組み込みの `hooks` Skill から公開されます。`api.skills.list()` で見つけ、そのドキュメント Library の `methods` ストアから `event:chat-loaded` などを読み取ります。`actions.subscriptions` ではホストやプラグインのイベント URL を自分のパッケージで宣言した型付き Action に対応付けます。従来の `hooks` フィールドはホストイベントのローカルコールバックに引き続き使えます。

Agent は `read_manual` の `api` トピックで一覧を確認し、Code Mode でドキュメントのレコードを直接読み取れます。

```js
return await skills.library.transaction({
    url: "minirp://assets/minirp.api/media", store: "methods",
    operations: [{op: "get", key: "ffprobe"}]
})
```

FFmpeg と cURL は Linux ワークスペースを使わずにホストで直接動作します。FFmpeg はデバイスと形式が対応している場合にハードウェアアクセラレーションを使えます。ネットワークにアクセスする場合は、許可するオリジンをマニフェストに宣言します。

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · **日本語** · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
