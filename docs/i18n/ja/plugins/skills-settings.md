<a id="topic-1"></a>

# スキルと設定

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · **日本語** · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

```js
return (await api.Skills.list()).map(({url, active}) => ({url, active}))
```

モデルツールの `names` 配列には `api.Skills.list()` の URL を指定します。プラグインのハンドラーは呼び出し時に渡された `api` を使い、許可された Skill を直接 `api.Skills.open(url)` で開きます。どちらの環境でも `api.Skills.inspect(url)` はアクセス可能な Action と Hook を名前ごとに返します。Action は引数と結果、Hook は状態の型と購読 URL を記述します。Hook を読むには、バインド済み Stub のフィールドに対して `current()` や `next()` または Flow アダプターを使います。共有文書には呼び出し元が読めるメンバーが含まれます。

名前が一意の直接プロパティ（例：`api.Ripgrep`）は、`await api.Skills.open("Ripgrep")` や SkillURL から開いた場合と同じ Stub を参照します。サービスを持つ Skill では `api.Actions.stub(service)` も同じ Stub を返します。短い名前が重複する場合は完全な SkillURL を使います。

反射の `kind` はメンバーの呼び出し形式を示します。通常の RPC Action は Promise、ストリーミング Action は AsyncIterable を返し、StateFlow または SharedFlow と宣言されたメンバーはそれぞれの Flow 契約に従います。標準 Action も Flow を返せます。結果型には `format: "action-flow"` と `resultFlow` が記録され、スクリプトは現在の実行に紐づく StateFlow または SharedFlow を受け取ります。通常の AsyncIterable は Flow ではありません。標準 Action は統一 Task 契約 `Task<Controller>` または `ValueTask<Controller, State>` も使え、すべてのタスクが `task.controller.cancel()` を提供し、状態を持つタスクだけが `task.watch()` と `task.readHistory({cursor?,limit?})` を提供します。`kind` は登録された開かれたタスク種別です。Outbox の公開操作は `api.Outbox.listTasks()` と `api.Outbox.getTask({id})` だけです。`listTasks()` は拡張登録されたタスクを含む完全な `Task[]` を返し、`getTask({id})` は状態や履歴配列を内包しない同じ呼び出し可能 Task 参照を返します。履歴の `items` と `SharedFlow` は同じ State 型を公開します。ジェネリック State は `ShellOutput`、`ExecOutput`、`SubagentOutput` です。`Workspace.startShell()` は `ValueTask<ShellController,ShellOutput>` を返し、`StateFlow` を公開しなくなりました。旧 `Communications.outboxStatus`/`cancelCall` と `Subagents` の `watchRun`/`cancelRun` も公開されません。`Actions.stub` などのローカル SDK ヘルパーは同期メンバーです。役割、アクティベーション、プロバイダー、権限に依存する機能は SDK で任意項目として宣言されます。使用前に `Skills.open`、`Skills.inspect` またはメンバーの有無で確認してください。

Harness と組み込みプラグインも、公開 Action と Hook を所有する Skill で登録してバインドします。検出、文書、バインド、実行、購読では同じ登録済みの契約を使います。ホストのショートカットも同じ認可済みバインドを使います。[プラグインと Skill](foundations.md)を参照してください。

<a id="skill-description"></a>

既定で有効な Skill の `description` は、最初のモデルリクエストからシステムプロンプトに含まれます。有効化されていない Skill も、利用可能なら概要が表示されます。個別のツール `activateSkill` で有効にすると、次のモデルリクエストから呼び出せます。

`description` の一文で、Skill をいつ使うか説明します。補足が必要なら、次の項目を短い箇条書きにします。

- 最初の Action とその次の手順を含む、主な呼び出しの流れ。
- リクエストの受理と処理の完了の違いなど、誤解しやすい挙動。
- スコープ、副作用、権限など、操作に影響する制約。必ず守る事項は `important` で強調できます。

