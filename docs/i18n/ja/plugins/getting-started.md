<a id="topic-1"></a>

# プラグイン開発を始める

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · **日本語** · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## PluginAgent が初めて草稿を引き継ぐとき

「人物が当番の状態を報告できるように」という依頼を考えます。「引き継ぎ完了」と入力したらカードにもそう表示される、という目に見える結果を一つ決めます。その操作を軸に仕様を調べ、ソースを編集し、テストします。フィールドや動作が曖昧なら原文の該当箇所を読み、一つの入力で確かめます。

1. **契約を確認する。** `activate_skill({"name":"plugin-docs"})` を呼ぶと次のモデルリクエストから `plugin_docs` が使えます。たとえば `{"topic":"schema","query":"stateEntries","length":1000}` でマニフェストフィールド、`{"topic":"state","query":"state.set","length":1000}` で状態更新を調べます。結果の `next_offset` を次の `offset` に渡せます。続きは `topic` を残し `query` を省略して読みます。`found:false` は文字列が見つからなかったことを示すので、フィールド名やトピックを変えてください。
2. **割り当てられたソースを開く。** `plugin-dev` を有効化して `plugin_file_list({})` を呼びます。新規草稿にはすでに `manifest.json` と `index.js` があり、各パッケージ内パスに対応する Asset URL が返ります。`assets` を有効化し、`grep` にそのままの `url`、`pattern:"^"`、小さめの `limit` を渡して読みます。`text_edit` で読み取った `old_string` と照合し、`new_string` に置換します。ホストが割り当てた `id`、`packageName`、`presetId` を保持してください。デバッグと公開は毎回、関連付けた Asset の最新内容を読みます。
3. **Action を一つ実行する。** Action は URL で識別するプラグインのハンドラーです。以下は当番の例のマニフェストフィールドです。草稿の `manifest.json` に統合し、既存の識別情報と入口を残します。例の `<packageName>` は自身のパッケージ名に置き換えます。`agents` は ChatAgent がこのスキルを有効にできることを示し、`parameters` はツールに渡せる引数を定義します。

   ```json
   {
     "actions": { "handlers": { "report": "report" } },
     "skills": [{
       "name": "duty",
       "description": "报告值班状态",
       "agents": ["chat"],
       "tools": [{
         "name": "report",
         "description": "提交一条值班状态",
         "parameters": {
           "type": "object",
           "properties": { "line": { "type": "string" } },
           "required": ["line"]
         },
         "handler": "minirp://actions/<packageName>/hooks/report"
       }]
     }]
   }
   ```

   新規草稿の `index.js` にある `globalThis.handlers = {};` の後にハンドラーを追加します。

   ```js
   globalThis.handlers.report = function (event) {
       const line = String(event.arguments?.line ?? "").trim();
       if (!line) throw new Error("请填写值班状态");
       return { line };
   };
   ```

   `plugin-dev` を有効にして `plugin_debug` を呼びます。以下の URL の `<packageName>` は先ほど読み取ったパッケージ名に置き換えます。`report` はマニフェストのマッピングキーです。

   ```json
   {
     "handler": "minirp://actions/<packageName>/hooks/report",
     "event": { "arguments": { "line": " 已交班 " } }
   }
   ```

   期待値は `{"ok":true,"result":{"line":"已交班"}}` です。空白一文字にすると「请填写值班状态」（当番の状態を入力してください）が表示されるはずです。実際の結果やエラーに従って修正し、同じ入力で再実行します。`{}` だけを渡すとスクリプトを読み込むだけです。実際の会話でのツール呼び出し契約は `topic:"api", query:"skill.tool"` で調べます。
