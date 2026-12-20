<a id="topic-1"></a>

# プラグイン開発を始める

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · **日本語** · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## PluginAgent が初めて草稿を引き継ぐとき

「キャラクターが当番の状況を報告できるようにする」という依頼を例にします。まず「 引き継ぎ完了 」を渡して「引き継ぎ完了」が返ることを確認します。その呼び出しを軸に契約の確認、編集、テストを進めます。不明点は該当箇所を読んで、入力を一つ試します。

1. **契約を確認。** `Library` を有効にし、次の `exec` で `api.Storage.getLibrary("manual")` を開きます。`topics` ストアから `schema`、`state`、`development` などを読みます。
2. **割り当てられたソースを開く。** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainer("pluginDraft")
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: await db.get("manifest", "root")}
   } finally { await fs.close(url) }
   ```

3. **サービスを書く。** `index.ts` にインターフェースを宣言し、各メソッドに JSDoc を記述して実装を登録します。 マニフェストの概要は[Skill の説明の書き方](skills-settings.md#skill-description)を参照してください。

   ```ts
   interface Reports {
       /** 前後の空白を除き、空白だけの報告は拒否します。 */
       report(input: {line: string}): Promise<{line: string}>
   }
   const reports: Reports = {
       async report({line}) {
           line = line.trim()
           if (!line) throw new Error("当番の状況を入力してください。")
           return {line}
       }
   }
   globalThis.services = {reports}
   ```

4. **ドキュメントを書く。** `api.ContainerFS.getFile(container,"guide.library",{create:true})` でファイルを作ります。ファイルを開いて AssetURL を次のトランザクションに渡します。ストアを作るのは初回だけです。既存の文書には `readwrite` と `put` を使い、完了後にハンドルを閉じます。

   ```js
   const file = await fs.getFile(container, "guide.library", {create:true})
   const url = await fs.open(file, ["read", "write"])
   try {
     await using edit = await api.Library.transform(url)
     if (edit.version === 0) await (await edit.upgrade(1)).createStore("documentation")
     await edit.put("documentation", {body: "Use report to submit a status line."}, "root")
     await edit.finish()
   } finally { await fs.close(url) }
   ```

5. **エクスポートと権限を宣言する。** 身元とエントリーポイントを維持して `manifest/root` に追加し、`example.duty` を草稿のパッケージ名に置き換えます。この例は同じ信頼グループのプラグインを許可します。呼び出し元は署名済みマニフェストに同じ `groupId` を指定し、同じ証明書で署名する必要があります。ChatAgent を許可するには `access` に `"agents":["chat"]` を追加します。

   ```json
   {
     "groupId": "example.duty",
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"Reports", "description":"当番の状況を報告します。",
       "service":{ "type": "action", "href": "minirp://actions/example.duty/reports" },
       "documentation":{ "type": "asset", "href": "minirp://assets/example.duty/guide" },
       "access":{"plugins":["protected"]}
     }]
   }
   ```

6. **インストール済みの動作を検証する。** `api.ContainerFS.close(url)` でプロジェクトのハンドルを閉じます。`await (await api.Skills.open("PluginDev")).pluginDebug({})` でコンパイル、マニフェスト、文書、エントリーポイントの読み込みを検査します。公開後、認可されたプラグインから `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` を開き、返った Stub の `report` を有効な入力と空白で試します。別の証明書で署名したプラグインから参照、呼び出しができないことも確かめます。[パッケージ化と配備](packaging.md)を参照してください。

<a id="topic-3"></a>

## 内蔵マニュアルから目的の情報を探す

`api.Storage.getLibrary("manual")` の `skills` トピックには[エクスポートと認可](foundations.md)と[組み込み Skill 一覧](host-skills.md)があります。`schema` はマニフェストのスキーマ、`sdk-types` は TypeScript 宣言、`sdk` は同梱ヘルパーを提供します。メソッドのシグネチャと型は各 Skill のドキュメント Library に記載されています。

<a id="topic-5"></a>

## TypeScript で開発して公開する

新規草稿の既定は `index.ts` です。スクリプトは `.ts`、モジュールは `.mts` を使います。デバッグと公開で `.js` または `.mjs` にコンパイルし、パッケージ内のマニフェストだけを更新します。相対インポートはコンパイル後の拡張子を使い、型専用の参照には `import type` を使います。プラグインの JavaScript は専用の V8 isolate、Agent の `exec` は PsychoScript で動作します。リポジトリのルートで SDK の依存関係をインストールし、別途型チェックを実行します。

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### サンプルから始める

[最小 TypeScript サンプル](../../../../examples/typed-actions/plugin/)には型付きサービス、Hook、ドキュメント Library があります。[ストリームのサンプル](../../../../examples/stream-assets/plugin/)は動的リソースと静的購読を使います。

<a id="topic-4"></a>

## 複数ファイルの JavaScript

モジュールエントリーの `index.mts` では `import {format} from "./format.js"` で `format.ts` を読み込みます。署名済みパッケージには `index.mjs` とコンパイル済みモジュールが入ります。パスは大文字小文字を区別します。サービスを `globalThis.services`、パッケージ内の Hook ハンドラーを `globalThis.handlers` に登録します。公開する Hook は読み取り専用のイベントフィールドとして宣言し、Skill の `access` を設定します。[プラグインと Skill](foundations.md)を参照してください。

<a id="topic-7"></a>

## プリセット内で開発を委任する

PresetAgent は `Subagents` の `subagentSpawn` で子 Agent を作成します。`template` には SQLite Library テンプレートの Asset URL が必要です。組み込み Agent も同じテンプレート形式を使います。権限はロールで決まり、名前や指示では拡大できません。Copilot のロールは `copilot` です。プラグインパッケージが公開する `application/vnd.sqlite3` の Asset を `agentTemplates` に宣言し、`template/root` に `role`、`name`、`instructions` を置きます。開発用の組み込みテンプレートは `minirp://assets/minirp.base/agent-plugin` です。

