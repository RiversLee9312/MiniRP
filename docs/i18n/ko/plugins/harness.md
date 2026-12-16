<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · [English](../../en/plugins/harness.md) · [日本語](../../ja/plugins/harness.md) · **한국어** · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

`api.Harness.selfUUID`는 여러 실행에서 동일한 주체를 식별하고 `callerUUID`는 직접 호출자를 식별합니다. `execution`과 `callerExecution`은 각각의 실행을 식별합니다. 중첩 호출은 상위 권한을 상속하지 않습니다. `getCaller()`는 직접 호출자 정보를 반환합니다. `getExecution(id)`는 현재 실행 또는 직접 호출자의 실행 ID만 받으며 기본값은 현재 실행입니다.

## Sessions

대기열에 추가되면 요청이 접수된 것입니다. 실행 전에 호스트가 요청을 보낸 프리셋과 대상 프리셋의 접근 권한을 모두 확인합니다. 어느 한쪽의 권한이라도 취소되면 요청이 무효화됩니다. 권한이 복구된 후 다시 요청하세요.

플러그인의 `api.Sessions`에는 허용된 메서드만 표시되고 호출 시 권한을 다시 확인합니다. `api.Storage.getLibrary("sessions", scope)`로 허용된 뷰를 읽으세요.

모든 함수는 Promise를 반환합니다. 생략 가능한 대상 ID는 기본적으로 `environment`를 사용하며 필요한 컨텍스트가 없으면 거부됩니다. 읽기 API는 `offset` (0부터 시작)와 `limit` (기본 30, 범위 1~100)를 사용합니다. 메시지 형식은 `{role,agent,text}`이며 사용자, 어시스턴트, 시스템 메시지만 반환합니다. 본문은 메시지당 UTF-16 기준 최대 8192자입니다.

Preset, Room, Chat은 표준 소문자 UUID(예: `7844467a-14ae-48eb-8ef7-9c34d21b484d`)를 사용합니다. 일반 대화는 Room과 Chat의 UUID가 같고 군상극에서는 각 Chat과 Room이 서로 다른 UUID를 가집니다. 플러그인은 Environment 또는 목록 API에서 실제 ID를 가져와야 합니다. 저장된 값이나 외부 입력의 형식은 SDK의 `workspaceId(value)`로 검증할 수 있습니다. 이전의 짧은 ID는 거부되며 사람이 읽기 쉬운 이름은 표시와 사용자 선택에 적합합니다.

| API | 권한 | 인수 및 결과 |
| --- | --- | --- |
| `api.Sessions.waitForCommand` | `harness.write` | `{request}` → `{request,status}`. 상태는 `completed`, `failed`, `cancelled` 중 하나입니다. 현재 플러그인 설치와 원래 프리셋만 영수증을 읽을 수 있습니다. 작업 공간 명령이나 해당 도구 콜백과는 별도의 플러그인 호출에서 기다리세요. 대기를 취소해도 명령은 취소되지 않습니다. |
| `api.Sessions.getSessionInfo()` | `harness.read` | 현재 콜백이 모델 세션에 연결되어 있으면 `{model,provider,contextWindow,usedTokens,remainingTokens}`를 반환합니다. 계산된 컨텍스트가 있는 세션이 없으면 `null`를 반환합니다. |
| `api.Sessions.createChat` | `harness.write` | `{preset?}` → 일반 프리셋에서 채팅을 만들고 선택합니다. |
| `api.Sessions.createRoom` | `harness.write` | `{preset?}` → 군상극 프리셋에서 Room을 만들고 정의에 따라 인물과 Chat을 초기화합니다. EnvAgent가 Room 안의 그룹 채팅을 만들거나 조정하거나 보관할 수 있습니다. |
| `api.Sessions.createPreset` | `harness.write` | `{name?}` → 프리셋 초안을 만듭니다. 생략하면 기본 이름을 쓰며, 열면 PresetAgent가 설정을 마무리합니다. |
| `api.Sessions.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → 메시지를 보내 모델 응답을 요청합니다. 에이전트는 `chat`, `env`, `preset` 중에 선택합니다. EnvAgent가 요청과 규칙에 따라 진행 여부를 판단합니다. 기존 플러그인은 `stage:true`로 진행 검토를 요청할 수 있습니다. 군상극에서 `chat`에 보낼 때는 Room을 지정하며 이벤트에 Room이 있으면 사용할 수 있습니다. 첨부에는 현재 호출의 권한이 필요합니다. |
| `api.Sessions.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`. 활성 방의 Agent 받은 편지함에 메시지를 넣습니다. 군상극에서는 선택한 Chat에 참여 중인 활성 캐릭터가 받습니다. 모델이 생성 중이면 스트림을 중단하며, 실행 중인 도구는 계속 완료할 수 있습니다. PresetAgent는 생성 중이어야 합니다. |
| `api.Sessions.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → 일반 에이전트가 생성 중일 때 시스템 메시지를 삽입하고 `{accepted:true}`를 반환합니다. 유휴 상태에서는 큐에 넣어 기록에 씁니다. 군상극에서 `chat`에 메시지를 보낼 때는 `participant`로 한 인물을 선택하거나 `room`로 방에 알립니다. |
| `api.Sessions.generateTitle` | `harness.write` | `{chat?}` → 현재 대화의 제목 생성을 요청합니다. 일반 채팅에서는 TitleAgent가 ChatAgent 세션만 읽고 제목 모델, 채팅 모델, 월드 모델 순으로 사용 가능한 첫 모델을 사용합니다. 군상극은 EnvAgent가 `world` Library의 `title` 필드로 Room 제목을 갱신합니다. |
| `api.Sessions.branchChat` | `harness.write` | `{chat?,block}` → 체크포인트가 있는 사용자 메시지 ID에서 분기하고 해당 메시지를 다시 실행합니다. |
| `api.Sessions.createTemporarySession` | `harness.write` | `{}` → `{id}`. 현재 Chat 모델로 메모리 세션을 생성합니다. 세션 목록에는 나타나지 않으며 호스트 전체 한도는 16개입니다. |
| `api.Sessions.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`. 플러그인 자신의 임시 세션에서 실행하며 같은 임시 세션의 이전 대화를 유지합니다. |
| `api.Sessions.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`. 세션을 해제하며 이후 해당 ID는 사용할 수 없습니다. |
| `api.Sessions.generate` | `model` | `{text,system?}` → `{text}`. Chat 모델로 독립적으로 생성합니다. 출력은 최대 384토큰이며 세션과 도구가 없습니다. |

