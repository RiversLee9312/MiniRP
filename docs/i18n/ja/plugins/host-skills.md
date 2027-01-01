# 組み込み Skill 一覧

利用可能な Skill とドキュメントは `api.Skills.list()` で確認できます。表には SDK のプロパティと URL の末尾を示します。`api.Skills.open()` では、大文字と小文字を区別して `minirp://skills/minirp.api/` に末尾を追加します。

```ts
const probe = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.api/FFprobe" })
const result = await probe.run({args:["-v","error","-show_format","-of","json",url.href], readAssets:[url]})
```

## 用途別に探す

| SDK | URL | 主な用途 | マニフェストの権限 | ドキュメント Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | 自身と直接の呼び出し元の識別情報や実行を確認 | リソースのアクセス規則 | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | テキスト、バイナリ、許可されたリソースを検索して部分的に編集 | リソースのアクセス規則 | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `Skills` | Skill を見つけて開く | リソースのアクセス規則 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `Storage` | ストレージコンテナーを探す | リソースのアクセス規則 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `Workspace` | Linux ワークスペースでコマンドを実行する | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `ContainerFS` | ファイルとハンドルを管理する | リソースのアクセス規則 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `Library` | データベースを開きトランザクションを実行する | リソースのアクセス規則 | [`Library.library`](minirp://assets/minirp.api/Library) |
| `api.Assets` | `Assets` | リソースを読み書きし、アクセスを付与する | リソースのアクセス規則 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `Text` | テキストをエンコード、デコードする | リソースのアクセス規則 | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `FFmpeg` | ホストの FFmpeg でメディアを処理する | リソースのアクセス規則 | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `FFprobe` | ストリーム、コーデック、再生時間を確認 | リソースのアクセス規則 | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `Curl` | ホストの cURL でデータを転送する | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `Pdf` | PDF を読み取り、生成する | リソースのアクセス規則 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `Hooks` | 状態の発行、ホットストリームの読み取り、ライフサイクルイベントの購読 | リソースのアクセス規則 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `CodeMode` | `CodeMode` | `SdkModule`, `ScriptGlobals` | — | `api.Skills.inspect("CodeMode")` |
| `api.Attachments` | `Attachments` | 今回の呼び出しの添付を読む | リソースのアクセス規則 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `Picker` | ファイルやメディアを選ぶ | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `Secrets` | 認証情報の保存、認可、使用 | `secrets` と `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `Sessions` | 許可されたセッション操作を行う | メソッドごとに `harness.read`、`harness.write`、`model` を確認 | [`harness.library`](minirp://assets/minirp.api/harness) |

## メソッドのシグネチャを読む

SDK の共通型は `await api.Skills.inspect("CodeMode")` で、他の型は権限のある Skill 名を指定して調べます。`exportedTypes` と `importedTypes` は完全なキー `package.Skill.Type` で検索します。

```ts
const info = (await api.Skills.list()).find(s => s.url.href === "minirp://skills/minirp.api/FFprobe")
if (info) {
    await using doc = await api.Library.read(info.documentation)
    return (await Selector.where(Selector.key().eq("run")).select(doc.tables.actions).result())[0]
}
```

`hooks/onChatLoaded` → `(await api.Skills.inspect("Hooks")).hooks.onChatLoaded.url` → `actions.subscriptions[].source`

古いパッケージを更新するとき、パッケージャーは対応する旧形式のトップレベル `hooks` 宣言を変換できます。保持されたバインディングは登録済みのホストのライフサイクルイベントを同一パッケージのコールバックに結び付けます。同じイベントに標準購読とローカルコールバックがある場合、ホストは標準購読に配信します。

Agent は `api.Storage.getLibraryAssetURL("manual", {})` の `api` トピックで一覧を確認し、Code Mode でドキュメントのレコードを直接読み取れます。

```js
await using db = await api.Library.read({type:"asset", href:"minirp://assets/minirp.api/ffprobe"})
return (await Selector.where(Selector.key().eq("run")).select(db.tables.actions).result())[0]
```

FFmpeg と cURL は Linux ワークスペースを使わずにホストで直接動作します。FFmpeg はデバイスと形式が対応している場合にハードウェアアクセラレーションを使えます。ネットワークにアクセスする場合は、許可するオリジンをマニフェストに宣言します。

`@agentSkill` が付いた保護対象のホスト Skill は、対応する組み込み Skill の呼び出し中のみ利用できます。ホストは Skill の一覧表示、ドキュメントの閲覧、メソッドの実行時に呼び出し元を確認します。開発とサブエージェントのハンドラーは、ホストが検証した操作と引数を使用し、別の操作に変更できません。

PluginDev のデバッグ、公開、検証と OpenUI.preview は、任意の `handler` として担当プロジェクト内で宣言されたハンドラーの HookURL を受け取ります。参照 [PluginDev](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · **日本語** · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
