<a id="topic-1"></a>

# 플러그인으로 에이전트, 이벤트, UI 연결하기

<!-- doc-languages -->
[简体中文](../../../plugins/automation.md) · [繁體中文](../../zh-TW/plugins/automation.md) · [English](../../en/plugins/automation.md) · [日本語](../../ja/plugins/automation.md) · **한국어** · [Español](../../es/plugins/automation.md) · [Français](../../fr/plugins/automation.md) · [Deutsch](../../de/plugins/automation.md)
<!-- /doc-languages -->

사용자가 “다리의 수문이 곧 닫힐 것 같아”라고 하면 ChatAgent는 현장 인물을 연기하면서 스킬로 위험을 보고할 수 있습니다. EnvAgent가 세계에 변화가 생겼는지 판단하고 결과를 상태 카드에 표시할 수 있습니다. 대화를 진입점으로 삼아 규칙, 상태, UI가 각자 역할을 맡습니다.

<a id="topic-2"></a>

## 전체 흐름

[터미널 상태 예제](../../../../examples/room-status/plugin/)는 방 안의 당번 상태를 관리합니다. 다음 흐름을 살펴보세요.

1. ChatAgent 또는 EnvAgent가 `minirp://skills/example.minichat.roomstatus/Status`를 활성화해 허용된 상태를 읽고 카드를 표시하며 `report`로 변경 사항을 기록합니다.
2. 에이전트가 `report`에 새 상태를 짧게 설명해 전달합니다. JavaScript 핸들러가 현재 리비전을 읽고 입력을 검증한 뒤 `Library.transform`를 호출합니다.
3. 저장에 성공하면 호스트가 `state.changed`를 예약합니다. 핸들러는 이벤트의 이전 값과 현재 값을 비교해 변화를 판단하고 `api.Sessions.send`로 EnvAgent에 세계 진행 여부의 검토를 요청합니다. 이 API는 대기열 접수 결과를 반환합니다.
4. EnvAgent가 세계 규칙에 따라 실제 변경을 결정합니다. 일반 대화에서 예제의 `minirp://skills/example.minichat.roomstatus/Notifications`를 활성화하고 `notifyStatus`를 호출하면 플러그인이 `api.Sessions.insertSystemMessage`로 ChatAgent에 시스템 메시지를 전달합니다. 군상극에서는 `Communications`의 `api.Communications.chatSend`으로 Chat에 알리거나, `Communications`의 `api.Communications.sendMessage`로 같은 Room의 Agent에게 메시지를 보냅니다. 예제는 Room 범위를 사용하므로 같은 Room의 여러 Chat에서 같은 상태를 읽습니다.
5. 에이전트가 `api.OpenUI.show({skill: parseURL("minirp://skills/example.minichat.roomstatus/Status", "skill"), id: "station"})`를 호출하면 Android에 OpenUI 카드가 표시됩니다. 기본 상태가 바뀌면 열린 카드도 갱신됩니다. 과거 채팅을 다시 열 때도 플러그인에서 현재 상태를 읽습니다.

