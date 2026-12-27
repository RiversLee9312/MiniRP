<a id="topic-1"></a>

# 스킬과 설정

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · **한국어** · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

```js
return (await api.Skills.list()).map(({url, active}) => ({url, active}))
```

모델 도구의 `names` 배열에는 `api.Skills.list()`의 URL을 전달합니다. 플러그인 핸들러는 호출에 전달된 `api`를 사용하여 허가된 Skill을 `api.Skills.open(url)`로 직접 엽니다. 두 경우 모두 `api.Skills.inspect(url)`은 접근 가능한 Action과 Hook을 이름별로 반환합니다. Action은 매개변수와 결과를, Hook은 상태 타입과 구독 URL을 설명합니다. Hook을 읽으려면 바인딩된 Stub의 필드에 `current()`, `next()` 또는 Flow 어댑터를 사용합니다. 공유 문서에는 호출자가 읽을 수 있는 멤버가 포함됩니다.

이름이 고유한 직접 속성(예: `api.Ripgrep`)은 `await api.Skills.open("Ripgrep")` 또는 SkillURL로 연 것과 동일한 Stub을 가리킵니다. 서비스가 있는 Skill은 `api.Actions.stub(service)`에서도 같은 Stub을 반환합니다. 짧은 이름이 겹치면 전체 SkillURL을 사용합니다.

리플렉션의 `kind`는 멤버의 호출 형식을 나타냅니다. 일반 RPC Action은 Promise를, 스트리밍 Action은 AsyncIterable을 반환하며, StateFlow 또는 SharedFlow로 선언된 멤버는 각각의 Flow 계약을 따릅니다. 표준 Action도 Flow를 반환할 수 있습니다. 결과 형식에 `format: "action-flow"`와 `resultFlow`가 기록되고 스크립트는 현재 실행에 바인딩된 StateFlow 또는 SharedFlow를 받습니다. 일반 AsyncIterable은 Flow가 아닙니다. 표준 Action은 통일된 Task 계약 `Task<Controller>` 또는 `ValueTask<Controller, State>`도 사용할 수 있으며 모든 작업이 `task.controller.cancel()`을 제공하고 상태가 있는 작업만 `task.watch()`와 `task.readHistory({cursor?,limit?})`를 제공합니다. `kind`는 등록된 개방형 작업 유형입니다. 공개 Outbox 작업은 `api.Outbox.listTasks()`와 `api.Outbox.getTask({id})`뿐입니다. `listTasks()`는 확장 등록 작업을 포함한 전체 `Task[]`를 반환하고 `getTask({id})`는 상태나 기록 배열을 내장하지 않는 같은 호출 가능 Task 참조를 반환합니다. 기록의 `items`와 `SharedFlow`는 같은 State 타입을 노출합니다. 제네릭 State는 `ShellOutput`, `ExecOutput`, `SubagentOutput`입니다. `Workspace.startShell()`은 `ValueTask<ShellController,ShellOutput>`를 반환하며 더 이상 `StateFlow`를 공개하지 않습니다. 기존 `Communications.outboxStatus`/`cancelCall`과 `Subagents`의 `watchRun`/`cancelRun`도 공개되지 않습니다. `Actions.stub`과 같은 로컬 SDK 헬퍼는 동기 멤버입니다. 역할, 활성화 상태, 공급자 또는 권한에 의존하는 기능은 SDK에서 선택 항목입니다. 호출 전에 `Skills.open`, `Skills.inspect` 또는 멤버 존재 여부로 확인하세요.

Harness와 내장 플러그인도 소유 Skill에 공개 Action과 Hook을 등록하고 바인딩합니다. 탐색, 문서, 바인딩, 실행, 구독은 같은 등록된 계약을 따릅니다. 호스트 바로가기는 같은 권한 확인을 거친 바인딩을 사용합니다. [플러그인과 Skill](foundations.md)을 참고하세요.

<a id="skill-description"></a>

기본 활성화된 Skill의 `description`은 첫 모델 요청부터 시스템 프롬프트에 들어갑니다. 표시되지만 활성화되지 않은 Skill은 요약을 제공합니다. 별도의 `activateSkill` 도구로 활성화하면 다음 모델 요청부터 호출할 수 있습니다.

`description`에 Skill을 언제 쓰는지 한 문장으로 적으세요. 보충 설명은 필요한 경우 다음 내용을 짧은 목록으로 정리합니다.

- 첫 Action과 그다음 단계를 담은 주요 호출 흐름.
- 요청 수락과 실제 완료의 차이처럼 오해하기 쉬운 동작.
- 범위, 부수 효과, 권한처럼 사용에 영향을 주는 제약. 반드시 기억할 내용은 `important`에 강조합니다.

