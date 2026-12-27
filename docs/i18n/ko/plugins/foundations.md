# 플러그인과 Skill

모든 공개 기능은 표준 Skill 모델을 사용합니다. Skill 이름은 PascalCase, Action과 Hook 및 매개변수는 camelCase입니다. 기능이 불명확하면 `api.Skills.list()`로 찾고 활성화 후 `inspect(url)`로 현재 계약을 확인한 뒤 `open(url)`으로 호출합니다. 에이전트는 목록의 SkillURL을 모델 도구 `activateSkill`에 전달합니다. 플러그인은 허가된 Skill을 바로 찾을 수 있습니다. Assets는 허가된 에이전트에서 기본 활성화됩니다.

## Ripgrep: 검색과 편집

검색 패턴과 `find`의 길이는 1~1,048,576단위입니다. 텍스트는 UTF-16 코드 단위, 바이너리는 바이트 단위입니다.

`await api.Ripgrep.search(options)`와 `await api.Ripgrep.replace(options)`에 `string`, `blob`, `asset`, `path` 중 하나만 지정합니다. 문자열 위치는 UTF-16 코드 단위, 바이너리 위치는 바이트 단위입니다. Blob의 MIME은 유지되며 호스트가 Asset과 PathURL 권한을 확인합니다.

큰 일반 파일에서는 리터럴을 검색한 뒤 결과의 `start`, `end`, `version`을 바꾸기 작업에 전달합니다. ContainerFS는 범위만 지정한 편집을 스트리밍으로 처리하고 게시 전에 원본 버전을 검증합니다. 정규식 검색과 `find` 바꾸기는 최대 128 MiB의 일반 파일을 메모리에 읽습니다. `.library`에는 레코드 키와 JSON Pointer를 사용하세요. 손상된 라이브러리는 텍스트로 편집할 수 없습니다.

검색은 `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset`, `mode`를 받습니다. 일치 항목에는 `start`, `end`와 캡처가 포함됩니다. `mode: "files"`는 페이지 단위 `files`와 `fileCount`를 반환합니다.

모든 편집은 원본 기준입니다. `{start,end,replace?,expect?}`는 반열림 구간을 바꾸며 위치가 같으면 삽입, 대체값을 생략하면 삭제합니다. `{find,replace?,all?}`는 기본적으로 정확히 한 번 일치해야 합니다. 정규식 편집은 `{find,regex:true,replace,all?}`와 `$1`, `$<name>`, `$&`, `$$`를 지원합니다. 잘못되거나 충돌하는 편집은 사전 검증에 실패하고 `dryRun`은 게시하지 않습니다. 디렉터리는 모든 대상을 먼저 검증한 뒤 파일별로 원자적으로 커밋합니다. 동시 변경이나 중단 시 앞선 파일은 커밋되었을 수 있으며 오류는 실패한 PathURL을 식별합니다.

## 호출 한 번에서 시작하기

플러그인은 TypeScript로 개발하고 게시할 때 JavaScript로 컴파일합니다. Agent는 Code Mode에서 PsychoScript로 활성화한 Skill을 호출합니다. 두 방식 모두 같은 서비스 계약을 사용합니다.

모든 공개 기능은 Skill을 통해 노출합니다. 플러그인은 내부 핸들러와 이벤트 소스를 등록할 수 있습니다. 다른 플러그인은 해당 기능을 내보낸 Skill의 접근 확인을 통과해야 호출하거나 구독할 수 있습니다. URL을 안다고 접근 권한이 생기지는 않습니다.

## 플러그인 전용 Skill 선언하기

`manifest.library`의 `manifest` 저장소에 있는 `root` 레코드를 편집합니다. 아래 예에서는 플러그인 ID 정보와 진입점을 생략합니다. 예제 패키지 이름은 `example.reports`입니다.

