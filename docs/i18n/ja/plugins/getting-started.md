<a id="topic-1"></a>

# プラグイン開発を始める

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · **日本語** · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## プリセットのプラグインプロジェクトで開発する

プリセットの会話で、どのプラグインを作成、修復、更新、アンインストールしたいかを PresetAgent に伝えます。PresetAgent は `PluginDev.projectList()` で現在のプリセットの下書きを一覧表示し、`projectOpen({id})` で移行済みのものを含む既存の下書きを開きます。新しいプラグインには `projectCreate({name})` で独立した下書きを作成します。`PluginDev` を使えるのは PresetAgent だけです。プラグイン開発用のサブエージェントは作成しないでください。

「キャラクターが当番の状況を報告できるようにする」という依頼を例にします。まず「 引き継ぎ完了 」を渡して「引き継ぎ完了」が返ることを確認します。その呼び出しを軸に契約の確認、編集、テストを進めます。不明点は該当箇所を読んで、入力を一つ試します。

1. **契約を確認。** PresetAgent の `exec` で `return (await api.Skills.list()).map(({url,name,active}) => ({url,name,active}))` を実行します。`PluginDev`、`Assets`、`Library` を確認し、別のモデルツール `activateSkill` で未有効の項目をまとめて有効にします（例：`{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`）。プロジェクトを切り替えるときは、現在の下書きで開いているファイルをすべて閉じてから、`projectOpen({id})` で次の下書きを開きます。
2. **現在のプラグインプロジェクトのソースを開く。** `PluginDev` + `Assets` + `Library`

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

6. **インストール済みの動作を検証する。** `api.ContainerFS.close(url)` でプロジェクトのハンドルを閉じます。`await (await api.Skills.open("PluginDev")).pluginDebug({})` でコンパイル、マニフェスト、文書、エントリーポイントの読み込みを検査します。ユーザーが明示的に公開を許可したら `pluginPublish` を呼びます。公開はデプロイ記述子と `verification` を返し、`verification.ok:false` はインストール後の検査に失敗したことを示します。`pluginVerify` で現在インストールされた版を再検査できます。その後、認可されたプラグインから `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` を開き、返った Stub の `report` を有効な入力と空白で試します。別の証明書で署名したプラグインから参照、呼び出しができないことも確かめます。[パッケージ化と配備](packaging.md)を参照してください。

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

## 独立したタスクにサブエージェントを使う

プラグイン開発は PresetAgent の現在のプラグインプロジェクトで直接行い、サブエージェントは使いません。並行して進められる独立した作業には、PresetAgent が `Subagents` の `subagentSpawn` を使えます。必須の `template` は許可された SQLite Library テンプレートの Asset URL で、組み込みの一時エージェントのテンプレートは `minirp://assets/minirp.base/agent-temporary` です。テンプレートは指示だけを提供し、サブエージェントは常に `temporary` 権限で実行され、プリセットのロール、プラグインプロジェクト、`PluginDev` を取得できません。Copilot は別の `copilot` ロールを使います。プラグインはパッケージが公開する `application/vnd.sqlite3` の Asset を `agentTemplates` に宣言し、`template/root` に `role`、`name`、`instructions` を置きます。旧 `agent-plugin` テンプレートと旧プラグインワーカーは読み取り専用の履歴としてのみ残り、サブエージェントの作成には使えません。

時間のかかるすべての操作に、最終結果を待てる Promise を用意します。原則として完了時に解決し、失敗やキャンセル時に拒否します。バックグラウンドや長時間の処理は統一 Skill Action Task 契約 `Task<Controller>` または `ValueTask<Controller, State>` を使い、`task.controller.cancel()`、`SharedFlow` を返す `task.watch()`、`task.readHistory({cursor?,limit?})` を提供します。`api.Outbox.listTasks()` は完全な `Task[]` を返し、`api.Outbox.getTask({id})` は同じ参照を返します。State は `ShellOutput`、`ExecOutput`、`SubagentOutput` です。Inbox は通知を届けるだけで、タスク追跡は行いません。`kind` は登録された開かれたタスク種別です。Outbox の公開操作は `api.Outbox.listTasks()` と `api.Outbox.getTask({id})` だけです。`getTask({id})` は完全な呼び出し可能 Task（同じ参照）を返しますが、状態や履歴配列は内包しません。状態を持つタスクだけが `task.watch()` と `task.readHistory({cursor?,limit?})` を提供し、履歴の `items` と `SharedFlow` は同じ State 型を公開します。キャンセル、再度の待機、完了済みの場合の動作を明記します。進捗 Hook は経過の表示に使い、エージェントにポーリングを求めないでください。

Promise は同じ `exec` 内で待ちます。独立した処理には `Promise.all` を使えます。Skill Action は統一された Task 契約 `Task<Controller>` または `ValueTask<Controller, State>` を使います。`Subagents` を有効にすると、`subagentSpawn` は `ValueTask<SubagentController,SubagentOutput>` を返します。`task.watch()` で `SharedFlow` を、`task.readHistory({cursor?,limit?})` で履歴を、`task.controller.cancel()` でキャンセル要求を扱います。`api.Outbox.listTasks()` は拡張登録されたタスクを含む完全な `Task[]` を返し、`api.Outbox.getTask({id})` は同じ参照を返します。Inbox は通知を届けるだけで、並行タスクの追跡には使いません。状態を持つタスクだけが `task.watch()` と `task.readHistory({cursor?,limit?})` を提供し、履歴の `items` と `SharedFlow` は同じ State 型を公開します。通常のメッセージは別に届くことがあります。

