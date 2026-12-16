<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · [English](../../en/plugins/harness.md) · **日本語** · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

`api.Harness.selfUUID` は実行をまたいで現在の主体を識別し、`callerUUID` は直接の呼び出し元を識別します。`execution` と `callerExecution` はそれぞれの今回の実行を示します。入れ子の呼び出しでは上流の権限を継承しません。`getCaller()` は直接の呼び出し元の情報を返します。`getExecution(id)` には現在の実行または直接の呼び出し元の実行 ID を指定します。省略時は現在の実行が対象です。

## Sessions

キューへの追加はリクエストの受け付けのみを示します。実行前にホストが呼び出し元と対象の両方のプリセットへのアクセス権を再確認します。どちらかの権限が取り消されるとリクエストは無効になります。権限の復元後に再送してください。

プラグインの `api.Sessions` には許可されたメソッドのみが表示され、呼び出し時に権限を再確認します。許可されたビューは `api.Storage.getLibrary("sessions", scope)` で読み取れます。

すべての関数は Promise を返します。省略可能な対象 ID は既定で `environment` を参照し、必要なコンテキストがないと拒否されます。読み取り API は `offset`（0 起点）と `limit`（既定 30、範囲 1～100）を使います。メッセージの構造は `{role,agent,text}` です。ユーザー、アシスタント、システムのメッセージだけを返し、本文は 1 件につき UTF-16 で最大 8192 文字です。

Preset、Room、Chat は標準の小文字 UUID（例：`7844467a-14ae-48eb-8ef7-9c34d21b484d`）を使います。通常の対話では Room と Chat が UUID を共有します。群像劇では各 Chat が独自の UUID を持ち、Room は別の UUID で識別します。実際の ID は Environment または一覧 API から取得してください。保存済みの値や外部入力は SDK の `workspaceId(value)` で検証できます。旧形式の短い ID は拒否します。表示やユーザーによる選択には読みやすい名前を使います。

| API | 権限 | 引数と結果 |
| --- | --- | --- |
| `api.Sessions.waitForCommand` | `harness.write` | `{request}` → `{request,status}`。状態は `completed`、`failed`、`cancelled` のいずれかです。現在のプラグインのインストールと元のプリセットだけが受領情報を読めます。ワークスペースコマンドやそのツールコールバックとは別のプラグイン呼び出しで待機してください。待機のキャンセルはコマンドを停止しません。 |
| `api.Sessions.getSessionInfo()` | `harness.read` | コールバックがモデルセッションに紐付く場合は `{model,provider,contextWindow,usedTokens,remainingTokens}`、計算済みのコンテキストを持つセッションがない場合は `null` を返します。 |
| `api.Sessions.createChat` | `harness.write` | `{preset?}` → 通常のプリセットにチャットを作成して選択します。 |
| `api.Sessions.createRoom` | `harness.write` | `{preset?}` → 群像劇プリセットに Room を作成し、定義に従って人物と Chat を初期化します。EnvAgent が Room 内のグループを作成、変更、アーカイブできます。 |
| `api.Sessions.createPreset` | `harness.write` | `{name?}` → プリセット草稿を作成します。名前の省略時は既定名を使います。開いた後、PresetAgent が設定を完成させます。 |
| `api.Sessions.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → メッセージを送信しモデルの応答を要求します。エージェントは `chat`、`env`、`preset` から選べます。EnvAgent は要求とルールに基づき進行の要否を判断します。旧プラグインは `stage:true` で EnvAgent に進行の検討を促せます。群像劇で `chat` に送る場合は Room を指定します。イベントの Room を引き継ぐこともできます。添付は現在の呼び出しに許可されている必要があります。 |
| `api.Sessions.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`。現在のルームの Agent の受信箱にメッセージを入れます。群像モードでは、指定した Chat に参加中の有効なキャラクターが受信します。モデルが生成中ならストリームを中断し、実行中のツールは完了まで処理を続けられます。PresetAgent は生成中である必要があります。 |
| `api.Sessions.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → 通常のエージェントの生成中にシステムメッセージを挿入でき、`{accepted:true}` を返します。待機中は履歴に書き込むためにキューに入ります。群像劇で `chat` に送る際は `participant` で一人の人物を選ぶか、`room` でルームに通知します。 |
| `api.Sessions.generateTitle` | `harness.write` | `{chat?}` → 現在の会話のタイトルを生成します。通常のチャットでは TitleAgent が ChatAgent のセッションだけを読み、タイトル、チャット、ワールドの順で最初に利用できるモデルを使います。群像劇では EnvAgent が `world` Library の `title` フィールド で Room のタイトルを更新します。 |
| `api.Sessions.branchChat` | `harness.write` | `{chat?,block}` → チェックポイントのあるユーザーメッセージ ID から分岐し、そのメッセージを再実行します。 |
| `api.Sessions.createTemporarySession` | `harness.write` | `{}` → `{id}`。現在の Chat モデルでメモリ内セッションを作成します。セッション一覧には載りません。ホスト全体で 16 件までです。 |
| `api.Sessions.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`。プラグイン自身の一時セッションで実行し、同じセッションの履歴を引き継ぎます。 |
| `api.Sessions.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`。セッションを解放します。以後この ID は使用できません。 |
| `api.Sessions.generate` | `model` | `{text,system?}` → `{text}`。Chat モデルで独立して生成します。出力は最大 384 トークンで、セッションやツールはありません。 |