쓰기 작업은 보통 `{queued:true,request}`를 반환합니다. 워크스페이스 큐에 들어갔음을 뜻하며 완료는 해당 호스트 이벤트나 후속 읽기로 확인합니다. 일반 메시지 본문은 최대 64,000자입니다. 시스템 역할로 메시지를 보내면 생성을 시작하고 유휴 상태에서 시스템 메시지를 삽입하면 기록만 남깁니다.

<a id="topic-3"></a>

### 군상극 방 진행

군상극 Room의 이야기 이벤트에서 `api.Sessions.send`로 EnvAgent에 진행 지침을 보냅니다. EnvAgent는 그룹 및 구성원을 확인하고 그룹을 생성하거나 구성원을 교체하거나 퇴장한 그룹을 보관할 수 있습니다. 플러그인은 실제 사건과 조정할 그룹을 설명하고 `api.Storage.getLibrary("sessions", {view: "chats"})`로 결과를 확인합니다. 보관된 그룹은 Room 저장 파일에 남고 활성 목록과 일반 채팅 읽기에서는 현재 유효한 그룹을 사용합니다.

```js
async function closeStation(event, api) {
  return api.Sessions.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

인물이 잠시 활동을 멈추거나 복귀해야 할 때 플러그인은 같은 `api.Sessions.send`로 EnvAgent에 지시합니다. 기존 `EnsembleManagement` Skill은 `api.EnsembleManagement.disableChatAgent({ participant })`와 `api.EnsembleManagement.enableChatAgent({ participant, message? })`를 제공하고 도구는 비동기로 `accepted`, `requested` 및 현재 `lifecycle`를 반환합니다. 비활성화하려면 `enabled`, 활성화하려면 `disabled` 상태여야 합니다. 중복 요청, 전환 중의 요청 및 다른 잘못된 상태는 즉시 도구 오류를 반환합니다. `chats` Library의 `directory.agents`로 인물의 `lifecycle` (`enabled`, `stopping`, `disabled` 또는 `starting`)를 확인합니다. 상태는 Room에 저장되며 이야기 조건, 발동 시점, 사용자 상호작용은 플러그인이 구현합니다.

- 비활성화 요청 시 호스트는 새 답변 작업을 받지 않고 처리 중인 메시지와 답변 대기 메시지를 하나의 시스템 알림에 모읍니다. 진행 중인 턴이 있으면 steer로 전달합니다. 인물이 메시지를 처리할지 내려놓을지 결정하고 임시 `ChatAgentLifecycle` Skill의 `confirmChatAgentStopped`로 확인한 뒤 정식으로 비활성화됩니다. 개인 및 공개 채팅은 각각의 가시성 경계를 유지합니다.
- 활성화 요청 시 같은 Skill의 `confirmChatAgentEnabled`로 확인합니다. 확인 후 턴을 마무리하고 임시 Skill을 제거합니다. 호스트는 활성화되었다는 시스템 알림에 EnvAgent의 선택적 `message`를 첨부해 인물 세션에 기록하고 빈 답변 큐에서 새 메시지를 받습니다. 그룹 구성원 관계와 개인 메시지, 기록은 유지됩니다.

`getSessionInfo()`는 대상 인수를 받지 않고 도구 호출 또는 모델 턴 Hook 등 현재 콜백을 일으킨 세션의 스냅샷을 반환합니다. `model`는 모델 ID, `provider`는 호스트에 설정된 제공자 ID, `contextWindow`는 전체 모델 창입니다. `usedTokens`는 컨텍스트 압축과 같은 추정치를 사용하고 제공자가 입력 사용량을 반환하면 보정합니다. `remainingTokens`는 전체 창에서 현재 사용량을 뺀 값으로 최솟값은 0입니다. 모델 출력용 예약 공간은 아직 차감하지 않은 수치입니다.

날짜는 Room별로 저장합니다. 이야기 이벤트에서 다음 날짜를 지정하려면 먼저 현재 날짜를 읽고 갱신합니다. `world.changed`의 `calendar` 및 `request`로 반영된 변경을 확인할 수 있습니다.

`api.Storage.getLibrary("sessions", {view, ...target, offset, limit})`로 권한과 범위에 따라 필터링된 페이지를 열고 `api.Library.openDB`로 `records`를 사용합니다. 뷰는 `presets`, `rooms`, `chats`, `room`, `chat`, `worldDate`, `session`입니다. 목록에는 `getAll()`, 단일 항목에는 `get("value")`를 사용합니다. 페이지당 최대 100개입니다. `name` 또는 날짜 `date`만 수정할 수 있으며 호스트가 실행 전에 다시 검사하고 오래된 페이지는 거부합니다. 쓰기 권한만 있는 경우 `writeOnly: true`로 기존 값을 읽지 않고 기록합니다. DB와 Asset 핸들을 닫으세요.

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
