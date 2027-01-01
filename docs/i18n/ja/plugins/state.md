<a id="topic-1"></a>

# データベースと構造化状態

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · **日本語** · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Library

```ts
const volume = await api.Storage.getContainerAssetURL("plugin", {})
const file = await api.ContainerFS.getFile(volume, "settings.library")
const asset = await api.ContainerFS.open(file, ["read"])
try {
    await using db = await api.Library.read(asset)
    return (await Selector.where(Selector.key().eq("flag")).select(db.tables.settings).result())[0]
} finally { await api.ContainerFS.close(asset) }
```

同じパッケージ ID と署名証明書で更新すると、`api.Storage.getContainerAssetURL("plugin", {scope:scope})` は初回アクセス時に旧 `db` API のデータを移行します。`api.ContainerFS` で `data.library` を開きます。`entries` ストアには元のキーが保持され、レコードには `content`、`revision`、`updatedAt` が含まれます。新しい Library は編集できます。ホストは移行結果を検証し、復旧用に旧データベースを保持します。

<a id="topic-3"></a>

## 構造化状態とカード

`api.environment` は `session`、`chat`、`room`、`preset`、`agent`、群像劇の場合は `participant` も提供できます。イベントに対象がない場合、フィールドは省略または `null` になります。DB API と構造化状態はともに `session`、`room`、`chat`、`preset` に対応します。通常の会話では `room` と `chat` は同じストレージスコープを指します。群像劇の Room スコープはその中の全 Chat にまたがり、Chat スコープはホストが Room と Chat の二段階で分離します。

| API | 引数と結果 |
| --- | --- |
| `await selected.result()` | `[{key,value,revision}]` |
| `await Transform.set(Selector.value(), {revision,value}).apply(selected)` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | 新しい値を保存すると、このパッケージの Hook に `{name:"state.changed",key,scope,value,previous,revision}` を送信します。同じ値を書き込む場合は元のリビジョンを維持します。 |
| `metadata/root.stateEntries` | `await api.Skills.inspect(skillUrl)` → `stateLibrary` → `await api.Library.read(url)` → `state` |
| `cards` | 指定の役割に、このプラグインが宣言したカードの参照を許可します。カードにバインドされた状態は現在のスコープで読み取ります。 |

`onChange` を宣言した項目では、SQLite への書き込み前に通知用のキュー枠を確保します。満杯なら `finish()` はエラーを返し、値とリビジョン番号を維持します。呼び出し側は後で現在のリビジョン番号を使って再試行できます。

```js
const url = await api.Storage.getLibraryAssetURL("state", {scope:"room"})
await using edit = await api.Library.modify(url)
const selected = Selector.where(Selector.key().eq("station")).select(edit.tables.state)
const [{revision}] = await selected.result()
await Transform.set(Selector.value(), {revision, value: {line: "Ready"}}).apply(selected)
await edit.finish()
```

全フィールド、サンプル、購読動作、イベントの重複防止については[プラグイン連携ガイド](automation.md)を参照してください。

<a id="topic-4"></a>

### カードのローカライズ

`cards/<id>.labels` で翻訳対象の文言を宣言します。カードごとに 1～48 個のキーを宣言できます。キーは英字で始まる最大 48 文字の英数字とアンダースコアで構成します。各文言は 240 文字までです。

`cards/station`

```json
{
    "desc": "Display station status.", "showable": true,
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
}
```

`manifest.i18n`

```json
{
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

ハンドラーが言語ごとに内容を生成する場合は SDK の `defineI18n` を使えます。たとえばツールの戻り値に訳文を添え、結果カードが `$data` で参照できます。コールバックごとにその時点の言語で文言を評価してください。表示言語の切り替えに即応する独立したフィールドラベルは `cards/<id>.labels` に置きます。