4. **本来の機能をつなぐ。** 次に状態を保存しカードに表示します。`topic:"automation", query:"声明状态和卡片"` で宣言と描画例を調べます。カードが必要なら `plugin_card_catalog` でコンポーネントを調べ、Android の `plugin_card_preview` にカードの `id`、テスト用の `handler` と `event` を渡します。書き込んだ値が表示されるか確認します。操作可能な場合は返されたコントロール名で一ステップを再現し、引数と結果を照合します。詳細は[草稿でカードをデバッグする](automation.md#topic-4)を参照してください。
5. **デプロイ後に再検証する。** デプロイが必要なら `plugin_publish` に成功した `handler`、`event`、`expected_result_json: "{\"line\":\"已交班\"}"` を渡します。ホストが同じ入力で署名済み草稿とインストール版を検証します。返された `verification`、有効状態、スコープを確認し、実際の入口で検証します。PresetAgent には対象の役割や画面、入力、期待値を伝えます。[デプロイ済みプラグインを検証する](packaging.md#topic-6)を参照してください。

<a id="topic-3"></a>

### 作業に応じて組み込み文書を読む

- `development` には本ガイドとパッケージ化、インストール、デバッグの手順があります。`api` はメソッド名やイベント名で権限、引数、戻り値を調べられます。`schema` はホスト同梱のマニフェスト JSON Schema です。
- `assets` は `query:"## Assets"` でリソースの宣言、権限、読み取り方を直接調べられます。
- `state` は状態のスコープ、リビジョン、カードを扱います。`automation` はスキル、イベント、状態、カードによる複数のエージェント連携と Android のプレビュー手順を説明します。
- ツールの構造化された引数や結果を視覚化する場合は、`topic:"api", query:"工具轨迹展示"` で読み取り専用カードの宣言と生データへのフォールバックの検証方法を調べます。
- `preset` はプリセット内の役割分担、検索、進行を説明します。群像劇のルームだけなら `rooms`、エージェントによる検索なら `search` を参照してください。

<a id="topic-4"></a>

## 複数ファイルの JavaScript

`manifest.json` に `"entry": "index.mjs"` を設定し、相対パスでパッケージ内のファイルをインポートします。次の例では `actions.handlers` に `"report": "report"` を宣言し、入口から同名関数を `globalThis.handlers` に登録します。

`index.mjs`

```javascript
import { formatStatus } from "./lib/status.js";

globalThis.handlers = {
    report(event) {
        return formatStatus(event.arguments?.line);
    },
};
```

`lib/status.js`

```javascript
export function formatStatus(line) {
    return { line: String(line ?? "").trim() };
}
```

PluginAgent は `create_asset` で二つのソースを作り、`text/javascript` を選び、`plugin_file_add` で `index.mjs` と `lib/status.js` にそれぞれ関連付けます。マニフェストの入口変更後、`plugin_debug` に `handler: "minirp://actions/<packageName>/hooks/report"` と `event: {"arguments":{"line":" 已交班 "}}` を渡し、`line` が `已交班` であることを確認します。旧草稿の移行時は新しい入口の動作を確認してから古い関連付けを解除してください。公開後は同じ入力で `verification` をチェックします。

インポートパスは `import` を記述したファイルを基準にします。`./` または `../`、正確な大文字・小文字、`.js` または `.mjs` 拡張子を使います。全モジュールを同じ署名パッケージに含めてください。旧版の MiniRP 向けには `.js` 単一ファイル入口を使います。

<a id="topic-5"></a>

## ローカルでプラグインを開発する

署名とパッケージ化には [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0) が必要です。バージョンはリポジトリの [global.json](../../../../global.json) にあります。JavaScript のみならエディターと SDK で十分です。TypeScript や外部モジュールを使う場合は [Node.js LTS](https://nodejs.org/) と任意のバンドラーもインストールします。Android は 10 以降が必要で、デスクトップ対話版も同じ V8 API 契約で動作します。

エディターの JavaScript 型検査を有効にするか [JavaScript SDK](../../../../sdk/javascript/) をワークスペースの依存関係に追加します。SDK は TypeScript 定義、URL ヘルパー、[実行時ローカライズヘルパー](runtime.md#topic-7)、マニフェスト Schema を提供します。配布するのはマニフェスト、入口、パッケージ内モジュールと宣言したリソースです。TypeScript、npm 設定、依存ディレクトリはパッケージの外に置きます。

<a id="topic-6"></a>

## サンプルから始める

[Stream assets サンプル](../../../../examples/stream-assets/plugin/)には、そのままパッケージ化できる入口、動的リソース、イベントソース、購読者、リソースを使う設定画面があります。入口がグローバルオブジェクトに関数を登録し、ホストが Actions URL で宣言を特定してバインドしたエクスポート名を呼びます。

    globalThis.handlers = {
        async run(event, api) {
            const resource = await api.assets.open(api.assets.url("sample"));
            let size = 0;
            for await (const chunk of resource.body) size += chunk.byteLength;
            return { size };
        }
    };

SDK で静的型検査をする場合は、ソースの先頭に次の JSDoc を置けます。相対パスはプロジェクトが実際に参照する SDK のパスに変更してください。

    /** @typedef {import("../../../sdk/javascript/index.js").MiniRPApi} MiniRPApi */
    /** @type {import("../../../sdk/javascript/index.js").Handler} */
    async function run(event, api) {
        return { chat: api.environment.chat ?? null };
    }
    globalThis.handlers = { run };

TypeScript や npm の依存をまとめるには ECMAScript 2022、IIFE 出力を選び、入口を `globalThis.handlers` に割り当てます。esbuild を導入したプラグインの作業ディレクトリでは次のコマンドを実行できます。

    npx esbuild src/index.ts --bundle --format=iife --target=es2022 --outfile=plugin/index.js

ホストはマニフェストに指定した JavaScript 入口のみ読み込みます。ホストのモデル、ネットワーク、ファイル、永続化には[プラグイン API](README.md)の該当する入口を使ってください。

<a id="topic-7"></a>

## プリセットからプラグイン開発を委任する

プリセットの会話で、使いたい入口、期待する結果、デプロイの要否を伝えます。PresetAgent は `subagent` で委任、既存プロジェクトのフォロー、結果待ち、アーカイブを行います。プロジェクト専用の PluginAgent が文書を読み、編集、デバッグ、デプロイします。ソース、署名 ID、会話、記憶はプリセットに保存され、アーカイブ後も復元できます。PresetAgent 自身が分担、検索、群像劇を調べる場合は `preset-docs` を有効化して `preset_docs` を呼べます。

`subagent_wait` は呼び出した時点の状態を返します。その後 PluginAgent が完了または失敗すると、結果やエラーが該当プリセットの PresetAgent にシステムメッセージとして届きます。ターン中なら steer で生成中のリクエストに割り込み同じターンを継続し、終了済みなら現在のプリセットが次のターンを自動開始します。別のプリセットを開いているときは元のプリセットを開くまで通知が保持されます。`subagent_wait` が取得・処理済みの結果は重複しません。

モデルとの接続が長時間途絶えると状態は `interrupted` になります。復旧後、PresetAgent は `subagent_send` で同じ PluginAgent ID に追加の指示を送れます。草稿、会話、完了済みツールの履歴は保持されます。

ファイル追加時は `assets` を有効化し、`create_asset` で `text` として新しく書くか、`source_url` で既存リソースを複製します。続いて `plugin_file_add` で返された `url` をパッケージ内相対パス `path` に関連付けます。この方法で一時リソースを永続ファイルにコピーできます。一つの関連付けを外すには `plugin_file_remove` に `url` と `path` を同時に渡します。元の Asset は残ります。

同じプリセットの PresetAgent と PluginAgent は Asset URL を渡し合い、コンテナの `/workspace` を共有できます。PresetAgent は受け取った草稿 Asset を読み取り専用で確認し、実際の結果に基づいて修正を依頼します。元の PluginAgent が関連ソースを更新して再検証します。PluginAgent はホストの `curl` スキルでダウンロードを Asset に保存できます。`search` スキルの `search` と `open_url` で、アプリ設定の検索・取得サービスとローカルブラウザーへのフォールバックも利用できます。

初回デプロイのスコープは現在のプリセットだけで、更新時は設定済みのスコープを維持します。アンインストールを委任された場合、`plugin_uninstall` がインストール済みのプラグインを削除します。草稿は引き続き編集できます。

## 同梱 SDK で開発する

アプリ内では `plugin-dev` で JavaScript プラグインを編集、デバッグ、公開できます。`plugin_docs` の `sdk` では型定義、JavaScript ヘルパー、マニフェストのスキーマを取得できます。`plugin_file_add` で `minirp://assets/minirp.library/sdk-runtime` を `lib/minirp-sdk.mjs` に登録し、`.mjs` のエントリからインポートします。コンテナで型を確認する時は `export_asset` で SDK を開発用ディレクトリへコピーできます。