```json
{
  "actions": {
    "services": { "reports": { "source": "index.ts", "interface": "Reports" } }
  },
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{
    "name": "Reports",
    "description": "보고서를 저장하고 갱신합니다.",
    "important": "보고서에 인증 정보를 쓰지 마세요.",
    "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" },
    "access": { "plugins": ["protected"] },
    "service": { "type": "action", "href": "minirp://actions/example.reports/reports" }
  }]
}
```

공개 서비스는 각각 하나의 Skill에 속합니다. 이벤트만 내보내는 서비스는 인터페이스에 읽기 전용 이벤트 필드만 선언하면 됩니다. 서비스 접근 규칙은 Skill의 `access`에 지정합니다. 문서 Library는 공개되므로 비공개 정보는 넣지 마세요.

## 이전 버전에서 이전하기

이전의 `skills[].exports`, `skills[].tools`, `agents`, `instructions` 필드를 사용하면 게시할 수 없습니다. 업무 동작을 TypeScript 서비스 메서드로 옮기고, 역할은 `access.agents`에, 절차와 매개변수 설명은 문서 Library에 넣습니다. `(await api.Skills.open({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })).report({line:"인수인계 완료"})`처럼 메서드를 이름으로 직접 호출합니다. 메서드 이름은 현재 Skill 안에서 해석됩니다.

설치된 서명 패키지를 업데이트할 때는 기존의 짧은 ID, 패키지 이름, 서명 인증서를 유지합니다. 이전 패키지는 업데이트할 때까지 비활성 상태로 남습니다. 업데이트 뒤 `api.Storage.getContainer("plugin", scope)`으로 이전 `db` API를 사용한 범위에 처음 접근하면 해당 범위의 데이터를 이전합니다. `api.ContainerFS`로 `data.library`를 열고 `api.Library`의 `entries` 저장소를 기존 키로 읽거나 갱신합니다. 이전한 레코드에는 `content`, `revision`, `updatedAt`이 포함됩니다. 호스트는 이전 결과를 검증하고 전환하며, 롤백에 대비해 이전 데이터베이스를 보존합니다. `session`, `chat`, `room`, `preset`은 현재 호출 컨텍스트에서 결정됩니다. 기존 `state.library`도 별도로 열 수 있습니다.

권한이 부여된 리소스를 반환하려면 AssetURL 또는 AssetURL 배열을 반환하는 메서드 이름을 `assetResults`에 적습니다. 호스트는 실제로 반환된 리소스를 검증하며, 입력된 리소스는 현재 호출에서만 엽니다. 플러그인 저장소에서 아직 열린 파일을 반환하려면 핸들에 `read`와 `ownership` 권한이 모두 있어야 합니다. 호스트는 호출이 끝나기 전에 파일 내용을 읽기 전용 스냅샷에 복사합니다. 현재 Agent는 7일 동안 이 스냅샷을 읽을 수 있습니다. Media나 Network에서 생성한 임시 출력도 같은 방식으로 반환할 수 있습니다. 작업 컨테이너와 호스트가 관리하는 파일은 이렇게 재위임할 수 없습니다.

카드를 표시할 때는 `display`에서 메서드 이름을 키로 사용해 번역 제목과 읽기 전용 카드를 참조하는 `presentation`을 설정합니다. `assetResults`와 `display`에서 참조하는 메서드는 서비스 계약에 정의되어 있어야 합니다. 기존 `stateEntries`와 `cards`는 계속해서 상태 투영과 카드의 범위를 제한합니다.

## 접근할 주체 지정하기

