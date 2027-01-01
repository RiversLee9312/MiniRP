<a id="topic-1"></a>

# ランタイム、マニフェスト、イベント

プラグイン Action と Code Mode の Promise は同じ Execution 内で完了させます。ホストが `AbortController` を所有し、読み取り専用の `api.Harness.signal` で `AbortSignal` を提供します。C# では `CancellationToken` を受け取ります。通常の Action は `Promise<Result>` を返します。進捗 Action は `async *` で実装し、 Skill の型に `AsyncIterable<Progress>` を宣言します。ホストが要求に応じて各要素を取得し、検証します。ライフサイクルは標準 Hooks の読み取り専用 `onXxx` で公開し、パッケージ内コールバックは `{handler}` で定義します。

マニフェストと API の構造化 URL には `{type, href}` を使用します。API が返したオブジェクトを再利用します。SDK の `parseURL(text, type)` は文字列を検証します。チャット本文、Markdown リンク、コマンド文字列はテキストです。リソース権限は別に確認されます。署名済みマニフェストには `skillContractVersion: 5` が書き込まれます。

<!-- doc-languages -->
[简体中文](../../../plugins/runtime.md) · [繁體中文](../../zh-TW/plugins/runtime.md) · [English](../../en/plugins/runtime.md) · **日本語** · [한국어](../../ko/plugins/runtime.md) · [Español](../../es/plugins/runtime.md) · [Français](../../fr/plugins/runtime.md) · [Deutsch](../../de/plugins/runtime.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## ライフサイクルと実行

組み込みの `base` プラグインは MiniRP に同梱され、アプリ設定、プリセット作成の案内、オープンソースライセンスのページを提供します。

- 起動時にホストがインストール済みパッケージの署名を検証して読み込み、有効なプラグインに `app.ready` を送ります。組み込みプラグインは予約済みの ID を持ちます。有効なプラグインは手動インストール、更新、PresetAgent が `PluginDev` で公開した場合、再有効化の際に `plugin.enabled` を受け取ります。現在のプリセットが許可範囲にあればそのコンテキストを使い、対象を限定したプラグインに一致するコンテキストがなければ、許可済みのプリセットを一つ使います。空のスコープでも有効化イベントは実行できますが、ワークスペースにはアクセスできません。無効化、更新、削除時は旧インスタンスの呼び出しを取り消し、Asset ハンドルを閉じ、待機中の Harness 書き込みを拒否します。コミット済みデータはパッケージ名と証明書の指紋ごとに保持します。無効状態は永続化され、署名パッケージはエクスポートできます。アンインストール Hook はありません。
- 読み込んだプラグインごとに必要時に V8 isolate を作ります。入口スクリプトは isolate の初期化時に一度だけ実行して `globalThis.handlers` を定義します。同じ isolate ではグローバルキャッシュとメモリ状態を再利用できます。更新、削除、終了、例外による再作成時には失われます。
- 各プラグインは独立した有界キューを持ちます。通常の Hook と Actions はキュー順に実行します。スキル、添付処理、動的リソースは個別の呼び出し元が待機し、同じ isolate の通常の Hook と交互に実行できます。呼び出しごとに引数、環境、未完了の Promise を持ちます。V8 の実行はシングルスレッドで、`await` の境界で処理が交替します。
- V8 のステップとホスト I/O はバックグラウンドで動作します。他のプラグインはモデル、ファイル選択、ネットワーク待ちに影響されません。動的リソースは初回取得時に実行し、Asset ハンドルは 5 分後に期限切れになります。V8 の各ステップと JS のクリーンアップは各 2 秒までです。ホスト I/O の取消後は該当呼び出しを清掃します。V8 実行の中断、タイムアウト、清掃失敗時には当該 isolate を閉じ、次回は入口を再読込します。他の isolate は継続します。キュー容量は 128 です。静的な Hook 購読は発行前にキュー領域を予約し、満杯なら黙ってスキップせず発行を失敗させます。ホストのストリーミングイベントは満杯時に破棄されることがあり、Actions には明示的な受理結果があります。
- JavaScript の基準は ECMAScript 2022 で、ホストが WHATWG Streams を提供します。ネイティブの `Uint8Array`、`ArrayBuffer`、`DataView`、Promise を使えます。組み込み V8 で利用できるのはここに記した機能です。HTTP、ファイル選択、モデル、永続化には対応するホスト API を使います。

<a id="topic-3"></a>

### Web Crypto

入口スクリプトの同期初期化中も含め、グローバルの `crypto` を直接使えます。乱数や暗号演算に追加のマニフェスト権限は不要です。

- `crypto.getRandomValues(view)` は安全なプラットフォーム乱数源で整数 TypedArray を同期的に埋め、同じビューを返します。1 回 65,536 バイトまでです。
- `crypto.randomUUID()` はランダムな UUID v5 を同期的に返します。
- `crypto.subtle` は非同期のダイジェスト、鍵の生成・インポート・エクスポート、暗号化・復号、署名・検証、鍵導出、ラップ・アンラップを提供します。デスクトップは同梱の Node.js、Android はシステム WebView の Web Crypto を使い、アルゴリズムと実験機能は各実装によります。[Web Crypto 仕様](https://www.w3.org/TR/webcrypto/)と [Node.js のアルゴリズム表](https://nodejs.org/dist/latest-v24.x/docs/api/webcrypto.html)を参照してください。

`CryptoKey` は同じ isolate 内の後続の呼び出しで再利用できます。エクスポート可能な鍵だけを `exportKey` で取り出し永続化できます。削除、無効化、ランタイムの再構築でメモリ中の鍵は isolate とともに解放されます。TypeScript では `DOM` 型ライブラリで標準の `Crypto`、`CryptoKey` 型を使えます。

```js
const bytes = Uint8Array.of(97, 98, 99);
const digest = await crypto.subtle.digest("SHA-256", bytes);
const nonce = crypto.getRandomValues(new Uint8Array(12));
```

<a id="topic-4"></a>

## マニフェスト

`manifest.library` は ZIP ルートの UTF-8、読み取り専用のファイルで、署名の対象です。[サンプルのマニフェスト](../../../../examples/stream-assets/plugin/manifest.jsonl)に完全な例があります。

| フィールド | 型と意味 |
| --- | --- |
| `id` | UI、プラグインコマンド、スキルのツール接頭辞に使う短い ID。小文字で始まる英小文字、数字、ハイフン、アンダースコアで 48 文字まで。 |
| `packageName` | URL と署名 ID に使うパッケージ名。ASCII の英小文字、数字、ピリオドを 1～150 文字使用し、先頭と末尾は英小文字または数字にします。予約名は[公開名](foundations.md#公開名)を参照してください。 |
| `name` | インストール画面に表示する名前。1～120 文字。 |
| `apiVersion` | ホスト契約のバージョン。現在は `2`。 |
| `entry` | ZIP 内の UTF-8 入口パス。`.js` は最大 2 MiB の単一スクリプト。`.mjs` は ES モジュール入口で、パッケージ内の `.js` と `.mjs` の合計は最大 2 MiB。 |
| `permissions` | `harness.read`, `harness.write`, `http`, `model`, `picker`, `secrets`, `workspace.execute` |
| `network` | HTTP を使う場合は `{type:"web", href:"https://example.com/"}` など正確な HTTP(S) オリジンを列挙します。パス、ワイルドカード、自動リダイレクトは許可対象外です。 |
| `actions` | `handlers` · `subscriptions: [{source: HookURL, target: {skill: SkillURL, method: string}}]` |
| `hooks` | `{source: HookURL, target: {handler: string}}[]` |
| `roomLoading` | 任意。群像劇の各人物の準備進捗の上限。 |
| `assets` | リソース宣言の配列。Assets を参照。 |
| `skills` | `AssetURL[]` · 各 Skill に対して、同じパッケージ内に公開の読み取り専用 Library を 1 つ用意します。`manifest.skills` にはその AssetURL だけを列挙します。各 Library には 6 個のテーブルが必要です。 |
| `stateEntries` | プラグインが管理する構造化状態。役割ごとのスキルで会話 DB に読み取り専用として投影できます。 |
| `dependencies` | `string[]` · 実行時に必要なパッケージ名の配列です。省略できます。 |
| `attachments` | 添付形式の宣言配列。 |
| `settings` | 設定ノードの配列。 |
| `i18n` | 任意。宣言済みの翻訳可能なテキストを言語別に上書きします。 |

ホストはローカルコールバックを `handlers[exportName](event, api)` として呼び出します。コールバックは Promise を返せます。ローカル登録には添付ファイルや動的 Asset のハンドラーが含まれます。静的な購読では受信側パッケージの Skill が公開する型付き Action を呼び出します。

旧形式の `actions.handlers` では、`show-count` などの ID を `globalThis.handlers` 内の JavaScript 名（例：`showCount`）に対応させます。名前は ASCII 英数字、`_`、`$` で 64 文字までです。ハンドラーの第 2 引数は `api` です。型付き Skill と Hook フィールドは[プラグインと Skill](foundations.md)を参照してください。

モジュールは isolate ごとにパッケージ内パスから読み込み、一つのファイルは一度だけ評価します。入口が `globalThis.handlers` にコールバックを登録します。静的な `import` と `export` を使い、`./` または `../` で同じ署名パッケージ内の `.js` または `.mjs` を参照します。拡張子と大文字小文字を保持します。外部依存はローカルで出力にバンドルできます。トップレベルは同期初期化に使い、非同期ホスト API はコールバック内で呼びます。[複数ファイルの JavaScript](getting-started.md#topic-4)を参照してください。

`api.environment` は呼び出し時の読み取り専用スナップショットで、`locale`、`session`、`room`、`chat`、`preset`、`agent`、群像劇の人物 `participant` を含むことがあります。コンテキストがなければフィールドは `null` または省略されます（例：`app.ready` にはセッションがありません）。通常の会話では Chat と Room の UUID は同じです。群像劇では Env と人物別の Chat/Search は Room に属し、イベントの `chat` は操作中の Chat を指します。Preset はプリセットで共有し、Fetch と一時エージェントはタスクごとにセッションを作ります。[データベースと状態](state.md)を参照してください。

プラグイン管理でプリセットのスコープを設定できます。サードパーティ製は既定で全プリセットに有効で、選択したものだけに限定するか、選択したものを除外できます。限定時はプリセットのないイベントも除外し、除外モードではコンテキストのないイベントも受け取ります。組み込みは常にグローバルです。設定はホストが保持し、署名パッケージとその `manifest.library` は読み取り専用です。

スコープはイベント、スキル、添付、設定、URL 経由の Hook、Asset に適用します。Harness API でプリセットを明示すると対象も検証します。`api.Storage.getLibraryAssetURL("sessions", {view: "presets"})` はスコープに従ってページ分けされます。プリセットが削除されてもスコープは自動拡張しません。

<a id="topic-5"></a>

### 群像劇の準備進捗

次の設定を署名マニフェストに記述します。キーはプリセットの人物 ID、値は 0 から始まるその人物の準備進捗の整数上限です。

```json
{
  "roomLoading": {
    "progress": { "ada": 7, "bryn": 10 }
  }
}
```

ホストは群像劇のルームを開く際、現在のプリセットに有効なプラグインの宣言を読みます。既存の人物だけを対象とし、複数のプラグインで同じ人物の上限を宣言すると合算します。人物は `api.RoomLoading.roomProgress({progress})` でそのターンの自身の進捗だけを報告し、値は据え置きか増加に限ります。上限値の報告で準備が完了します。上限値の宣言がない人物は `api.RoomLoading.roomProgress({percent})` で最大 100 まで報告します。報告の時期は人物が判断します。プリセットに導入の指示があれば、導入を終えてから上限値を報告します。ルームの進捗は報告値の合計を上限値の合計で割った値です。上の例で Ada が 3、Bryn が 5 と報告するとルームの進捗は `(3 + 5) / 17` です。

有効な宣言があっても、宣言のない人物は準備完了を確認します。ルームは全員の準備と導入が終わるまで待ちます。該当する宣言がなければ、各人物と各導入の進捗を同じ重みで計算します。

<a id="topic-6"></a>

## ローカライズ

マニフェストに元の文言を残し、翻訳を `i18n.locales` に置きます。各項目は大文字小文字を区別する RFC 6901 JSON Pointer で、配列は 0 起点です。パス要素内のスラッシュには `~1`、チルダには `~0` を使います。以下は[ルームの当番状態サンプル](../../../../examples/room-status/plugin/manifest.jsonl)の抜粋です。

```json
{
  "i18n": {
    "defaultLocale": "en",
    "locales": {
      "zh-Hans": {
        "/name": "房间值班状态",
        "/settings/0/title": "房间值班状态",
        "/settings/0/items/0/markdown": "记录每个房间最近一次核实的值班状态。",
        "/cards/0/title": "值班状态"
      }
    }
  }
}
```

ポインターは既存の文字列フィールドのみ指せます。`i18n.locales` には空でない辞書が一つ以上必要です。翻訳は空白以外の文字を含み、対象の長さ制限に従います。対応フィールドは以下のとおりです。

- 最上位の `name` と `description`。
- 添付形式の `name` と `description`、カードの `title` と `labels` の各文言、状態項目の `description`。
- 任意の階層の設定ノードの `title`、`description`、インラインの `markdown`、および選択肢の `title`。
- スキルの `title`、`description`、`instructions`、ツールの `title`、`description`、ツール引数 JSON Schema の各サブスキーマの `title`、`description`、`markdownDescription`。例：`/skills/0/display/report/title` は最初のツールの表示名を翻訳します。

識別子、権限、URL、選択値、スキーマ制約、プログラム、独立 Asset の内容は原文の値を使います。[OpenUI カード](state.md#topic-4)で `$title` と `$labels` を参照するか、カードデータに実行時の翻訳を書き込みます。

言語タグは BCP 47（最大 128 文字）で、大文字小文字を区別しません。各フィールドを完全な要求タグと親タグ、MiniRP の表示言語エイリアス、`defaultLocale` とその親、ソースの順に検索します。例として `zh-TW`、`zh-HK`、`zh-MO` は `zh-Hant` に、`zh-CN` と `zh` は `zh-Hans` に、`pt-PT` と `pt` は `pt-BR` にフォールバックします。中国語で文字体系が指定されていれば優先します。拡張付きの `en-US-u-ca-gregory` は `en-US-u-ca`、`en-US`、`en` の順に試します。要求言語が空または不正なら既定言語から始めます。従来の `titles` マップを使うノードでは、新辞書のタイトルを優先した上で `titles` と元のタイトルを調べます。表示言語を切り替えると署名マニフェストを変更せず文言を再解決します。

<a id="topic-7"></a>

### ハンドラー内でテキストを翻訳する

コールバックごとに `api.environment.locale` から言語を読みます。設定と Action はホストの表示言語、エージェントは現在のターン、直近の保存済みセッションまたは表示言語、英語の順に使います。起動イベントや古いホストでは言語が空または未指定の場合があります。辞書は isolate 内で再利用できますが、翻訳は文言が必要な都度行います。

JavaScript SDK の `defineI18n` は実行時の通知、エラー、カードの文言に使います。SDK をアプリのコードとバンドルして呼びます。`getLocale(api, fallback?)` は現在のコールバック言語を読み、不正または未指定なら渡された言語、引数もなければ英語を使用します。マニフェスト生成時は `localePointer("cards", 0, "labels", "status")` で翻訳パスを組み立て、文字をエスケープできます。

```js
import { defineI18n, getLocale } from "@minirp/plugin-sdk";

const t = defineI18n({
    defaultLocale: "en",
    locales: {
        en: { progress: "{1} of {2} rooms checked" },
        "zh-Hans": { progress: "共 {2} 个房间，已检查 {1} 个" },
    },
});

globalThis.handlers = {
    async report(event, api) {
        return { message: t(getLocale(api), "progress", 2, 5) };
    },
};
```

実行時もキーごとに同じ順序で照合します。未定義・空白だけの訳は飛ばし、最終的に任意の `source` 辞書の原文またはキーを使います。空または空白だけのキーは空文字列を返します。番号付きプレースホルダーは `{1}` から始まり、並べ替え・反復が可能です。引数がない、`null`、`undefined` の場合はプレースホルダーを残します。数値・真偽値は文字列として挿入し、挿入した内容は変更しません。HTML、Markdown、OpenUI に埋め込むときは対象形式に応じてエスケープしてください。

<a id="topic-8"></a>

## ホストイベント

ホストイベントはすべて `name` を含みます。チャットやツールなどの詳細ペイロードには `harness.read` 権限が必要です。権限がなくても名前と環境は受け取れます。予約済みの権限とイベントは組み込み拡張に使います。

| 名前 | 発生時期と主なペイロード |
| --- | --- |
| `onAppReady` | プラグインの読み込み完了。チャットのコンテキストなし。 |
| `onPluginEnabled` | 有効なパッケージのインストール・更新成功、またはユーザーによる再有効化。 |
| `onPluginCommand` | Android またはデスクトップ WebUI のプラグイン詳細で「実行」を選択。 |
| `onChatLoaded` | 通常のチャットまたは群像劇 Room の Chat を開いたとき。群像劇では `room`、`chat`、`preset`。 |
| `onRoomLoaded` | 群像劇 Room の準備が完了して各場面に入れるとき。`room`、`preset`、`chats`、`config`。 |
| `onChatChanged` | ホームを開くかプリセットを切り替えたとき。`preset`、`config`。 |
| `onChatTitle` | タイトル生成または更新。`id`、`name`。 |
| `onRoomTitle` | 群像劇 Room のタイトル生成または更新。`id`、`preset`、`name`。 |
| `onLibraryChanged` | セッションまたはプリセット一覧の変化。`preset` を含む場合があります。 |
| `onPresetChanged` | 現在のプリセット設定の変更。`config`。 |
| `onPresetCreated` | プリセット作成後。環境に新しい ID を含み、`harness.read` 権限があれば `preset` と `title` も読めます。 |
| `onMessageUser` | ユーザーメッセージ記録。`agent`、`block`、`text`。チェックポイントや添付を含む場合があります。 |
| `onMessageSystem` | システムメッセージ記録。`agent`、`block`、`text`。 |
| `onMessageCompleted` | エージェントが応答を完了。`agent`、`text`。 |
| `onTurnStarted` | モデルリクエスト開始。`agent`、`block`。 |
| `onTurnDelta` | ストリーミング本文の差分。`block`、`text`。 |
| `onTurnFinished` | モデルリクエスト終了。`agent`、`block`、`interrupted`。 |
| `onTurnCancelled` | ワークスペース操作の取り消し。`request` を含む場合があります。 |
| `onToolStarted` | ツール実行開始。`agent`、`block`、`name`（イベント名が元フィールドを上書き）、`arguments`。 |
| `onToolFinished` | ツール終了。`agent`、`block`、`text`。 |
| `onContextCompacted` | エージェントの履歴圧縮が完了。 |
| `onWorldChanged` | Room の世界状態を保存。`calendar` は `{mode,date}`。Harness による日付書き込みの場合、`request` はキューの受理結果に対応します。 |
| `onSkillActivated` | モデルが `activateSkill` で初めて Skill を明示的に有効化します。`harness.read` が許可されていれば、ペイロードは `agent` と SkillURL 型の `skill` を含みます。 |
| `onSettingsChanged` | 自パッケージの設定を保存。`key`、`value`。 |

モデルのターン、ツールのライフサイクル、Skill の有効化は標準の `Hooks` を通じて公開されます。既定で有効な Skill やセッションから復元した有効化で `onSkillActivated` は繰り返し発行されません。カードのために OpenUI が既定で有効な場合でも、初めて明示的にストリーミングモードを有効化するとこの Hook が発行されます。

添付処理と動的リソースは、それぞれパッケージ内のコールバック宣言を通じて `attachment.process` と `asset.requested` で配信されます。

監視可能な Asset の `asset.changed` は Actions の購読ルートで配信します。[Asset の変更を購読する](actions-assets.md#topic-5)を参照してください。