`documentation`에 공개 문서 Library의 AssetURL을 지정합니다. 호스트는 활성화된 Skill과 함께 문서 링크를 제공합니다. Action, Hook, 로컬 속성은 `actions/<actionName>`, `hooks/<fieldName>`, `properties/<propertyName>`에 `description`, 선택적 `usage`, `examples`와 함께 작성하고 안내는 `documentation/root`에 둡니다. 구성원 설명은 TypeScript JSDoc에 씁니다. 배포 시 패키저가 TypeScript 서비스에서 계약 필드를 채우고 누락, 추가 또는 불일치 레코드를 거부합니다.

```json
{
  "name": "Reports",
  "description": "Record a shift handoff.\n- Submit it with report.\n- Read ready for the saved status. It starts empty.",
  "important": "Keep credentials out of reports.",
  "access": {"agents":["chat"]},
  "service": { "type": "action", "href": "minirp://actions/example.reports/reports" },
  "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" }
}
```

Agent의 Code Mode에서 `{"names":[{"type":"skill","href":"minirp://skills/example.reports/Reports"}]}`를 인수로 `activateSkill`을 호출합니다. 다음 `exec`에서 필요한 항목을 읽으세요.

```js
const skill = { type: "skill", href: "minirp://skills/example.reports/Reports" }
const {documentation: url} = await api.Skills.inspect(skill)
await using db = await api.Library.read(url)
return await db.get("actions", "report")
```


[TypeScript → Skill](getting-started.md) · [SDK](README.md)

<a id="topic-3"></a>

## 도구 추적 표시

`skills[].display.<method>`에 `presentation`를 추가하면 Android와 WebUI 도구 추적에 읽기 전용 OpenUI 카드를 표시합니다. `arguments`와 `result`는 각각 인수와 결과 카드를 지정하며 한쪽만 설정해도 됩니다. 값은 같은 서명 매니페스트 최상위 `cards`의 `id`이며 일반 답변용과 별도로 선언할 수 있습니다. 추적 표시용 카드는 `state` 필드를 생략합니다.