- `access.plugins`는 `private`, `protected`, `public`과 지정된 `{packageName, signer}`를 지원합니다. signer는 64자리 SHA-256 인증서 지문입니다. 이전 `*`는 공개를 뜻합니다. `same-signer`는 양쪽 모두 그룹을 지정하지 않은 경우에만 기존 인증서 일치 규칙을 따르며, 그 외에는 같은 그룹도 필요합니다.
- `access.visibility`는 추가 제한입니다. `private`는 자신만, `protected`는 같은 신뢰 그룹만 허용합니다. `public`도 역할 또는 플러그인 권한, 프리셋 범위, 리소스 권한을 충족해야 합니다.
- 플러그인 `groupId`는 역도메인 형식이며 기본값은 패키지 이름입니다. 호스트는 인증서 지문을 확인하고 서명자가 다른 같은 그룹을 거부합니다. 프리셋도 같은 형식의 그룹을 선언할 수 있지만 신뢰는 해당 프리셋으로 제한됩니다. 기본적으로 UUID로 격리되며 복사나 이름 일치로 권한을 얻지 못합니다. `base`는 예약되어 있습니다.
- 서비스 메서드는 `(input, api)`를 받습니다. `api.Harness.selfUUID`와 `callerUUID`는 현재 주체와 직접 호출자를, `execution`과 `callerExecution`은 각 실행을 구분합니다. `await api.Harness.getCaller()` 또는 `await api.Harness.getExecution(id)`로 현재 또는 직접 상위 실행을 조회합니다. 중첩 호출은 더 위 호출자의 권한을 상속하지 않습니다. UUID는 자격 증명이 아닙니다.
- `access.agents`에 Agent 역할을 나열합니다. 이 필드가 없으면 Agent에 Skill이 보이지 않습니다. 역할이 일치하고 Skill을 활성화한 Agent만 사용할 수 있습니다.
- 두 그룹을 함께 지정할 수 있습니다. 런타임은 서명, 설치 상태, 프리셋 범위도 확인합니다. AssetURL을 전달할 때도 해당 Asset의 접근 규칙을 충족해야 합니다.

## 플러그인에서 Skill 찾고 사용하기

서비스는 Action을 Promise를 반환하는 메서드로, 스트림을 읽기 전용 필드로 선언합니다. SDK의 `HookField`을 명시적으로 가져옵니다. 이 인터페이스에는 `current()`와 `next()`만 있습니다. SDK의 Flow 어댑터는 표준 비동기 반복 프로토콜을 구현합니다.

호스트는 텍스트 리터럴을 스트리밍 검색하며 대소문자, 문맥 및 페이지 옵션을 지원합니다. 매우 긴 문맥 행은 메모리에 보관합니다. 정규식 검색과 바꾸기는 리소스별 크기 제한을 따릅니다. 정규식은 JavaScript 형식이지만 일부 경계 표현식은 호스트와 로컬 실행 환경에서 다를 수 있습니다.

