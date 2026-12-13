# 플러그인과 Skill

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
    "name": "reports",
    "description": "보고서를 저장하고 갱신합니다.",
    "important": "보고서에 인증 정보를 쓰지 마세요.",
    "documentation": "minirp://assets/example.reports/guide",
    "access": { "plugins": ["same-signer"] },
    "service": "minirp://actions/example.reports/reports"
  }]
}
```

공개 서비스는 각각 하나의 Skill에 속합니다. 이벤트만 내보내는 서비스는 인터페이스에 읽기 전용 이벤트 필드만 선언하면 됩니다. 서비스 접근 규칙은 Skill의 `access`에 지정합니다. 문서 Library는 공개되므로 비공개 정보는 넣지 마세요.

## 이전 버전에서 이전하기

이전의 `skills[].exports`, `skills[].tools`, `agents`, `instructions` 필드를 사용하면 게시할 수 없습니다. 업무 동작을 TypeScript 서비스 메서드로 옮기고, 역할은 `access.agents`에, 절차와 매개변수 설명은 문서 Library에 넣습니다. `skills["room-status-status"].report({line:"인수인계 완료"})`처럼 메서드를 이름으로 직접 호출합니다. 메서드 이름은 현재 Skill 안에서 해석됩니다.

설치된 서명 패키지를 업데이트할 때는 기존의 짧은 ID, 패키지 이름, 서명 인증서를 유지합니다. 이전 패키지는 업데이트할 때까지 비활성 상태로 남습니다. 업데이트 뒤 `storage.plugin(scope)`으로 이전 `db` API를 사용한 범위에 처음 접근하면 해당 범위의 데이터를 이전합니다. `containerFS`로 `data.library`를 열고 `library`의 `entries` 저장소를 기존 키로 읽거나 갱신합니다. 이전한 레코드에는 `content`, `revision`, `updatedAt`이 포함됩니다. 호스트는 이전 결과를 검증하고 전환하며, 롤백에 대비해 이전 데이터베이스를 보존합니다. `session`, `chat`, `room`, `preset`은 현재 호출 컨텍스트에서 결정됩니다. 기존 `state.library`도 별도로 열 수 있습니다.

권한이 부여된 리소스를 반환하려면 AssetURL 또는 AssetURL 배열을 반환하는 메서드 이름을 `assetResults`에 적습니다. 호스트는 실제로 반환된 리소스를 검증하며, 입력된 리소스는 현재 호출에서만 엽니다. 플러그인 저장소에서 아직 열린 파일을 반환하려면 핸들에 `read`와 `ownership` 권한이 모두 있어야 합니다. 호스트는 호출이 끝나기 전에 파일 내용을 읽기 전용 스냅샷에 복사합니다. 현재 Agent는 7일 동안 이 스냅샷을 읽을 수 있습니다. Media나 Network에서 생성한 임시 출력도 같은 방식으로 반환할 수 있습니다. 작업 컨테이너와 호스트가 관리하는 파일은 이렇게 재위임할 수 없습니다.

카드를 표시할 때는 `display`에서 메서드 이름을 키로 사용해 번역 제목과 읽기 전용 카드를 참조하는 `presentation`을 설정합니다. `assetResults`와 `display`에서 참조하는 메서드는 서비스 계약에 정의되어 있어야 합니다. 기존 `stateEntries`와 `cards`는 계속해서 상태 투영과 카드의 범위를 제한합니다.

## 접근할 주체 지정하기

- `access.plugins`는 `"same-signer"`, 특정 `{packageName, signer}`, 명시적인 `"*"`를 지원합니다. 서명 지문은 64자리 16진수 SHA-256 값입니다.
- `access.agents`에 Agent 역할을 나열합니다. 이 필드가 없으면 Agent에 Skill이 보이지 않습니다. 역할이 일치하고 Skill을 활성화한 Agent만 사용할 수 있습니다.
- 두 그룹을 함께 지정할 수 있습니다. 런타임은 서명, 설치 상태, 프리셋 범위도 확인합니다. AssetURL을 전달할 때도 해당 Asset의 접근 규칙을 충족해야 합니다.

## 플러그인에서 Skill 찾고 사용하기

서비스는 Action을 Promise를 반환하는 메서드로, 스트림을 읽기 전용 필드로 선언합니다. SDK의 `AsyncIterable`을 명시적으로 가져옵니다. 이 인터페이스에는 `current()`와 `next()`만 있습니다. SDK의 Flow 어댑터는 표준 비동기 반복 프로토콜을 구현합니다.

```ts
import type { AsyncIterable } from "@minirp/plugin-sdk"

