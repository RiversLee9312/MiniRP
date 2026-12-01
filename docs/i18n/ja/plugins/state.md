<a id="topic-1"></a>

# データベースと構造化状態

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · **日本語** · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## DB

永続化には SQLite を使います。プラグインが開けるのは自身の `session`、`room`、`chat`、`preset` パーティションだけで、既定は `session` です。すべてのメソッドに `db` 権限が必要です。キーは 1～500 文字の文字列です。書き込み・置換テキストの上限は UTF-16 で 256 Ki 文字です。`revision` により、他の呼び出しがコミットした変更の上書きを防ぎます。

| API | 引数と結果 |
| --- | --- |
| `db.get` | `{scope?,key,start?,length?}` → 見つからなければ `{missing:true}`、それ以外は `{key,revision,content,total_chars,start,next_offset}`。`length` は既定 12000、最大 64000。`next_offset:null` は末尾に達したことを示します。 |
| `db.put` | `{scope?,key,content,expected_revision?}` → `{key,revision,total_chars}`。既存のキーには現在のリビジョンとの一致が必要です。作成時は `0` を渡せます。 |
| `db.patch` | `{scope?,key,old_string,new_string,replace_all?,expected_revision?}` → `{key,revision,total_chars}`。既定では `old_string` が一意であることを要求し、見つからない場合や競合時には拒否します。 |
| `db.delete` | `{scope?,key,expected_revision}` → `{deleted:true,key}`。 |
| `db.list` | `{scope?,prefix?,after?,limit?,notes_only?}` → `{entries,next_after}`。`entries` は `key,revision,chars,snippet` を含みます。前のページの `next_after` を次のページの `after` に指定します。 |
| `db.search` | `{scope?,query,match?,prefix?,offset?,limit?,newest_first?,notes_only?}` → `{matches,next_offset,algorithm}`。`match` は `all`、`keys`、`content` から選びます。SQLite FTS5 trigram またはリテラル検索を使います。 |

`db.list` と `db.search` の `limit` は既定 30、範囲は 1～200 です。`notes_only` でアンダースコアから始まるレコードを除外できます。
<a id="topic-3"></a>

## 構造化状態とカード

`api.environment` は `session`、`chat`、`room`、`preset`、`agent`、群像劇の場合は `participant` も提供できます。イベントに対象がない場合、フィールドは省略または `null` になります。DB API と構造化状態はともに `session`、`room`、`chat`、`preset` に対応します。通常の会話では `room` と `chat` は同じストレージスコープを指します。群像劇の Room スコープはその中の全 Chat にまたがり、Chat スコープはホストが Room と Chat の二段階で分離します。

| API | 引数と結果 |
| --- | --- |
| `state.get` | `{key}` → `{key,scope,value,revision}`。読み取れるのは、このプラグインが宣言し、現在のコンテキストに対応する項目だけです。 |
| `state.set` | `{key,value,expected_revision}` → 前項と同じ。リビジョンの一致が必要です。`value` は最大 32,768 文字の JSON オブジェクトです。 |
| `stateEntries[].onChange` | 新しい値を保存すると、このパッケージの Hook に `{name:"state.changed",key,scope,value,previous,revision}` を送信します。同じ値を書き込む場合は元のリビジョンを維持します。 |
| `skills[].stateEntries` | 指定の役割に、このプラグインが宣言した項目の読み取りを許可します。生成された読み取りツールは `db_key` を返し、`db_read` と `db_watch` で使用できます。変更はプラグインの業務ツールが処理します。 |
| `skills[].cards` | 指定の役割に、このプラグインが宣言したカードの参照を許可します。カードにバインドされた状態は現在のスコープで読み取ります。 |

`onChange` を宣言した項目では、SQLite への書き込み前に通知用のキュー枠を確保します。満杯なら `state.set` はエラーを返し、値とリビジョン番号を維持します。呼び出し側は後で現在のリビジョン番号を使って再試行できます。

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
