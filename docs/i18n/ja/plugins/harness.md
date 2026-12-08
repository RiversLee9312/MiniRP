<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · [English](../../en/plugins/harness.md) · **日本語** · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

すべての関数は Promise を返します。省略可能な対象 ID は既定で `environment` を参照し、必要なコンテキストがないと拒否されます。読み取り API は `offset`（0 起点）と `limit`（既定 30、範囲 1～100）を使います。メッセージの構造は `{role,agent,text}` です。ユーザー、アシスタント、システムのメッセージだけを返し、本文は 1 件につき UTF-16 で最大 8192 文字です。

Preset、Room、Chat は標準の小文字 UUID（例：`7844467a-14ae-48eb-8ef7-9c34d21b484d`）を使います。通常の対話では Room と Chat が UUID を共有します。群像劇では各 Chat が独自の UUID を持ち、Room は別の UUID で識別します。実際の ID は Environment または一覧 API から取得してください。保存済みの値や外部入力は SDK の `workspaceId(value)` で検証できます。旧形式の短い ID は拒否します。表示やユーザーによる選択には読みやすい名前を使います。

| API | 権限 | 引数と結果 |
| --- | --- | --- |
| `harness.listPresets` | `harness.read` | `{offset?,limit?}` → `[{id,name}]`。 |
| `harness.listChats` | `harness.read` | `{preset?,room?,offset?,limit?}` → 通常のプリセットのチャット一覧、または群像劇 Room 内の `[{id,name,members}]`。`members` は人物 ID。 |
| `harness.getPreset` | `harness.read` | `{preset?}` → プリセット設定の JSON。 |
| `harness.readChat` | `harness.read` | `{preset?,room?,chat?,offset?,limit?}` → `{id,room,preset,name,messages}`。群像劇のメッセージには `participant` と `speaker` が含まれる場合があります。 |
| `harness.listRooms` | `harness.read` | `{preset?,offset?,limit?}` → プリセット内の Room 一覧 `[{id,name}]`。通常のプリセットでは Room と Chat の ID は同じです。 |
| `harness.readRoom` | `harness.read` | `{preset?,room?,offset?,limit?}` → `{id,preset,name,chats}`。`chats` はその Room の Chat 一覧です。 |
| `harness.getWorldDate` | `harness.read` | `{preset?,room?}` → `{mode,date}`。`mode` は `real` または `plugin`、`date` は `YYYY-MM-DD` です。 |
| `harness.setWorldDate` | `harness.write` | `{preset?,room?,date}` → `{queued:true,request}`。現在開いている Room が対象で、プリセットは `plugin` の日付モードを使います。 |
| `harness.readSession` | `harness.read` | `{preset?,room?,chat?,agent?,id?,participant?,offset?,limit?}` → 指定したエージェントの現行コンテキストで見えるメッセージ。群像劇の Chat/Search セッションは Room と人物 ID `participant` で特定します。Fetch と一時エージェントはタスク ID を指定でき、一時セッションには所有者だけがアクセスできます。 |
| `harness.getSessionInfo()` | `harness.read` | コールバックがモデルセッションに紐付く場合は `{model,provider,contextWindow,usedTokens,remainingTokens}`、計算済みのコンテキストを持つセッションがない場合は `null` を返します。 |
| `harness.createChat` | `harness.write` | `{preset?}` → 通常のプリセットにチャットを作成して選択します。 |
| `harness.createRoom` | `harness.write` | `{preset?}` → 群像劇プリセットに Room を作成し、定義に従って人物と Chat を初期化します。EnvAgent が Room 内のグループを作成、変更、アーカイブできます。 |
| `harness.createPreset` | `harness.write` | `{name?}` → プリセット草稿を作成します。名前の省略時は既定名を使います。開いた後、PresetAgent が設定を完成させます。 |
| `harness.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → メッセージを送信しモデルの応答を要求します。エージェントは `chat`、`env`、`preset` から選べます。EnvAgent は要求とルールに基づき進行の要否を判断します。旧プラグインは `stage:true` で EnvAgent に進行の検討を促せます。群像劇で `chat` に送る場合は Room を指定します。イベントの Room を引き継ぐこともできます。添付は現在の呼び出しに許可されている必要があります。 |
| `harness.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`。現在のルームの Agent の受信箱にメッセージを入れます。群像モードでは、指定した Chat に参加中の有効なキャラクターが受信します。モデルが生成中ならストリームを中断し、実行中のツールは完了まで処理を続けられます。PresetAgent は生成中である必要があります。 |
| `harness.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → 通常のエージェントの生成中にシステムメッセージを挿入でき、`{accepted:true}` を返します。待機中は履歴に書き込むためにキューに入ります。群像劇で `chat` に送る際は `participant` で一人の人物を選ぶか、`room` でルームに通知します。 |
| `harness.renameChat` | `harness.write` | `{room?,chat?,name}` → 通常の Chat または群像劇の Room 内で指定した Chat のタイトルを手動更新します。 |
| `harness.renameRoom` | `harness.write` | `{room?,name}` → Room のタイトルを手動更新します。 |
| `harness.generateTitle` | `harness.write` | `{chat?}` → EnvAgent に `world-state` の `set_room_title` で現在のルーム名の更新を依頼します。 |
| `harness.setSearchMode` | `harness.write` | `{chat?,enabled}` → 現在のプリセットのエージェント検索設定を更新します。 |
| `harness.setPrompt` | `harness.write` | `{chat?,agent?,text}` → このエージェントのシステムプロンプトを最大 16000 文字で保存します。`search`、`fetch`、`title` も利用できます。 |
| `harness.branchChat` | `harness.write` | `{chat?,block}` → チェックポイントのあるユーザーメッセージ ID から分岐し、そのメッセージを再実行します。 |
| `harness.createTemporarySession` | `harness.write` | `{}` → `{id}`。現在の Chat モデルでメモリ内セッションを作成します。セッション一覧には載りません。ホスト全体で 16 件までです。 |
| `harness.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`。プラグイン自身の一時セッションで実行し、同じセッションの履歴を引き継ぎます。 |
| `harness.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`。セッションを解放します。以後この ID は使用できません。 |
| `harness.generate` | `model` | `{text,system?}` → `{text}`。Chat モデルで独立して生成します。出力は最大 384 トークンで、セッションやツールはありません。 |

