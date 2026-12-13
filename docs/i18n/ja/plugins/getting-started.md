<a id="topic-1"></a>

# プラグイン開発を始める

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · **日本語** · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## PluginAgent が初めて草稿を引き継ぐとき

「キャラクターが当番の状況を報告できるようにする」という依頼を例にします。まず「 引き継ぎ完了 」を渡して「引き継ぎ完了」が返ることを確認します。その呼び出しを軸に契約の確認、編集、テストを進めます。不明点は該当箇所を読んで、入力を一つ試します。

1. **契約を確認する。** `library` を有効にし、次のリクエストで `exec` から `skills.library.read_manual` を呼び出します。たとえば `{"topic":"schema","query":"stateEntries","length":1000}` でマニフェストフィールド、`{"topic":"state","query":"state.library","length":1000}` で状態更新を調べます。結果の `next_offset` を次の `offset` に渡せます。続きは `topic` を残し `query` を省略して読みます。`found:false` は文字列が見つからなかったことを示すので、フィールド名やトピックを変えてください。
2. **割り当てられたソースを開く。** `plugin-dev` + `assets` + `library`

   ```js
   const container = await skills["plugin-dev"].getContainer({})
   const fs = skills.containerFS
   const { files } = await fs.entries({container})
   const file = await fs.getFile({container, path:"manifest.library"})
   const url = await fs.open({file})
   const {results:[manifest]} = await skills.library.transaction({url, store:"manifest", operations:[{op:"get",key:"root"}]})
   await fs.close({url})
   return {files,manifest}
   ```

3. **サービスを書く。** `index.ts` にインターフェースを宣言し、各メソッドに JSDoc を記述して実装を登録します。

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

4. **ドキュメントを書く。** `containerFS.getFile({container,path:"guide.library",create:true})` でファイルを作ります。ファイルを開いて AssetURL を次のトランザクションに渡します。ストアを作るのは初回だけです。既存の文書には `readwrite` と `put` を使い、完了後にハンドルを閉じます。

   ```js
   await skills.library.transaction({
       url, store:"documentation", mode:"versionchange", version:1,
       operations:[{op:"createStore"}, {op:"put", key:"root", value:{
           body:"当番の状況を report に渡します。例えば {line:' 引き継ぎ完了 '} に対して {line:'引き継ぎ完了'} が返ります。"
       }}]
   })
   ```

5. **エクスポートと権限を宣言する。** 身元情報とエントリーポイントを維持したまま `manifest/root` に次のフィールドを追加します。`example.duty` を草稿の `packageName` に置き換えます。例では同じ証明書で署名したプラグインだけに許可します。ChatAgent にも許可するには `access` に `"agents":["chat"]` を加えます。

   ```json
   {
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"当番の状況を報告します。",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["same-signer"]}
     }]
   }
   ```

6. **インストール済みの動作を検証する。** `skills.containerFS.close({container,path:"."})` でプロジェクトのハンドルを閉じます。`plugin_debug({})` でコンパイル、マニフェスト、文書、エントリーポイントの読み込みを検査します。公開後、認可されたプラグインから `api.skills.open<Reports>("minirp://skills/example.duty/duty")` を開き、返った Stub の `report` を有効な入力と空白で試します。別の証明書で署名したプラグインから参照、呼び出しができないことも確かめます。[パッケージ化と配備](packaging.md)を参照してください。

<a id="topic-3"></a>

## 内蔵マニュアルから目的の情報を探す

`read_manual` の `skills` トピックには[エクスポートと認可](foundations.md)と[組み込み Skill 一覧](host-skills.md)があります。`schema` はマニフェストのスキーマ、`sdk-types` は TypeScript 宣言、`sdk` は同梱ヘルパーを提供します。メソッドのシグネチャと型は各 Skill のドキュメント Library に記載されています。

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

PresetAgent は `subagents` の `subagent_spawn` で子 Agent を作成します。`template` には SQLite Library テンプレートの Asset URL が必要です。組み込み Agent も同じテンプレート形式を使います。権限はロールで決まり、名前や指示では拡大できません。Copilot のロールは `copilot` です。プラグインパッケージが公開する `application/vnd.sqlite3` の Asset を `agentTemplates` に宣言し、`template/root` に `role`、`name`、`instructions` を置きます。開発用の組み込みテンプレートは `minirp://assets/minirp.base/agent-plugin` です。

PresetAgent は `skills["preset-editing"].getContainer({})` でプリセットコンテナーを開きます。`catalog.library` の `catalog/root` で候補を確認し、選んだ URL を `preset.library` の `preset/root` にある `agentTemplates[role]` に書き込みます。`templates/<role>.library` の `template/root` を編集すると、ホストは現在のプリセットにコピーを保存します。両 Agent は `library` の `read_manual` を利用します。完了報告は親 Agent の Inbox に届きます。

後続の指示は `send_message` の `to` に子 Agent ID を指定して送り、チャットには `chat_send` を使います。どちらも `attachments` で認可済みの Asset URL を受け取り、受信者に読み取り権限を付与します。

ファイルを追加するには `create_asset` で元の Asset を作り、`skills.containerFS.getFile({container,path,create:true,source})` で FileURL を取得します。`open({file})` で AssetURL を開き、使用後に `close({url})` で閉じます。`remove({file})` は草稿のファイルを外し、元の Asset を残します。

同じプリセットの PresetAgent と PluginAgent は Asset URL を渡して `/workspace` を共有できます。PresetAgent は受け取った草稿 Asset を読み取り専用で確認し、修正と再テストは元の PluginAgent が担当します。PluginAgent は `curl` でダウンロードを保存し、`search` Skill の `search` と `open_url` で設定済みの検索、取得サービスやローカルブラウザーのフォールバックを使えます。

初回のインストール対象は現在のプリセットです。更新後も設定済みのスコープを維持します。`plugin_uninstall` はインストール済みのコピーを削除し、草稿を編集できる状態で残します。