時間のかかるすべての操作に、最終結果を待てる Promise を用意します。原則として完了時に解決し、失敗やキャンセル時に拒否します。バックグラウンド処理で開始通知を先に返す場合は、タスク ID で待機するメソッドも提供します。キャンセル、再度の待機、完了済みの場合の動作を明記します。進捗 Hook は経過の表示に使い、エージェントにポーリングを求めないでください。

Promise は同じ `exec` 内で待ちます。独立した処理には `Promise.all` を使えます。`Subagents` を有効にしたら、`subagentSpawn` の `run` を `watchRun({run})` に渡します。確定済みの最終報告は同じセッションを開き直しても再生され、報告を発行した時点で Flow は終了します。収集を終えるとリーダーが解放されます。作業を取り消すには `cancelRun({run})` を使います。通常のメッセージは別に届くことがあります。

```js
const workers = await api.Skills.open("Subagents")
const { run } = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-plugin"},
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const update of workers.watchRun({run})) {
  if (update.status !== "running") return update
}
```

PresetAgent は `api.Storage.getContainer("preset")` でプリセットコンテナーを開きます。`catalog.library` の `catalog/root` で候補を確認し、選んだ URL を `preset.library` の `preset/root` にある `agentTemplates[role]` に書き込みます。`templates/<role>.library` の `template/root` を編集すると、ホストは現在のプリセットにコピーを保存します。両 Agent は `Library` の `api.Storage.getLibrary("manual")` を利用します。親 Agent は `api.Communications.subscribeFlow({flow: workers.watchRun({run})})` で最終報告を自分の Inbox に届けられます。

追加の指示は `api.Communications.sendMessage` の `to` に子 Agent ID を指定して送ります。チャットへの投稿には現在許可されている `chatSend` を使います。 `chatSend` と `sendMessage` の任意の `attachments` パラメーターには、許可済みの `AssetURL[]` を指定します。たとえば `[assetUrl]` の各要素は `{type:"asset",href:...}` オブジェクトで、受信者に読み取り権限を付与します。本文 `text` はテキストのままで、Markdown リンクには `assetUrl.href` を使用します。

ファイルを追加するには `api.Storage.getContainer("session") → api.ContainerFS.getFile(root, path, {create:true}) → api.ContainerFS.open(file, ["read","write"])` で元の Asset を作り、`api.ContainerFS.getFile(container,path,{create:true}) → api.ContainerFS.open(file,["read","write"]) → (await api.Assets.openRead(source)).body.pipeTo(await api.Assets.openWrite(url))` で PathURL を取得します。`api.ContainerFS.open(file,["read","write"])` で AssetURL を開き、使用後に `api.ContainerFS.close(url)` で閉じます。`api.ContainerFS.remove(file)` は草稿のファイルを外し、元の Asset を残します。

同じプリセットの PresetAgent と PluginAgent は Asset URL を渡して `/workspace` を共有できます。PresetAgent は受け取った草稿 Asset を読み取り専用で確認し、修正と再テストは元の PluginAgent が担当します。PluginAgent は `Curl` でダウンロードを保存し、`SearchFull` Skill の `realSearch` と `openUrl` で設定済みの検索、取得サービスやローカルブラウザーのフォールバックを使えます。

初回のインストール対象は現在のプリセットです。更新後も設定済みのスコープを維持します。`pluginUninstall` はインストール済みのコピーを削除し、草稿を編集できる状態で残します。
