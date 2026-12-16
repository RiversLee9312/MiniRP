<a id="topic-1"></a>

# プラグインでエージェント、イベント、UI をつなぐ

<!-- doc-languages -->
[简体中文](../../../plugins/automation.md) · [繁體中文](../../zh-TW/plugins/automation.md) · [English](../../en/plugins/automation.md) · **日本語** · [한국어](../../ko/plugins/automation.md) · [Español](../../es/plugins/automation.md) · [Français](../../fr/plugins/automation.md) · [Deutsch](../../de/plugins/automation.md)
<!-- /doc-languages -->

ユーザーが「橋の水門が閉まりそう」と言うと、ChatAgent はその場の人物を演じながらスキルで危険を報告できます。EnvAgent が世界に変化が起きたか判断し、結果を状態カードに表示できます。会話を入口に、ルール、状態、UI がそれぞれの役割を果たします。

<a id="topic-2"></a>

## 一連の流れ

[ターミナルの状態サンプル](../../../../examples/room-status/plugin/)ではルーム内の当番状態を管理します。処理の流れを見てみましょう。

1. ChatAgent または EnvAgent は `minirp://skills/example.minichat.roomstatus/status` を有効化し、許可された状態を読み取り、カードを表示し、`report` で変更を記録します。
2. エージェントが `report` に短い状態の説明を渡します。JavaScript ハンドラーが現在のリビジョンを読み、入力を検証して `db.transaction` を呼びます。
3. 保存が成功するとホストが `state.changed` をスケジュールします。ハンドラーはイベントの前回値と現在値から変更を判定し、`api.Sessions.send` で EnvAgent に世界を進めるべきか確認を依頼します。この API が返すのはキューへの受理結果です。
4. EnvAgent が世界のルールに従って実際の変化を決めます。通常の会話ではサンプルの `minirp://skills/example.minichat.roomstatus/notifications` を有効にし、`notifyStatus` を呼ぶと、プラグインが `api.Sessions.insertSystemMessage` で ChatAgent にシステムメッセージを届けます。群像劇では `Communications` の `api.Communications.chatSend` でチャットに通知し、`Communications` の `api.Communications.sendMessage` で同じ Room の Agent にメッセージを送れます。この例は Room スコープなので、同じ Room の各 Chat から同じ状態を読めます。
5. エージェントが `api.OpenUI.show({skill: "minirp://skills/example.minichat.roomstatus/status", id: "station"})` を呼ぶと Android に OpenUI カードが表示されます。基になる状態が変われば開いているカードも更新されます。古い会話を開き直す際もプラグインから現在の状態を読みます。