公開ドキュメント Library の AssetURL を `documentation` に指定します。ホストは有効な Skill とともに参照先を提示します。Action、Hook、ローカルプロパティはそれぞれ `actions/<actionName>`、`hooks/<fieldName>`、`properties/<propertyName>` に `description`、任意の `usage`、`examples` を添えて記載し、ガイドは `documentation/root` に置きます。メンバーの説明は TypeScript の JSDoc に書きます。公開時にパッケージャーが TypeScript サービスから契約フィールドを補完し、欠落、余分、不一致のレコードを拒否します。

```json
{
  "name": "Reports",
  "description": "Record a shift handoff.\n- Submit it with report.\n- Read ready for the saved status. It starts empty.",
  "important": "Keep credentials out of reports.",
  "access": {"agents":["chat"]},
  "service": { "type": "action", "href": "minirp://actions/example.reports/reports" },
  "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" }
}
```

Agent の Code Mode では、`{"names":[{"type":"skill","href":"minirp://skills/example.reports/Reports"}]}` を指定して `activateSkill` を呼び出します。次の `exec` で必要な項目を読みます。

```js
const skill = { type: "skill", href: "minirp://skills/example.reports/Reports" }
const {documentation: url} = await api.Skills.inspect(skill)
await using db = await api.Library.read(url)
return await db.get("actions", "report")
```


[TypeScript → Skill](getting-started.md) · [SDK](README.md)

<a id="topic-3"></a>

## ツールトレースの表示

`skills[].display.<method>` に `presentation` を追加すると Android と WebUI のツールトレースに読み取り専用 OpenUI カードを表示できます。`arguments` と `result` は引数と結果のカードをそれぞれ指定し、一方だけでも構いません。値は同じ署名マニフェストの最上位 `cards` にある `id` です。返信用とは別のカードを宣言できます。トレース用カードには `state` を指定しません。