interface Reports {
    /** 보고서를 저장하고 저장된 값을 반환합니다. */
    report(input: { line: string }): Promise<{ line: string }>
    /** 저장한 뒤 가장 최근 보고서를 발행합니다. */
    readonly ready: AsyncIterable<{ line: string }>
}
```

발행 플러그인은 `globalThis.services.reports`에 `report`를 구현합니다. 발행자는 자신의 서비스 URL에서 쓰기 전용 `StateSource<T>`를 가져옵니다. 각 필드에서 호출할 수 있는 메서드는 `emit`뿐입니다. 호스트가 상태를 받으면 소비자를 기다리지 않고 Promise를 완료합니다.

```ts
const service = "minirp://actions/example.reports/reports"
const output = api.hooks.source<Reports>(service)
await output.ready.emit({ line: "인수인계 완료" })
```

소비 플러그인은 `api.actions.stub<Reports>(service)` 또는 `await api.skills.open<Reports>(skill.url)`로 같은 Stub을 가져옵니다. Action 결과와 오류에는 `async`와 `await`를 사용합니다.

```ts
const reports = api.actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "인수인계 완료" })
const after = await update
```

`current()`는 현재 값을 읽으며, 첫 발행 전에는 `undefined`를 반환합니다. `next()`는 호출 뒤 발행되는 새 값을 기다립니다. 상태는 프리셋, 플러그인 설치 인스턴스, 필드별로 분리해 메모리에만 둡니다. 다시 로드하거나 재시작하면 지워지므로 계속 보관할 상태는 Library에 씁니다.

## 스트림 소비 방식 선택하기

```ts
for await (const report of api.hooks.stateFlow(reports.ready)) {
    if (report.line === "인수인계 완료") break
}
```

- `stateFlow(field)`에는 `current()`가 있습니다. 첫 반복에서 기존 상태를 읽고, 이후 같은 값은 합칩니다. 느린 소비자에게는 최신 상태만 전달됩니다.
- `sharedFlow(field)`는 처음으로 다음 항목을 요청할 때부터 새 값을 받습니다. 중복은 유지하며 현재 상태를 다시 보내지 않습니다. 반복자마다 64개 값을 별도로 버퍼링하고, 버퍼가 가득 차면 가장 오래된 값을 버립니다.
- `break` 또는 반복자의 `return()`으로 소비를 끝냅니다. 플러그인 호출 또는 한 번의 `exec`가 끝나면 호스트가 남은 읽기를 해제합니다. 핫 스트림은 자체적으로 끝나지 않습니다.

Agent도 Skill을 활성화한 후 같은 Stub과 필드를 사용합니다. Code Mode에서는 `hooks.stateFlow`와 `hooks.sharedFlow`를 사용합니다. 턴을 넘어 알림을 받으려면 communications Skill에서 명시적으로 구독하고 해제합니다. 알림 기록과 현재 상태는 별도로 관리합니다.

```ts
const info = await inspect_skill("example-reports")
const reports = actions.stub(info.service)
await hooks.watch(reports.ready)
// 구독을 해제하려면 다음을 호출 await hooks.unwatch(reports.ready)
```

## 정적 구독

수신 플러그인의 `actions.subscriptions`에서 필드 URL을 해당 패키지에 선언된 Action에 연결합니다. 서비스 이름과 필드 URL은 문서 Library의 `methods` 저장소에서 찾으며 이 예에서 필드 키는 `event:ready`입니다. 예제의 `receive(input: {line: string}): Promise<void>`는 수신자의 `archive` 서비스에 속합니다. 이 서비스에도 자체 Skill, 접근 규칙, 문서가 필요합니다. 기본형 값과 배열은 `{value: T}`로 Action에 전달합니다.

```json
{
  "minirp://hooks/example.reports/ready": {
    "service": "minirp://actions/example.reader/archive",
    "method": "receive"
  }
}
```

런타임은 플러그인별 전달 큐, 제한 시간, 예외를 관리합니다. 큐가 가득 차면 해당 정적 전달을 건너뜁니다. 구독을 추가해도 발행자의 RPC 권한이나 추가 Asset 권한은 생기지 않습니다.

호스트 수명 주기 이벤트도 `actions.subscriptions`로 수신 패키지의 `Promise<void>` 반환 Action에 연결합니다. 예를 들어 `minirp://hooks/minirp.app/chat-loaded`를 `observe(input: {name: string})`에 연결합니다. 호스트는 현재 프리셋 범위와 권한으로 접근 가능한 필드를 정하고, 처리 메서드의 매개변수에 따라 전달합니다. 기존 매니페스트의 `hooks` 바인딩은 로컬 콜백에 계속 쓸 수 있습니다. 한 이벤트에 두 바인딩이 모두 있으면 타입이 지정된 구독을 우선합니다.

## 필요한 문서 읽기

문서 Library는 `documentation` 저장소의 `root` 레코드에 비어 있지 않은 설명을 넣어야 합니다. 예를 들어 `{"body":"갱신 후 ready 이벤트로 구독자에게 알립니다."}`를 적습니다. 사용법, 제약, 예제도 이 Library에 둡니다. 게시 시 호스트는 TypeScript 인터페이스, JSDoc, Hook 참조를 서명 사본의 `methods` 저장소에 쓰고 작성자가 만든 다른 저장소는 보존합니다. `methods`는 컴파일러 용도로 둡니다. RPC는 메서드 이름으로, Hook은 `event:ready` 같은 키로 조회합니다.

```ts
const doc = await api.library.open(skill.documentation)
try {
    return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("report"))
} finally {
    await doc.close()
}
```

Agent는 먼저 `activate_skill`을 호출한 다음 다음 `exec`에서 `await inspect_skill(id)`로 문서 URL을 가져옵니다. 필요한 레코드는 `skills.library.transaction`으로 읽습니다. 모델 도구는 skill-management와 codemode라는 두 메타 Skill만 제공합니다.

[기본 제공 Skill 목록](host-skills.md), [파일과 Library](library.md), [패키징과 서명 확인](packaging.md)을 참고하세요.

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · **한국어** · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