書き込みは通常 `{queued:true,request}` を返します。これはワークスペースのキューに入ったことを示し、完了は対応するホストイベントまたは後続の読み取りで確認します。通常メッセージの本文は 64,000 文字までです。システム役のメッセージを送信すると生成を開始し、待機中のシステムメッセージ挿入は履歴への記録のみ行います。

<a id="topic-3"></a>

### 群像劇のルームを進行させる

群像劇の Room のストーリーイベントでは `harness.send` で EnvAgent に進行を指示します。EnvAgent はグループとメンバーを確認し、グループの作成、メンバーの置換、物語から外れたグループのアーカイブを行えます。プラグインは発生した出来事と変更したいグループを説明し、`harness.listChats` で結果を確認します。アーカイブは Room のセーブに残り、活動一覧と通常のチャット読み取りは現在有効なグループを使用します。

```js
async function closeStation(event, api) {
  return api.harness.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

人物が一時離脱・復帰する展開では、同じ `harness.send` で EnvAgent に指示します。既存の `ensemble-management` Skill が `disable_chat_agent({ participant })` と `enable_chat_agent({ participant, message? })` を提供し、ツールは非同期に `accepted`、`requested`、現在の `lifecycle` を返します。無効化には `enabled`、有効化には `disabled` の状態が必要です。重複、遷移中、その他不正な状態の要求は直ちにツールエラーになります。`inspect_chats` で人物の `lifecycle`（`enabled`、`stopping`、`disabled`、`starting`）を確認します。状態は Room とともに保存し、ストーリー条件、実行時機、ユーザー操作はプラグインが実装します。

- 無効化要求時、ホストは新しい返信タスクの受付を止め、処理中と返信待ちのメッセージを一通のシステム通知にまとめます。進行中のターンには steer で届けます。人物が処理するか見送るか決め、一時的な `chat-agent-lifecycle` Skill の `confirm_chat_agent_stopped` で確認した後に無効化が確定します。個別と公開のチャットはそれぞれの可視範囲を維持します。
- 有効化要求時は同じ Skill の `confirm_chat_agent_enabled` で確認します。そのターンを終了し、一時 Skill を外します。ホストは有効化を知らせるシステム通知に EnvAgent の任意の `message` を付けて人物の会話に記録し、空の返信キューで新しいメッセージを受け付けます。グループへの参加、個別メッセージ、履歴は保持されます。

`getSessionInfo()` は対象を引数に取りません。ツール呼び出しやモデルターンの Hook など、現在のコールバックを起こしたセッションのスナップショットを返します。`model` はモデル ID、`provider` はホスト設定のプロバイダー ID、`contextWindow` はモデルのウィンドウ全体です。`usedTokens` はコンテキスト圧縮と同じ推定を使い、プロバイダーから入力使用量が返ると補正します。`remainingTokens` はウィンドウから現在の使用量を引いた値（最小 0）です。モデル出力の予約分はまだ差し引いていません。

日付は Room ごとに保存します。イベントで次の日付を指定するときは現在の日付を読んでから更新し、`world.changed` の `calendar` と `request` で反映を確認できます。

```js
async function finishScene({ nextDate }, api) {
  const { mode, date } = await api.harness.getWorldDate();
  if (mode === "plugin" && date !== nextDate) {
    return api.harness.setWorldDate({ date: nextDate });
  }
  return { date };
}
```