`report` のツールトレースを展開すると、報告内容と保存された値が二つの読み取り専用カードに表示されます。元の引数と結果はコピーできます。カードにはその呼び出しのデータを渡します。[ツールトレースの表示](skills-settings.md#topic-3)を参照してください。

サンプルをパッケージ化し、署名してプリセットで有効にします。エージェントに任せるには、この記事を読み、プロジェクトを作成し、デバッグして希望どおりにデプロイするよう、PresetAgent から PluginAgent に委任します。手作業の手順は[開発ガイド](packaging.md)にあります。

サンプルは `manifest.library` の `i18n` で設定、カードタイトル、スキル文言の簡体字中国語訳を提供し、入力エラーはコールバックの `api.environment.locale` に応じて生成します。[マニフェストとランタイムのローカライズ](runtime.md#topic-6)を参照してください。

<a id="topic-3"></a>

## 状態とカードを宣言する

`manifest.library` の最上位にある `stateEntries` に、各項目の `key`、`scope`、`description`、`initial` と任意の `onChange` を宣言します。`initial` は JSON オブジェクトで、初期値の読み取り時のリビジョンは 0 です。説明には状態が何を表し、いつ参照するかを記し、変更の検証は業務ハンドラーに実装します。

`cards` の各項目に `id`、`title`、`program` と任意の `state`、`labels` を宣言します。`state` には状態項目の `key` の文字列を指定します。OpenUI Lang は `$line` で状態値の `line` フィールドを参照します。サンプルは[カードのローカライズ](state.md#topic-4)を通じて `$title` と `$labels.current` を提供します。

```json
{
  "stateEntries": [
    {"key":"station","scope":"room","description":"最新值班状态","initial":{"line":"尚无变化。"}}
  ],
  "cards": [
    {"id":"station","title":"值班状态","state":"station","program":"root = Col([Title(\"值班状态\", \"md\"), Text($line)])\n$line = \"尚无变化。\""}
  ]
}
```

レンダラーが対応するコンポーネントを使用します。フォームとボタンは OpenUI の会話を続ける操作でユーザーの選択をエージェントに返し、エージェントが業務ツールを呼びます。一時的なフォーム状態はレンダラー、長期状態の確定と保存はプラグインが担当します。

`skills[].stateEntries` と `skills[].cards` で公開範囲を制限します。有効化後、Code Mode の `api.Skills.inspect` から読み取り専用の `stateLibrary` と `cards` を取得します。`state` の各レコードには `value`、`revision`、`scope`、`description` と通知用の `db_key` が含まれます。変更には `skills[].service` の公開メソッドを使います。

```ts
const info = await api.Skills.inspect("minirp://skills/example.minichat.roomstatus/status")
const db = await api.Library.openDB(info.stateLibrary)
try {
  const tx = db.transaction("state")
  const station = await tx.objectStore("state").get("station")
  await tx.done
  if (info.cards?.includes("station")) await api.OpenUI.show({skill: info.name, id: "station"})
  return station.value
} finally {
  await db.close()
}
```

<a id="topic-4"></a>

## 草稿でカードをデバッグする

PluginAgent は `plugin-dev` を有効にすると Android 上で次の手順を単独で実行できます。

1. `(await api.Skills.inspect("OpenUI")).catalog` の読み取り専用 Library を開きます。`catalog` ストアの `root` で `available` を確認し、`text` から Android レンダラーのコンポーネントのシグネチャを検索します。
2. 草稿の `manifest.library` にカードを書き、`api.OpenUI.preview({id})` で宣言済みのカードをプレビューします。プレビューは署名して読み込んだ草稿の OpenUI 診断、描画テキスト、寸法、横方向のはみ出し、コントロール一覧を返します。`width` と `dark` で異なるレイアウトと明暗テーマも確認できます。
3. `handler` と `event` を加えると、先に草稿自身の Action でテストデータをバインド先の状態に書けます。通常の会話は仮想の Chat と Room に同じ ID を使い、`ensemble: true` は異なる ID を使います。プレビューのたびに独立した一時ストレージから開始します。
4. 結果のコントロールラベルを使い、`steps` で最大 6 ステップを再現します。`value` を省略するとクリックします。直接値を設定できるネイティブ入力には `value` も渡せます。各ステップの操作結果、描画、状態を確認します。フォームの送信やリンクを開く操作ではアクションと引数が記録され、実際のペイロードを確認できます。
5. 画像入力対応モデルは `screenshot: true` を渡せます。ホストは操作後のカードをキャプチャし、次のモデルリクエストに PNG 画像を添付します。縦長のカードは最初の画面を撮影し、結果には `cropped` が含まれます。
6. `plugin-dev` でソースの Asset URL を取得し、`assets` で修正して同じプレビューを再実行します。デプロイが依頼されていれば、独立実行可能な Action テストを `pluginPublish` とともに送ります。対象プリセットの Chat で該当 Skill によりカードを表示し、実際の操作を確認します。対象の役割と入口は[デプロイ済みプラグインを検証する](packaging.md#topic-6)を参照してください。

プレビューはチャット用の Android WebView と OpenUI コンポーネントを再利用します。オフラインで構造化された結果を返し、外部画像と地図タイルは本番のネットワークで読み込まれます。デスクトップ WebUI ではブラウザーに操作可能なプレビューを開きます。

<a id="topic-5"></a>

## 読み取り、更新、購読

- `await api.Storage.getContainer("plugin", scope)` → `state.library` → `db.transaction("state", "readonly").store.get(key)` → `{key,value,revision}`
- [`const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done`](state.md)
- 任意の `onChange` には自パッケージの Hook URL を使います。イベントには `name:"state.changed"`、`key`、`scope`、`revision`、`value`、`previous` が含まれ、保存成功後に発生します。同じ操作は冪等にし、外部の副作用は処理済みリビジョンまたは業務 ID で重複を防ぎます。
- 許可された Skill の読み取り専用 Library で状態を読みます。変更はプラグインの操作で行います。 更新を購読します。変更は次のモデルリクエストの前に届き、最新のリビジョンにまとめられる場合があります。 `api.Hooks.watch({key:state.db_key})` / `api.Hooks.unwatch({key:state.db_key})`. `api.Hooks.watch(assetUrl)` / `api.Hooks.unwatch(assetUrl)`.
- エージェントは業務ツールで書き込みを依頼します。プラグインが条件を検証して自身のストレージに保存します。会話 DB の投影は読み取りと購読に使い、プラグインの状態が正本です。

<a id="topic-6"></a>

## スコープを選ぶ

| スコープ | 用途 | 例 |
| --- | --- | --- |
| `session` | エージェントの非公開の作業状態。 | ある人物の調査の手掛かり。 |
| `room` | 群像劇の Room の全 Chat で共有するデータ。通常の会話では Chat と同じ。 | 同じルームの水門の状態。 |
| `chat` | 一つの Chat だけのデータ。 | 操舵室の Chat 専用の調査記録。 |
| `preset` | 同じプリセットで共有する設定や資料。 | 選択できる地図一覧。 |

群像劇の `api.environment.room` は外側の Room の ID、`chat` は現在の Chat の ID、`participant` は現在の人物です。ルーム一覧では `room` があっても `chat` がない場合があります。人物は `api.Communications.chatSend` で参加中の Chat に発言し、EnvAgent は `chats` Library でメンバーを管理します。

同じ人物は Room 内で同じセッションを使い、現在の Chat は操作に応じて変わります。イベントとスコープは Room、Chat、人物の ID で特定します。共有する構造化データはプラグインがリビジョン付きで書き込み、完了後に知る権限のある Chat に通知します。Chat 固有の情報は Chat スコープに置きます。人物に許可したフィールドは Skill 経由で投影し、`api.Hooks.watch({key})` で次のモデルリクエスト前に変更を受け取れます。設計手順は[群像劇の人物と状態を設計する](../presets/modes.md#topic-3)を参照してください。

<a id="topic-7"></a>

## 保守しやすい連携を設計する

「引き継ぎ確認」「容疑者の手掛かりを確認」など業務上の意味が明確な名前をイベントに付けます。発行元のツールで入力と権限を検証します。EnvAgent だけが知るルールは環境層に置き、人物への通知には知るべき結果と情報源を書きます。プラグイン間のイベントやコンテンツは `api.Hooks.source<T>(service).ready.emit(value)` と署名済み Asset で交換します。UI ボタンを既存の業務操作に対応させ、選択、表示、エージェントの呼び出しで同じルールを使います。

正常な更新、重複入力、同時書き込み、Room がない場合、同じ Room の二つの Chat に同名の状態キーがある場合、スコープの取り消し、既存の会話の再開をテストします。キュー受理を完了とみなさず、実際の状態と表示を確認してください。群像劇では同じ Room の二つの Chat と、片方だけに参加する人物を少なくとも一人使って境界を検証します。

群像劇の人物と任意の SearchAgent は並行して準備します。Room が開いている間、人物は参加中の場面のメッセージを処理し続け、ユーザーが場面を切り替えたり離れたりしてもツールを呼べます。準備や導入で共有する状態はマニフェストに宣言するか、最初に使うツールで冪等に初期化します。`room.loaded` は導入終了後に非同期で届くため、その時点で始めたい操作に適します。共有状態の競合はリビジョン番号で処理し、各人物の開始と終了イベントは異なる順序で届き得ることを考慮します。