たとえば `report` ツールで `"presentation": {"arguments":"report-input", "result":"report-output"}` を宣言し、同じマニフェストに対応するカードを宣言します。

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` は今回の引数または結果です。JSON として解析したオブジェクト、配列、数値、真偽値、文字列、`null` を渡します。テキスト結果は文字列になります。例では引数に `line`、結果に `value.line` が含まれます。
- `$tool` はホストが与える完全なツール名（例：`report`）。`$phase` は `arguments` または `result` です。
- `$title` は現在の言語で解決したタイトルで、そのまま表示できます。`$locale` は今回の表示リクエストの言語タグで、省略時は空文字列です。
- カードで `labels` を宣言すると `$labels.<key>` で翻訳済みのフィールド見出しとヒントを読めます。通常返信のカードも同じ[カードのローカライズ契約](state.md#topic-4)を使います。
- トレース用コンポーネントには `Badge`、`Card`、`Chart`、`Col`、`Divider`、`Row`、`Table`、`Text`、`Title`、`ToolFacts` があります。読み取り専用ページではアクションを無効化し、CSP がネットワーク、画像、Asset、Worker をブロックします。純粋な式で表示値を計算できます。引数と結果はデータとして渡し、署名したカードの OpenUI プログラムを固定してください。
- モデルには従来のツール定義と戻り値を渡し、原文の引数と結果はコピーできます。未宣言、カード利用不能、描画失敗、ツールエラー、表示上限超過の場合は元のテキストまたは JSON を表示します。

実際のチャットから呼び、トレースを展開して引数、結果、原文コピーを個別に確認します。エラーや描画不能のカードでも原文が読めてコピーできること、狭い画面やスマートフォンで長いフィールドが読めることを確認します。完全なマニフェストは[ターミナルの状態サンプル](../../../../examples/room-status/plugin/manifest.jsonl)にあります。

`ToolFacts(rows, status, note, more, less)` は読み取り専用トレース用で、`{label, value, mono?}` 形式のフィールドを最大 18 個指定できます。見出しと値はプレーンテキストで、`mono` で値を等幅にできます。テキストは選択でき、長いフィールドは個別に展開できます。`status` と `note` は空なら非表示、`more` と `less` は展開・折りたたみの文言です。カードの `$labels` で翻訳できます。

<a id="topic-4"></a>

## 設定

[`api.Storage.getContainer("plugin")` → `settings.library` → `settings`](state.md) · `settings.changed`

<a id="topic-5"></a>

### Secrets API

プラグインの詳細画面で認証情報 ID、信頼できる HTTPS リソース URL、HTTP メソッドを設定します。secrets、http と各オリジンを宣言してください。ホストはパッケージと署名ごとに鍵を管理します。プラグインは鍵の読み書きや宛先の変更はできません。リクエストヘッダーを返すサービスは避けてください。

```ts
const id = "reports"
const status = await api.Secrets.status({ id })
if (status.authorized) {
  const { status, body } = await api.Secrets.request({ id })
}
```

[OAuth 2.0 Device Authorization Grant](https://www.rfc-editor.org/rfc/rfc8628) · `api.Secrets.authorize({id})` → `{ verificationUri, userCode, interval, expiresIn }` → `await api.Secrets.waitForAuthorization({id})` → `{ authorized: true }` · `api.Secrets.poll({id})` → `{ authorized, interval? }` · [`api.Secrets.refresh({id})`](https://www.rfc-editor.org/rfc/rfc6749#section-6) · [`api.Secrets.revoke({id})`](https://www.rfc-editor.org/rfc/rfc7009)

Base の検索・取得設定も同じストレージを使い、サービス名を鍵 ID にします。Windows は現在のユーザーの DPAPI、Android は Android Keystore、Linux はユーザー専用設定ディレクトリ内の鍵による暗号化を使います。

Android とデスクトップは HarnessCore 組み込みの同じ `minirp.base` 設定宣言を使います。グループ、ページ順、取得オプション、ライセンスはこの宣言で提供します。モデル、プロバイダー、プラットフォーム専用設定はリンクから各ホストのエディターを開きます。

| ノード `type` | フィールドと動作 |
| --- | --- |
| `group` | `items` で同じ見出し配下の子ノードを宣言します。 |
| `page` | `items` で独立して開けるサブページを宣言します。 |
| `boolean` | `default` は真偽値で、スイッチを表示します。 |
| `choice` | `options:[{value,title}]`、項目数は 1～20。`default` で既定値を指定できます。 |
| `text` | `default` は文字列、`multiline:true` で複数行にできます。最大 16000 文字。 |
| `link` | `url: {handler:"open-report"}` で、このパッケージの `actions.handlers` に登録したハンドラーを指定します。クリック時にクライアントはプラグイン ID と設定の `key` を送り、ホストが権限を確認してからコールバックを呼び出します。 |
| `markdown` | `content` には MIME 型 `text/markdown` の Asset ID を指定します。`markdown` にインラインテキストも指定できます。Android の読み込み上限は 256 KiB。 |
| `openui` | `assetUrl` には、このパッケージで宣言した `text/plain` Asset の AssetURL オブジェクトを指定します。ホストは静的または動的リソースを読み込み、一覧内に OpenUI を描画します。 |

サードパーティーのコールバックの割り当てはパッケージ内に留まり、クライアントは操作に必要な識別子のみを受け取ります。組み込み設定のリンクはホストが HookURL として提供します。パッケージャーは移行時に旧形式の文字列 `icon`、`assetUrl`、旧リンクを認識し、新しい署名済みマニフェストに現行形式を書き込みます。

各ノードの `key` はパッケージ内で一意にし、Markdown 以外は `title` も指定します。[マニフェストのローカライズ](runtime.md#topic-6)でタイトル、説明、インライン Markdown、選択肢の見出しを翻訳できます。既存の `titles` 言語マッピングも使えます。各グループは最大 50 項目、ネストは 5 段までです。ホスト内部の設定バインディングは組み込みプラグインに限ります。

Android は任意の `icon` で設定アイコンを表示できます（例：`"icon": {"type":"asset", "href":"minirp://assets/example.minichat.roomstatus/settings-icon"}`）。URL は自パッケージの `Assets` に宣言した PNG、JPEG、WebP で、非公開 Asset も使えます。静的・動的どちらもホストの Asset ストリームとスコープ検証を通り、Android は最大 256 KiB 読み込みます。

OpenUI 設定項目は Asset のスコープと可視性に従います。ホストはカードに文字列状態の `$appPlatform` と `$appVersion` を渡し、アプリのプラットフォームとバージョンを表示できます。