Harness와 내장 플러그인에도 같은 계약이 적용됩니다. 공개 C# Action과 읽기 전용 `SkillHook<T>` 필드를 소유 Skill에 등록하세요. 탐색, 바인딩, 실행, 읽기, 구독은 등록된 계약에서 현재 호출자의 권한을 확인합니다. 바로가기도 동일하게 권한이 확인된 Stub을 사용합니다. 내부 주소나 특별 권한으로 등록과 권한 확인을 우회할 수 없습니다.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** 보고서를 저장하고 저장된 값을 반환합니다. */
    report(input: { line: string }): Promise<{ line: string }>
    /** 저장한 뒤 가장 최근 보고서를 발행합니다. */
    readonly ready: HookField<{ line: string }>
}
```

발행 플러그인은 `globalThis.services.reports`에 `report`를 구현합니다. 발행자는 자신의 서비스 URL에서 쓰기 전용 `StateSource<T>`를 가져옵니다. 각 필드에서 호출할 수 있는 메서드는 `emit`뿐입니다. 호스트가 상태를 받으면 소비자를 기다리지 않고 Promise를 완료합니다.

```ts
const service = {type:"action", href:"minirp://actions/example.reports/reports"} as const
const output = api.Hooks.source<Reports>(service)
await output.ready.emit({ line: "인수인계 완료" })
```

소비 플러그인은 `api.Actions.stub<Reports>(service)` 또는 `await api.Skills.open<Reports>(skill.url)`로 같은 Stub을 가져옵니다. Action 결과와 오류에는 `async`와 `await`를 사용합니다.

```ts
const reports = api.Actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "인수인계 완료" })
const after = await update
```

`current()`는 현재 값을 읽으며, 첫 발행 전에는 `undefined`를 반환합니다. `next()`는 호출 뒤 발행되는 새 값을 기다립니다. 상태는 프리셋, 플러그인 설치 인스턴스, 필드별로 분리해 메모리에만 둡니다. 다시 로드하거나 재시작하면 지워지므로 계속 보관할 상태는 Library에 씁니다.

## 스트림 소비 방식 선택하기

```ts
for await (const report of api.Hooks.stateFlow(reports.ready)) {
    if (report.line === "인수인계 완료") break
}
```

- `stateFlow(field)`에는 `current()`가 있습니다. 첫 반복에서 기존 상태를 읽고, 이후 같은 값은 합칩니다. 느린 소비자에게는 최신 상태만 전달됩니다.
- `sharedFlow(field)`는 처음으로 다음 항목을 요청할 때부터 새 값을 받습니다. 중복은 유지하며 현재 상태를 다시 보내지 않습니다. 반복자마다 64개 값을 별도로 버퍼링하며 원래 순서와 접두사를 보존합니다. 버퍼가 가득 찬 뒤 새 값이 들어오면 버퍼링된 접두사를 모두 소비한 뒤 `FlowGapError`(`code: "flow_gap"`, `needsResync: true`, `skipped`는 건너뛴 값의 수)를 던지고 해당 반복자를 닫으며, 누락을 업무 값으로 yield하지 않습니다. `stateFlow`는 계속 최신 상태로 합칩니다.
- `break` 또는 반복자의 `return()`으로 소비를 끝냅니다. 플러그인 호출 또는 한 번의 `exec`가 끝나면 호스트가 남은 읽기를 해제합니다. 핫 스트림은 자체적으로 끝나지 않습니다.

`current()`는 최신 상태를 읽으며 첫 발행 전에는 `undefined`입니다. `next()`는 새 값을 기다립니다. `api.Hooks.stateFlow(field)`는 현재 상태와 합쳐진 변경을, `api.Hooks.sharedFlow(field)`는 중복을 포함한 새 이벤트를 전달합니다. 턴 간 알림에는 호스트가 지원하는 Flow를 `api.Communications.subscribeFlow({flow})`에 전달하고, `unsubscribeFlow({id})`에 사용할 `id`를 보관합니다. 같은 세션을 다시 열면 구독이 복원됩니다. 새 알림은 권한과 일시 정지 조건에 따라 에이전트를 깨웁니다.

```ts
const reports = await api.Skills.open({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const flow = api.Hooks.sharedFlow(reports.ready)
const {id} = await api.Communications.subscribeFlow({flow})
return id
```

Room 또는 Preset Library의 `Library.watch` Shared 구독에서 관찰 기록이 보존 창을 벗어나거나 epoch가 재설정되거나 기록이 불연속이면 Inbox로 위치 정보만 담은 갭 알림이 전달됩니다. `kind: "gap"`, `needsResync: true`, `reason`은 `"retention"`, `"epoch"` 또는 `"discontinuity"`입니다. 업무 페이로드는 포함되지 않으며 `flows` Library에도 해당 갭의 가짜 값이 없습니다. 호스트는 알림을 발행한 뒤 해당 구독 커서를 현재 리비전으로 진행합니다. 호출자는 현재 Library를 다시 읽은 다음 이후 이벤트를 소비합니다. Hook journal의 전역 `seq`가 서로 다른 소스 사이에서 건너뛰는 것은 정상이며 숫자가 연속되지 않는다는 이유만으로 갭을 오보고하지 않습니다.

## 인수와 반환값의 유형 구분하기

하나의 메서드 시그니처에 객체 유형을 2~32개 지정할 수 있습니다. 각 유형에 고유한 필수 필드를 두거나 공통 필수 필드에 유형별로 서로 다른 리터럴 값을 지정하세요.

```ts
type Source = { string: string } | { blob: Blob } | { asset: AssetURL } | { path: PathURL }
type Result = { kind: "ok", size: number } | { kind: "error", message: string }
interface Inspector {
  inspect(input: Source): Promise<Result>
}
```

플러그인과 Code Mode는 동일한 계약을 사용합니다. 필수 필드가 누락되거나 여러 유형의 필드가 섞이거나 추가 필드가 있으면 거부됩니다. URL은 리소스 유형만 나타내며 접근 권한을 부여하지 않습니다. 바이너리 데이터는 Blob, Uint8Array 또는 ArrayBuffer로 직접 전달하세요.

## 정적 구독

수신 플러그인의 `actions.subscriptions`에서 필드 URL을 해당 패키지에 선언된 Action에 연결합니다. 필드 URL과 계약은 문서 Library의 `hooks/<fieldName>`에서 찾으며 이 예의 필드 키는 `hooks/ready`입니다. 예제의 `receive(input: {line: string}): Promise<void>`는 수신자의 `archive` 서비스에 속합니다. 이 서비스에도 자체 Skill, 접근 규칙, 문서가 필요합니다. 기본형 값과 배열은 `{value: T}`로 Action에 전달합니다.

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"service":{ "type": "action", "href": "minirp://actions/example.reader/archive" },"method":"receive"}
}]
```

런타임은 플러그인별 전달 큐, 제한 시간, 예외를 관리합니다. 정적 Hook 알림을 발행하기 전에 전달 대상인 모든 리스너의 큐 공간을 예약합니다. 어느 큐든 가득 차면 발행은 효과를 내기 전에 실패하므로 호출자가 재시도할 수 있으며, 알림이 수락된 뒤 정적 구독을 건너뛰는 일은 더 이상 없습니다. 구독을 추가해도 발행자의 RPC 권한이나 추가 Asset 권한은 생기지 않습니다.

호스트 수명 주기 이벤트도 `actions.subscriptions`로 수신 패키지의 `Promise<void>` 반환 Action에 연결합니다. 예를 들어 `minirp://hooks/minirp.app/chat-loaded`를 `observe(input: {name: string})`에 연결합니다. 호스트는 현재 프리셋 범위와 권한으로 접근 가능한 필드를 정하고, 처리 메서드의 매개변수에 따라 전달합니다. 기존 매니페스트의 `hooks` 바인딩은 로컬 콜백에 계속 쓸 수 있습니다. 한 이벤트에 두 바인딩이 모두 있으면 타입이 지정된 구독을 우선합니다.

## 필요한 문서 읽기

문서 Library는 네 저장소를 씁니다. `documentation/root`에는 비어 있지 않은 안내를, `actions/<actionName>`에는 Action 계약을, `hooks/<fieldName>`에는 `event:` 접두사가 없는 Hook 계약을, `properties/<propertyName>`에는 로컬 읽기 전용 속성을 둡니다. 작성자는 `description`, 선택적 `usage`, 문자열 배열 `examples`를 제공하며 게시 시 패키저가 컴파일된 TypeScript 서비스에서 계약 필드를 채웁니다. 누락, 추가, 개명 또는 불일치 레코드는 거부됩니다. 버전 3은 이전 `methods` 저장소를 읽지 않습니다.

```ts
await using doc = await api.Library.read(skill.documentation)
return await doc.get("actions", "report")
```

Library 범위는 `await using`으로 관리합니다. 읽기는 `api.Library.read(url)`, 편집은 `api.Library.transform(url)`을 사용합니다. 범위를 벗어나면 `await using`이 자동으로 `finish()`를 호출하여 성공한 편집을 확정합니다. Library 작업 실패 시 트랜잭션을 롤백합니다. URL은 `api.Storage.getLibrary(kind, scope)` 또는 문서 참조에서 얻습니다. 호스트는 사용할 때마다 권한을 다시 확인합니다.

[기본 제공 Skill 목록](host-skills.md), [파일과 Library](library.md), [패키징과 서명 확인](packaging.md)을 참고하세요.

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · **한국어** · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