`report`의 도구 추적을 펼치면 보고 내용과 실제 저장값을 두 읽기 전용 카드에서 볼 수 있습니다. 원본 인수와 결과는 복사할 수 있습니다. 카드는 해당 도구 호출의 데이터를 받습니다. [도구 추적 표시](skills-settings.md#topic-3)를 참고하세요.

예제 소스를 패키징하고 서명한 뒤 프리셋에서 활성화합니다. PresetAgent에게 이 가이드를 읽고 현재 프리셋에서 기존 초안을 열거나 새 초안을 만든 뒤 플러그인을 디버깅하고 요청에 따라 게시해 달라고 할 수도 있습니다. 수동 패키징은 [개발 가이드](packaging.md)를 참고하세요.

예제는 `manifest.library`의 `i18n`로 설정, 카드 제목, 스킬 문구의 중국어 간체 번역을 제공하며 실행 시 콜백의 `api.environment.locale`에 따라 상태 입력 오류 문구를 만듭니다. [매니페스트 및 런타임 현지화](runtime.md#topic-6)를 참고하세요.

<a id="topic-3"></a>

## 상태와 카드 선언

`manifest.library` 최상위의 `stateEntries`에 항목별로 `key`, `scope`, `description`, `initial` 및 선택 사항인 `onChange`를 선언합니다. `initial`는 JSON 객체이며 초깃값을 읽을 때 리비전은 0입니다. 설명에는 이 상태의 의미와 참조 시점을 적고 변경 검증은 업무 핸들러에 구현합니다.

`cards`에 항목별로 `id`, `title`, `program` 및 선택적인 `state`, `labels`를 선언합니다. `state`에는 상태 항목의 `key` 문자열을 지정합니다. OpenUI Lang 프로그램은 `$line`로 해당 값의 `line` 필드를 참조합니다. 예제는 [카드 현지화](state.md#topic-4)로 `$title`와 `$labels.current`를 제공합니다.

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

렌더러가 지원하는 컴포넌트를 사용합니다. 폼과 버튼은 OpenUI의 대화 계속 작업으로 사용자 선택을 에이전트에 전달하고 에이전트가 업무 도구를 호출합니다. 임시 폼 상태는 렌더러가 관리하고 장기 상태는 플러그인이 확정해 저장합니다.

`skills[].stateEntries`와 `skills[].cards`로 공개 범위를 제한합니다. 활성화 후 Code Mode에서 `api.Skills.inspect`로 읽기 전용 `stateLibrary`와 `cards`를 확인하세요. `state`의 각 레코드에는 `value`, `revision`, `scope`, `description`가 포함됩니다. 상태 변경에는 `skills[].service`의 공개 메서드를 사용하세요.

```ts
const info = await api.Skills.inspect({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })
await using db = await api.Library.read(info.stateLibrary)
return await db.get("state", "station")
```

<a id="topic-4"></a>

## 초안에서 카드 디버깅

PresetAgent는 현재 플러그인 프로젝트에서 `PluginDev`를 활성화하면 Android에서 다음 과정을 독립적으로 수행할 수 있습니다.

1. `(await api.Skills.inspect("OpenUI")).catalog`에서 읽기 전용 Library를 엽니다. `catalog` 저장소의 `root`에서 `available`을 확인한 후 `text`에서 Android 렌더러의 구성 요소 시그니처를 검색하세요.
2. 초안의 `manifest.library`에 카드를 쓰고 `api.OpenUI.preview({id})`로 선언한 카드를 미리 봅니다. 미리보기는 초안에 서명해 로드하고 OpenUI 진단, 렌더링 텍스트, 크기, 가로 넘침, 컨트롤 목록을 반환합니다. `width`와 `dark`로 다양한 레이아웃과 밝은·어두운 테마를 확인합니다.
3. `handler`를 실제 식별자를 넣은 `parseURL("minirp://hooks/<owner>/<handler>", "hook")` 등의 같은 패키지 핸들러 HookURL로 설정하고 `event`를 전달하면 초안 콜백을 먼저 실행해 테스트 데이터를 채울 수 있습니다. 일반 세션은 가상 Chat과 Room에 같은 ID를 사용하며 `ensemble: true`는 다른 ID를 사용합니다. 매번 독립된 임시 저장소에서 시작합니다.
4. 결과에서 컨트롤 레이블을 골라 `steps`로 최대 여섯 단계를 재생합니다. `value`를 생략하면 컨트롤을 클릭하며 직접 값을 설정할 수 있는 네이티브 입력에는 `value`도 전달할 수 있습니다. 단계별로 조작 결과, 렌더링 내용, 상태를 확인합니다. 폼 제출이나 링크 열기는 작업과 인수를 기록하므로 실제 페이로드를 검토할 수 있습니다.
5. 이미지 입력을 지원하는 모델은 `screenshot: true`를 전달할 수 있습니다. 호스트가 조작 후 카드를 캡처해 PNG를 다음 모델 요청에 이미지로 첨부합니다. 긴 카드는 첫 화면을 캡처하고 결과에 `cropped`가 포함됩니다.
6. `await api.Storage.getContainer("pluginDraft")`로 현재 플러그인 프로젝트를 찾고 `api.ContainerFS.getFile`로 소스의 PathURL을 얻은 뒤, 필요하면 `api.Ripgrep.search`와 `api.Ripgrep.replace`로 위치를 찾아 수정하고 같은 미리보기를 다시 실행합니다. 게시가 요청되면 독립 실행 가능한 Action 테스트를 `pluginPublish`와 함께 제출합니다. 대상 프리셋의 채팅에서 해당 Skill로 카드를 띄우고 실제 조작을 확인합니다. 역할 및 진입점은 [배포된 플러그인 검증](packaging.md#topic-6)을 참고하세요.

미리보기는 채팅의 Android WebView와 OpenUI 컴포넌트를 재사용합니다. 오프라인에서 구조화된 결과를 반환하며 원격 이미지와 지도 타일은 실제 사용 시 네트워크로 불러옵니다. 데스크톱 WebUI는 브라우저에서 대화형 미리보기를 엽니다.

<a id="topic-5"></a>

## 읽기, 갱신, 구독

- `await api.Storage.getLibrary("state", scope)` → `await api.Library.read(url)` → `await db.get("state", key)` → `{key,value,revision}`
- [`await edit.put("state", {revision,value}, key); await edit.finish()`](state.md)
- 선택적인 `onChange`에는 자기 패키지의 Hook URL을 지정합니다. 이벤트는 `name:"state.changed"`, `key`, `scope`, `revision`, `value`, `previous`를 포함하며 저장 성공 후 발생합니다. 같은 작업은 멱등하게 처리하고 외부 부수 효과는 처리한 리비전 또는 업무 ID로 중복을 막습니다.
- `current()`는 최신 상태를 읽으며 첫 발행 전에는 `undefined`입니다. `next()`는 새 값을 기다립니다. `api.Hooks.stateFlow(field)`는 현재 상태와 합쳐진 변경을, `api.Hooks.sharedFlow(field)`는 중복을 포함한 새 이벤트를 전달합니다. 턴 간 알림에는 호스트가 지원하는 Flow를 `api.Communications.subscribeFlow({flow})`에 전달하고, `unsubscribeFlow({id})`에 사용할 `id`를 보관합니다. 같은 세션을 다시 열면 구독이 복원됩니다. 새 알림은 권한과 일시 정지 조건에 따라 에이전트를 깨웁니다.
- 에이전트는 업무 도구로 쓰기를 요청하고 플러그인이 조건을 검증해 자체 저장소에 저장합니다. 세션 DB 프로젝션은 읽기와 구독에 사용하며 기준 데이터는 플러그인 상태입니다.

<a id="topic-6"></a>

## 범위 선택

| 범위 | 용도 | 예 |
| --- | --- | --- |
| `session` | 한 에이전트의 비공개 작업 상태. | 특정 인물의 조사 단서. |
| `room` | 군상극 Room의 모든 Chat이 공유하는 데이터. 일반 세션에서는 Chat과 동일. | 같은 방의 수문 상태. |
| `chat` | 한 Chat만 쓰는 데이터. | 조타실 Chat만의 조사 기록. |
| `preset` | 같은 프리셋에서 공유하는 설정이나 자료. | 선택 가능한 지도 목록. |

군상극에서 `api.environment.room`는 바깥 Room의 ID, `chat`는 그 안의 현재 Chat ID, `participant`는 현재 인물입니다. 방 목록에서는 `room`가 있지만 `chat`는 없을 수 있습니다. 인물은 `api.Communications.chatSend`로 참여한 Chat에 발언하고 EnvAgent는 `chats` Library로 구성원을 관리합니다.

`current()`는 최신 상태를 읽으며 첫 발행 전에는 `undefined`입니다. `next()`는 새 값을 기다립니다. `api.Hooks.stateFlow(field)`는 현재 상태와 합쳐진 변경을, `api.Hooks.sharedFlow(field)`는 중복을 포함한 새 이벤트를 전달합니다. 턴 간 알림에는 호스트가 지원하는 Flow를 `api.Communications.subscribeFlow({flow})`에 전달하고, `unsubscribeFlow({id})`에 사용할 `id`를 보관합니다. 같은 세션을 다시 열면 구독이 복원됩니다. 새 알림은 권한과 일시 정지 조건에 따라 에이전트를 깨웁니다.

<a id="topic-7"></a>

## 유지보수 가능한 연동 만들기

‘인계 확인’, ‘용의자 단서 검증’처럼 의미가 분명한 이벤트 이름을 사용합니다. 이벤트를 일으키는 도구가 입력과 권한을 확인하도록 합니다. EnvAgent만 아는 규칙은 환경 계층에 두고 인물에게는 필요한 결과와 출처를 알립니다. 플러그인 간 이벤트와 콘텐츠 교환에는 `api.Hooks.source<T>(service).ready.emit(value)`와 서명된 Asset을 사용합니다. UI 버튼을 기존 업무 작업에 연결해 선택, 표시, 에이전트 호출이 같은 규칙을 쓰게 합니다.

정상 갱신, 중복 입력, 동시 쓰기, 방 컨텍스트 없음, 같은 Room의 두 Chat에서 같은 이름의 상태 키 사용, 플러그인 범위 철회, 기존 채팅 다시 열기를 테스트합니다. 큐 접수를 실행 완료로 간주하지 말고 실제 상태와 보이는 결과를 확인하세요. 군상극은 한 Room의 두 Chat과 한쪽에만 참여한 인물 한 명 이상으로 경계를 검증합니다.

군상극 인물은 병렬로 준비합니다. Room이 열린 동안 인물은 참여한 장면의 메시지를 계속 처리하고 사용자가 장면을 바꾸거나 나가도 도구를 호출할 수 있습니다. 준비와 도입에 필요한 공유 상태는 매니페스트에 선언하거나 처음 사용하는 도구가 멱등하게 초기화합니다. `Hooks.onRoomLoaded`는 도입 완료 후 비동기로 전달되어 그 시점에 시작할 작업에 적합합니다. 공유 상태의 동시 충돌은 리비전 번호로 처리하고 인물별 시작과 종료 이벤트는 서로 다른 순서로 도착할 수 있음을 고려하세요.