예를 들어 `report` 도구에서 `"presentation": {"arguments":"report-input", "result":"report-output"}`를 선언하고 같은 매니페스트에 해당 카드를 선언합니다.

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data`는 이번 도구 추적의 인수 또는 결과입니다. JSON을 파싱해 객체, 배열, 숫자, 불리언, 문자열 또는 `null`로 전달합니다. 일반 텍스트를 반환하면 문자열을 받습니다. 예제 인수에는 `line`, 결과에는 `value.line`가 포함됩니다.
- `$tool`는 호스트가 제공하는 전체 도구명(예: `report`)입니다. `$phase`는 `arguments` 또는 `result`입니다.
- `$title`는 현재 언어로 결정한 카드 제목으로 바로 표시할 수 있습니다. `$locale`는 표시 요청의 언어 태그이며 없으면 빈 문자열입니다.
- 카드에 `labels`를 선언하면 `$labels.<key>`로 번역된 필드 제목과 안내를 읽을 수 있습니다. 일반 답변 카드도 같은 [카드 현지화 계약](state.md#topic-4)을 사용합니다.
- 추적용 컴포넌트에는 `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title`, `ToolFacts`가 있습니다. 읽기 전용 페이지에서는 액션을 비활성화하고 CSP로 네트워크, 이미지, Asset 로드와 Worker를 차단합니다. 순수 표현식으로 표시값을 계산할 수 있습니다. 인수와 결과는 카드 데이터로 전달하고 서명한 카드의 OpenUI 프로그램은 고정하세요.
- 모델은 기존 도구 정의와 반환값을 받으며 원본 인수와 결과는 추적에서 복사할 수 있습니다. 표시 선언이 없거나 카드 사용 불가, 렌더링 실패, 도구 오류, 표시 한도 초과 시 호스트는 원래 텍스트나 JSON을 표시합니다.

실제 채팅에서 도구를 호출하고 추적을 펼쳐 인수, 결과, 원본 복사를 따로 확인합니다. 오류나 렌더링 불가 카드를 만들어 원문을 읽고 복사할 수 있는지도 확인하세요. 좁은 창이나 휴대전화에서는 긴 필드를 점검합니다. 전체 매니페스트는 [터미널 상태 예제](../../../../examples/room-status/plugin/manifest.jsonl)를 참고하세요.

`ToolFacts(rows, status, note, more, less)`는 읽기 전용 추적용이며 `{label, value, mono?}` 형식 필드를 최대 18개 제공합니다. 제목과 값은 일반 텍스트이고 `mono`로 값을 고정폭 글꼴로 표시할 수 있습니다. 텍스트를 선택하거나 긴 필드를 따로 펼칠 수 있습니다. `status`와 `note`는 비면 숨기며 `more`와 `less`는 펼치기와 접기 문구입니다. 카드의 `$labels`로 번역을 제공할 수 있습니다.

<a id="topic-4"></a>

## 설정

[`api.Storage.getContainer("plugin")` → `settings.library` → `settings`](state.md) · `settings.changed`

<a id="topic-5"></a>

### Secrets API

플러그인 세부정보에서 자격 증명 ID, 신뢰할 수 있는 HTTPS 리소스 주소와 HTTP 메서드를 설정하세요. secrets, http 및 모든 출처를 선언하세요. 호스트는 패키지와 서명별로 키를 분리합니다. 플러그인은 키를 읽거나 설정하거나 대상을 변경할 수 없습니다. 요청 헤더를 그대로 반환하는 서비스는 피하세요.

```ts
const id = "reports"
const status = await api.Secrets.status({ id })
if (status.authorized) {
  const { status, body } = await api.Secrets.request({ id })
}
```

[OAuth 2.0 Device Authorization Grant](https://www.rfc-editor.org/rfc/rfc8628) · `api.Secrets.authorize({id})` → `{ verificationUri, userCode, interval, expiresIn }` → `await api.Secrets.waitForAuthorization({id})` → `{ authorized: true }` · `api.Secrets.poll({id})` → `{ authorized, interval? }` · [`api.Secrets.refresh({id})`](https://www.rfc-editor.org/rfc/rfc6749#section-6) · [`api.Secrets.revoke({id})`](https://www.rfc-editor.org/rfc/rfc7009)

Base의 검색 및 웹 수집 설정도 같은 저장소에 서비스명을 키 ID로 사용합니다. Windows는 현재 사용자의 DPAPI, Android는 Android Keystore, Linux는 사용자 전용 설정 디렉터리의 키로 암호화합니다.

Android와 데스크톱은 HarnessCore에 내장된 같은 `minirp.base` 설정 선언을 사용합니다. 그룹, 페이지 순서, 수집 옵션, 오픈소스 라이선스가 이 선언에서 제공됩니다. 모델, 제공자, 플랫폼 전용 설정은 선언의 링크로 해당 호스트 편집기를 엽니다.

| 노드 `type` | 필드 및 동작 |
| --- | --- |
| `group` | `items`로 같은 제목 아래의 자식 노드를 선언합니다. |
| `page` | `items`로 독립적으로 열 수 있는 하위 페이지를 선언합니다. |
| `boolean` | `default`는 불리언이며 스위치를 표시합니다. |
| `choice` | `options:[{value,title}]`, 1~20개 항목. `default`로 기본 선택값을 지정할 수 있습니다. |
| `text` | `default`는 문자열이며 `multiline:true`로 여러 줄 입력을 켭니다. 최대 16000자입니다. |
| `link` | `url: {handler:"open-report"}`는 패키지의 `actions.handlers`에 등록한 핸들러를 연결합니다. 클릭하면 클라이언트가 플러그인 ID와 설정 `key`를 보내고 호스트가 권한을 확인한 후 콜백을 호출합니다. |
| `markdown` | `content`에 MIME 타입이 `text/markdown` 인 Asset ID를 지정하거나 `markdown`에 인라인 텍스트를 지정합니다. Android의 페이지 로드 한도는 256 KiB입니다. |
| `openui` | `assetUrl`은 이 패키지에서 선언한 `text/plain` Asset의 AssetURL 객체입니다. 호스트가 정적 또는 동적 리소스를 읽고 목록 안에 OpenUI를 표시합니다. |

서드파티 설정의 콜백 연결은 패키지 내부에 유지되며 클라이언트에는 상호 작용에 필요한 식별자만 전달됩니다. 호스트는 내장 설정 링크를 HookURL로 제공합니다. 패키저는 마이그레이션 중 이전 문자열 `icon`과 `assetUrl` 및 이전 링크를 읽고 새 서명 매니페스트에는 현재 형식으로 기록합니다.

각 노드의 `key`는 패키지 전체에서 고유해야 하며 Markdown 외에는 `title`를 지정합니다. [매니페스트 현지화](runtime.md#topic-6)로 제목, 설명, 인라인 Markdown, 선택지 제목을 번역합니다. 기존 `titles` 언어 매핑도 사용할 수 있습니다. 그룹당 최대 50개 항목, 중첩 최대 5단계입니다. 호스트 내부 설정 바인딩은 내장 플러그인만 쓸 수 있습니다.

Android는 선택 필드 `icon`로 설정 아이콘을 표시합니다(예: `"icon": {"type":"asset", "href":"minirp://assets/example.minichat.roomstatus/settings-icon"}`). URL은 자기 패키지의 `Assets`에 선언한 PNG, JPEG, WebP를 가리키며 비공개 Asset도 허용합니다. 정적 및 동적 Asset은 모두 호스트의 Asset 스트림과 프리셋 범위 검증을 거치며 Android는 최대 256 KiB까지 읽습니다.

OpenUI 설정 항목은 Asset의 프리셋 범위와 가시성을 따릅니다. 호스트는 앱 플랫폼과 버전을 표시하도록 카드에 문자열 상태 `$appPlatform` 및 `$appVersion`를 제공합니다.