```js
const workers = await api.Skills.open("Subagents")
const task = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-temporary"},
  name: "Calendar", message: "Read the notes and report three open questions. Do not modify any files."
})
const page = await task.readHistory()
const initial = page.items[0]
if (!initial) throw new Error("Subagent initial state is unavailable")
await api.Communications.sendMessage({to: initial.id, text: "Please include your sources."})
for await (const update of await task.watch()) {
  if (update.status !== "running") return update
}
```

`task.id` は実行 ID です。最初に受け取る `SubagentOutput.id` はメッセージを送る相手のワーカー ID、`SubagentOutput.run` は実行 ID です。ワーカー ID は `subagentList` でも確認できます。

PresetAgent は `api.Storage.getContainer("preset")` でプリセットコンテナーを開きます。読み取り専用の `catalog.library` の `catalog/root` で候補を確認し、選んだ URL を `preset.library` の `preset/root` にある `agentTemplates[role]` に書き込みます。`preset.library` の `preset` ストアと `templates/<role>.library` の `template` ストアは、ホストが管理する実際の作業版で、標準の `api.Library.transform` でコミットします。テンプレートを編集するとホストは現在のプリセットにコピーを保存し、検証済みのコミットは次のターンから反映され、未公開の診断は引き続き修正できるよう `db.diagnostic` に残ります。PresetAgent は `Library` の `api.Storage.getLibrary("manual")` で内蔵文書を読みます。`api.Outbox.getTask({id})` は同じタスク参照を返し、`api.Outbox.listTasks()` は完全な一覧を返します。進捗と報告は `task.watch()` または `task.readHistory({cursor?,limit?})` で読みます。Inbox は通知を届けるだけで、並行タスクの追跡には使いません。

追加の指示は `api.Communications.sendMessage` の `to` に子 Agent ID を指定して送ります。チャットへの投稿には現在許可されている `chatSend` を使います。 `chatSend` と `sendMessage` の任意の `attachments` パラメーターには、許可済みの `AssetURL[]` を指定します。たとえば `[assetUrl]` の各要素は `{type:"asset",href:...}` オブジェクトで、受信者に読み取り権限を付与します。本文 `text` はテキストのままで、Markdown リンクには `assetUrl.href` を使用します。

新しいファイルは開いている下書きに直接作成できます。`const container = await api.Storage.getContainer("pluginDraft")` でコンテナーを取得し、`const file = await api.ContainerFS.getFile(container, path, {create:true})` で PathURL を取得します。`const url = await api.ContainerFS.open(file, ["read","write"])` で AssetURL を取得し、書き込み後は `finally` 内で `await api.ContainerFS.close(url)` を呼び出して閉じます。ファイルを削除するには、PathURL を `await api.ContainerFS.remove(file)` に渡します。

PresetAgent はプリセット共有の作業領域（`/workspace`）と許可済み Asset を使い、現在のプラグインプロジェクトで草稿ファイルを読み取りまたは作成できます。ホストの `Curl` でダウンロードを Asset として保存でき、`Search` Skill の `search` と `openUrl` で設定済みの検索、取得サービスやローカルブラウザーのフォールバックも使えます。

初回のインストール対象は現在のプリセットです。更新後も設定済みのスコープを維持します。ユーザーが削除を求めると、`pluginUninstall` はインストール済みのプラグインを削除し、プロジェクトの草稿は編集できる状態で残します。

## 旧プロジェクトを引き継ぐ

旧 `PluginAgent` ワーカーとその記録は読み取り専用の履歴としてのみ残ります。追加メッセージの送信、再開、アーカイブ、新規作成はできず、旧 `agent-plugin` テンプレートも廃止されています。プリセットやプラグインプロジェクト一覧を開くと、ホストは旧プラグインプロジェクトで認識できる草稿をソース、パッケージ名、署名材料、既存のデプロイ記録を保った副本として登録し、元のワーカーディレクトリは変更しません。PresetAgent は `PluginDev.projectList()` で `legacy: true` の項目を探し、`projectOpen({id})` で修復対象の下書きを開きます。

アップグレード経路は対象プラグインを完全に無効にした状態でも使える必要があります。まず元プロジェクトのソース、パッケージ名、署名、プリセットのスコープを確認します。旧パッケージは無効のままにし、旧入口を実行して自己移行させないでください。元のパッケージの識別子と署名者を保ち、署名材料がなければ不足を明記し、再署名や権限拡大をしないでください。まず隔離データでデバッグし、その後で参照先の Asset と入口を検証します。中断した場合は、すでに反映された操作を確認してから続けます。詳細は[旧プラグインのアップグレード](packaging.md#旧プラグインのアップグレード)を参照してください。
