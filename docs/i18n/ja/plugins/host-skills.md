# 組み込み Skill 一覧

利用可能な Skill とドキュメントは `api.Skills.list()` で確認できます。表には SDK のプロパティと URL の末尾を示します。`api.Skills.open()` では、大文字と小文字を区別して `minirp://skills/minirp.api/` に末尾を追加します。

```ts
const probe = await api.Skills.open("minirp://skills/minirp.api/ffprobe")
const result = await probe.run({args:["-v","error","-show_format","-of","json",url], readAssets:[url]})
```

## 用途別に探す

| SDK | URL | 主な用途 | マニフェストの権限 | ドキュメント Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | 自身と直接の呼び出し元の識別情報や実行を確認 | リソースのアクセス規則 | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | テキスト、バイナリ、許可されたリソースを検索して部分的に編集 | リソースのアクセス規則 | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `skills` | Skill を見つけて開く | リソースのアクセス規則 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `storage` | ストレージコンテナーを探す | リソースのアクセス規則 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `workspace` | Linux ワークスペースでコマンドを実行する | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `containerFS` | ファイルとハンドルを管理する | リソースのアクセス規則 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `library` | データベースを開きトランザクションを実行する | リソースのアクセス規則 | [`library.library`](minirp://assets/minirp.api/library) |
| `api.Assets` | `assets` | リソースを読み書きし、アクセスを付与する | リソースのアクセス規則 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `text` | テキストをエンコード、デコードする | リソースのアクセス規則 | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `ffmpeg` | ホストの FFmpeg でメディアを処理する | リソースのアクセス規則 | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `ffprobe` | ストリーム、コーデック、再生時間を確認 | リソースのアクセス規則 | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `curl` | ホストの cURL でデータを転送する | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `pdf` | PDF を読み取り、生成する | リソースのアクセス規則 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `hooks` | 状態の発行、ホットストリームの読み取り、ライフサイクルイベントの購読 | リソースのアクセス規則 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `actions` | RPC Stub を使う | リソースのアクセス規則 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `attachments` | 今回の呼び出しの添付を読む | リソースのアクセス規則 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `picker` | ファイルやメディアを選ぶ | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `secrets` | 認証情報の保存、認可、使用 | `secrets` と `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `harness` | 許可されたセッション操作を行う | メソッドごとに `harness.read`、`harness.write`、`model` を確認 | [`harness.library`](minirp://assets/minirp.api/harness) |

## メソッドのシグネチャを読む

`methods` ストアで名前を指定すると、メソッドの目的と完全なシグネチャを確認できます。シグネチャが参照する SDK の型は、同じ Library の `documentation` ストアにある `root` レコードの `types` フィールドで確認できます。例えば `types.NativeCommand` には FFmpeg コマンドで使えるフィールドが載っています。

```ts
const info = (await api.Skills.list()).find(s => s.url === "minirp://skills/minirp.api/ffprobe")
if (info) {
    const doc = await api.Library.openDB(info.documentation)
    try {
        const tx = doc.transaction("methods", "readonly")
        const result = await tx.store.get("run")
        await tx.done
        return result
    } finally {
        await doc.close()
    }
}
```

ホストイベントは組み込みの `hooks` Skill から公開されます。`api.Skills.list()` で見つけ、そのドキュメント Library の `methods` ストアから `event:chat-loaded` などを読み取ります。`actions.subscriptions` ではホストやプラグインのイベント URL を自分のパッケージで宣言した型付き Action に対応付けます。従来の `hooks` フィールドはホストイベントのローカルコールバックに引き続き使えます。

Agent は `api.Storage.getLibrary("manual")` の `api` トピックで一覧を確認し、Code Mode でドキュメントのレコードを直接読み取れます。

```js
const db = await api.Library.openDB("minirp://assets/minirp.api/ffprobe")
const tx = db.transaction("methods")
const method = await tx.store.get("run")
await tx.done; await db.close()
return method
```

FFmpeg と cURL は Linux ワークスペースを使わずにホストで直接動作します。FFmpeg はデバイスと形式が対応している場合にハードウェアアクセラレーションを使えます。ネットワークにアクセスする場合は、許可するオリジンをマニフェストに宣言します。

`@agentSkill` が付いた保護対象のホストサービスは、対応する組み込み Skill の呼び出し中のみ利用できます。ホストはサービスの一覧表示、ドキュメントの閲覧、メソッドの実行時に呼び出し元を確認します。開発とサブエージェントのハンドラーは、ホストが検証した操作と引数を使用し、別の操作に変更できません。

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · **日本語** · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