書き込みは通常 `{queued:true,request}` を返します。これはワークスペースのキューに入ったことを示し、完了は対応するホストイベントまたは後続の読み取りで確認します。通常メッセージの本文は 64,000 文字までです。システム役のメッセージを送信すると生成を開始し、待機中のシステムメッセージ挿入は履歴への記録のみ行います。

<a id="topic-3"></a>

### 群像劇のルームを進行させる

群像劇の Room のストーリーイベントでは `api.Sessions.send` で EnvAgent に進行を指示します。EnvAgent はグループとメンバーを確認し、グループの作成、メンバーの置換、物語から外れたグループのアーカイブを行えます。プラグインは発生した出来事と変更したいグループを説明し、`api.Storage.getLibrary("sessions", {view: "chats"})` で結果を確認します。アーカイブは Room のセーブに残り、活動一覧と通常のチャット読み取りは現在有効なグループを使用します。

```js
async function closeStation(event, api) {
  return api.Sessions.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

人物が一時離脱・復帰する展開では、同じ `api.Sessions.send` で EnvAgent に指示します。既存の `EnsembleManagement` Skill が `api.EnsembleManagement.disableChatAgent({ participant })` と `api.EnsembleManagement.enableChatAgent({ participant, message? })` を提供し、ツールは非同期に `accepted`、`requested`、現在の `lifecycle` を返します。無効化には `enabled`、有効化には `disabled` の状態が必要です。重複、遷移中、その他不正な状態の要求は直ちにツールエラーになります。`chats` Library の `directory.agents` で人物の `lifecycle`（`enabled`、`stopping`、`disabled`、`starting`）を確認します。状態は Room とともに保存し、ストーリー条件、実行時機、ユーザー操作はプラグインが実装します。

- 無効化要求時、ホストは新しい返信タスクの受付を止め、処理中と返信待ちのメッセージを一通のシステム通知にまとめます。進行中のターンには steer で届けます。人物が処理するか見送るか決め、一時的な `ChatAgentLifecycle` Skill の `confirmChatAgentStopped` で確認した後に無効化が確定します。個別と公開のチャットはそれぞれの可視範囲を維持します。
- 有効化要求時は同じ Skill の `confirmChatAgentEnabled` で確認します。そのターンを終了し、一時 Skill を外します。ホストは有効化を知らせるシステム通知に EnvAgent の任意の `message` を付けて人物の会話に記録し、空の返信キューで新しいメッセージを受け付けます。グループへの参加、個別メッセージ、履歴は保持されます。

`getSessionInfo()` は対象を引数に取りません。ツール呼び出しやモデルターンの Hook など、現在のコールバックを起こしたセッションのスナップショットを返します。`model` はモデル ID、`provider` はホスト設定のプロバイダー ID、`contextWindow` はモデルのウィンドウ全体です。`usedTokens` はコンテキスト圧縮と同じ推定を使い、プロバイダーから入力使用量が返ると補正します。`remainingTokens` はウィンドウから現在の使用量を引いた値（最小 0）です。モデル出力の予約分はまだ差し引いていません。

日付は Room ごとに保存します。イベントで次の日付を指定するときは現在の日付を読んでから更新し、`world.changed` の `calendar` と `request` で反映を確認できます。

`api.Storage.getLibrary("sessions", {view, ...target, offset, limit})` で権限とスコープに制限されたページを開き、`api.Library.openDB` で `records` を読みます。ビューは `presets`、`rooms`、`chats`、`room`、`chat`、`worldDate`、`session` です。一覧は `getAll()`、単一項目は `get("value")` を使います。1 ページは最大 100 件です。変更できるのは `name` または日付 `date` のみで、ホストは実行前に再検証し、古いページを拒否します。書き込み権限のみの場合は `writeOnly: true` で既存値を読まずに書き込みます。DB と Asset を閉じてください。

```js
async function finishScene({ nextDate }, api) {
  const url = await api.Storage.getLibrary("sessions", { view: "worldDate" });
  try {
    const db = await api.Library.openDB(url);
    try {
      const tx = db.transaction("records", "readwrite");
      const store = tx.objectStore("records");
      const clock = await store.get("value");
      if (clock.mode === "plugin" && clock.date !== nextDate) {
        clock.date = nextDate;
        await store.put(clock, "value");
      }
      await tx.done;
    } finally { await db.close(); }
  } finally { await api.ContainerFS.close(url); }
}
```
