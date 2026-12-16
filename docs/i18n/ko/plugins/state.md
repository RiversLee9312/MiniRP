<a id="topic-1"></a>

# 데이터베이스와 구조화된 상태

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · **한국어** · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Library

```ts
const volume = await api.Storage.getContainer("plugin")
const file = await api.ContainerFS.getFile(volume, "settings.library")
const asset = await api.ContainerFS.open(file, ["read"])
try {
    const db = await api.Library.openDB(asset)
    try {
        const tx = db.transaction("settings", "readonly")
        const flag = await tx.store.get("flag")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(asset) }
```

동일한 패키지 ID와 서명 인증서로 업데이트하면 `api.Storage.getContainer("plugin", scope)`가 첫 접근 시 이전 `db` API 데이터를 마이그레이션합니다. `api.ContainerFS`로 `data.library`를 엽니다. `entries` 저장소는 원래 키를 유지하며 각 레코드에는 `content`, `revision`, `updatedAt`이 포함됩니다. 새 Library는 편집할 수 있습니다. 호스트는 마이그레이션 결과를 검증하고 복구용으로 이전 데이터베이스를 보관합니다.

<a id="topic-3"></a>

## 구조화된 상태와 카드

`api.environment`에서 `session`, `chat`, `room`, `preset`, `agent` 및 군상극의 `participant`를 제공할 수 있습니다. 해당 이벤트에 대상이 없으면 필드가 빠지거나 `null` 일 수 있습니다. DB API와 구조화된 상태는 모두 `session`, `room`, `chat` 및 `preset`를 지원합니다. 일반 대화에서 `room`와 `chat`는 같은 저장 범위를 가리킵니다. 군상극의 Room 범위는 그 안의 모든 Chat을 포함하며 호스트가 Room과 Chat 두 단계로 Chat 범위를 격리합니다.

| API | 인수 및 결과 |
| --- | --- |
| `db.transaction("state", "readonly").store.get(key)` | `{key,value,revision}` |
| `const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | 새 값을 저장한 뒤 이 패키지의 Hook에 `{name:"state.changed",key,scope,value,previous,revision}`를 보냅니다. 같은 값을 쓰면 기존 리비전을 유지합니다. |
| `skills[].stateEntries` | 허용된 Skill의 읽기 전용 Library에서 상태를 읽습니다. 변경은 플러그인 작업으로 처리합니다. `api.Skills.inspect(skillUrl)` → `stateLibrary` → `state` → `db_key` → `api.Hooks.watch({key})`. |
| `skills[].cards` | 지정한 역할에 이 플러그인이 선언한 카드의 참조를 허용합니다. 카드에 바인딩된 상태는 현재 범위에서 읽습니다. |

`onChange`를 선언한 항목은 SQLite에 쓰기 전에 알림을 보낼 큐 공간을 확보합니다. 큐가 가득 차면 `tx.done`는 오류를 반환하고 값과 리비전 번호를 그대로 유지합니다. 호출자는 나중에 현재 리비전 번호로 재시도할 수 있습니다.

```js
const container = await api.Storage.getContainer("plugin", "room")
const file = await api.ContainerFS.getFile(container, "state.library")
const url = await api.ContainerFS.open(file, ["read", "write"])
try {
    const db = await api.Library.openDB(url)
    try {
        const tx = db.transaction("state", "readwrite")
        const {revision} = await tx.store.get("station")
        await tx.store.put({revision, value: {line: "Ready"}}, "station")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(url) }
```

전체 필드, 예제 프로그램, 구독 동작, 이벤트 중복 방지는 [플러그인 연동 가이드](automation.md)를 참고하세요.

<a id="topic-4"></a>

### 카드 현지화

`cards[].labels`에 번역할 문구를 선언합니다. 카드마다 문구 키 1~48개를 선언할 수 있습니다. 키는 영문자로 시작하며 영문자, 숫자, 밑줄을 포함해 최대 48자입니다. 각 문구는 최대 240자입니다.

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

`labels`를 선언한 카드에는 `$labels`, `$title`, `$locale`가 자동으로 추가되므로 카드에 바인딩하는 상태에서는 이 세 키를 피하세요. 카드를 열거나 화면 언어를 바꾸면 호스트가 [매니페스트 현지화 규칙](runtime.md#topic-6)에 따라 문구를 다시 결정하고 저장된 상태와 같은 서명 프로그램을 사용합니다. 사용자 입력이나 보고서 내용 같은 상태 필드는 원문으로 표시합니다. [도구 추적 카드](skills-settings.md#topic-3)에도 이 선언을 사용할 수 있습니다.

핸들러에서 언어별 콘텐츠를 생성하려면 SDK의 `defineI18n`를 사용할 수 있습니다. 예를 들어 도구가 반환값에 번역문을 추가하면 결과 카드가 `$data`로 참조합니다. 콜백마다 해당 호출의 언어에 맞춰 문구를 계산하세요. 화면 언어가 바뀔 때 즉시 갱신되어야 하는 독립 필드 레이블은 `cards[].labels`에 둡니다.
