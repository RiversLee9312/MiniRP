<a id="topic-1"></a>

# データベースと構造化状態

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · **日本語** · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Library

```ts
const volume = await api.storage.plugin()
const file = await api.containerFS.getFile(volume, "settings.library")
const asset = await api.containerFS.open(file, ["read"])
try {
    const db = await api.library.open(asset)
    try {
        const flag = await db.transaction("settings", "readonly",
            tx => tx.objectStore("settings").get("flag"))
    } finally { await db.close() }
} finally { await api.containerFS.close(asset) }
```

同じパッケージ ID と署名証明書で更新すると、`storage.plugin(scope)` は初回アクセス時に旧 `db` API のデータを移行します。`containerFS` で `data.library` を開きます。`entries` ストアには元のキーが保持され、レコードには `content`、`revision`、`updatedAt` が含まれます。新しい Library は編集できます。ホストは移行結果を検証し、復旧用に旧データベースを保持します。

<a id="topic-3"></a>

## 構造化状態とカード

`api.environment` は `session`、`chat`、`room`、`preset`、`agent`、群像劇の場合は `participant` も提供できます。イベントに対象がない場合、フィールドは省略または `null` になります。DB API と構造化状態はともに `session`、`room`、`chat`、`preset` に対応します。通常の会話では `room` と `chat` は同じストレージスコープを指します。群像劇の Room スコープはその中の全 Chat にまたがり、Chat スコープはホストが Room と Chat の二段階で分離します。

| API | 引数と結果 |
| --- | --- |
| `db.transaction("state", "readonly", tx => tx.objectStore("state").get(key))` | `{key,value,revision}` |
| `db.transaction("state", "readwrite", tx => tx.objectStore("state").put({revision,value}, key))` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | 新しい値を保存すると、このパッケージの Hook に `{name:"state.changed",key,scope,value,previous,revision}` を送信します。同じ値を書き込む場合は元のリビジョンを維持します。 |
| `skills[].stateEntries` | 指定の役割に、このプラグインが宣言した項目の読み取りを許可します。生成された読み取りツールは `db_key` を返し、`db_read` と `db_watch` で使用できます。変更はプラグインの業務ツールが処理します。 |
| `skills[].cards` | 指定の役割に、このプラグインが宣言したカードの参照を許可します。カードにバインドされた状態は現在のスコープで読み取ります。 |

`onChange` を宣言した項目では、SQLite への書き込み前に通知用のキュー枠を確保します。満杯なら `db.transaction` はエラーを返し、値とリビジョン番号を維持します。呼び出し側は後で現在のリビジョン番号を使って再試行できます。

```js
const container = await api.storage.plugin("room")
const file = await api.containerFS.getFile(container, "state.library")
const url = await api.containerFS.open(file, ["read", "write"])
try {
    const db = await api.library.open(url)
    try {
        await db.transaction("state", "readwrite", async tx => {
            const store = tx.objectStore("state")
            const {revision} = await store.get("station")
            await store.put({revision, value: {line: "Ready"}}, "station")
        })
    } finally { await db.close() }
} finally { await api.containerFS.close(url) }
```

全フィールド、サンプル、購読動作、イベントの重複防止については[プラグイン連携ガイド](automation.md)を参照してください。

<a id="topic-4"></a>

### カードのローカライズ

`cards[].labels` で翻訳対象の文言を宣言します。カードごとに 1～48 個のキーを宣言できます。キーは英字で始まる最大 48 文字の英数字とアンダースコアで構成します。各文言は 240 文字までです。

```json
{
  "cards": [{
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
  }],
  "i18n": {
    "locales": {
      "zh-Hans": {
        "/cards/0/title": "值班状态",
        "/cards/0/labels/current": "最新上报"
      },
      "zh-Hant": {
        "/cards/0/title": "值班狀態",
        "/cards/0/labels/current": "最新回報"
      }
    }
  }
}
```

`labels` を宣言したカードには `$labels`、`$title`、`$locale` が自動で追加されるため、カードにバインドする状態ではこれら三つのキーを避けてください。カードを開くとき、または表示言語を変更するとき、ホストは[マニフェストのローカライズ規則](runtime.md#topic-6)で文言を再解決し、保存済み状態と同じ署名済みプログラムを使います。入力値やレポート内容などの状態フィールドは元の文のままです。[ツールトレースのカード](skills-settings.md#topic-3)にもこの宣言を使えます。

ハンドラーが言語ごとに内容を生成する場合は SDK の `defineI18n` を使えます。たとえばツールの戻り値に訳文を添え、結果カードが `$data` で参照できます。コールバックごとにその時点の言語で文言を評価してください。表示言語の切り替えに即応する独立したフィールドラベルは `cards[].labels` に置きます。
