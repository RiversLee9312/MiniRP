<a id="topic-1"></a>

# 런타임, 매니페스트 및 이벤트

플러그인 Action과 Code Mode의 Promise는 한 Execution 내에서 완료합니다. 호스트가 `AbortController`를 소유하고 읽기 전용 `api.Harness.signal`로 `AbortSignal`을 제공합니다. C#에서는 `CancellationToken`을 받습니다. 보통 Action은 `Promise<Result>`를 반환합니다. 진행 Action은 `async *`와 Skill의 `AsyncIterable<Progress>` 계약을 사용합니다. 호스트는 요청 시 각 항목을 가져와 검증합니다. 수명 주기는 표준 Hooks의 읽기 전용 `onXxx`, 패키지 내부 콜백은 `{handler}`를 사용합니다.

매니페스트와 API의 구조화 URL은 `{type, href}`를 사용합니다. API가 반환한 객체를 재사용합니다. SDK의 `parseURL(text, type)`로 URL 텍스트를 검증할 수 있습니다. 대화 본문, Markdown 링크, 명령 텍스트는 문자열입니다. 호스트가 리소스 권한을 별도로 확인합니다. 서명된 매니페스트에는 `skillContractVersion: 5`가 기록됩니다.

<!-- doc-languages -->
[简体中文](../../../plugins/runtime.md) · [繁體中文](../../zh-TW/plugins/runtime.md) · [English](../../en/plugins/runtime.md) · [日本語](../../ja/plugins/runtime.md) · **한국어** · [Español](../../es/plugins/runtime.md) · [Français](../../fr/plugins/runtime.md) · [Deutsch](../../de/plugins/runtime.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 수명 주기 및 실행

내장 `base` 플러그인은 MiniRP와 함께 배포되며 앱 설정, 프리셋 생성 안내, 오픈소스 라이선스 페이지를 제공합니다.

- 시작 시 호스트가 설치된 패키지를 로드하고 서명을 검증한 뒤 활성 플러그인에 `app.ready`를 전달합니다. 내장 플러그인은 앱에 포함되며 예약된 ID를 갖습니다. 활성 플러그인은 수동 설치, 업데이트, PresetAgent가 `PluginDev`로 게시한 후 또는 재활성화 시 `plugin.enabled`를 받습니다. 현재 프리셋이 허용 범위에 있으면 그 컨텍스트를 사용하고, 범위가 제한된 플러그인에 일치하는 컨텍스트가 없으면 허용된 프리셋 하나를 사용합니다. 범위가 비면 활성화 이벤트는 실행해도 워크스페이스에는 접근할 수 없습니다. 비활성화, 업데이트, 삭제 시 이전 인스턴스 호출을 취소하고 Asset 핸들을 닫으며 대기 중인 Harness 쓰기를 거부합니다. 커밋한 데이터는 패키지명과 인증서 지문별로 유지합니다. 비활성 상태는 저장되며 서명된 패키지는 내보낼 수 있습니다. 현재 삭제 Hook은 없습니다.
- 로드된 플러그인마다 필요할 때 V8 isolate를 만듭니다. 진입 스크립트는 isolate 초기화마다 한 번 실행해 `globalThis.handlers`를 정의합니다. 같은 isolate에서 전역 캐시와 메모리 상태를 재사용할 수 있으며 업데이트, 삭제, 앱 종료, 예외로 인한 재생성 시에는 사라집니다.
- 플러그인마다 독립된 유한 이벤트 큐가 있습니다. 일반 Hook과 Actions는 큐 순서로 실행합니다. 스킬 도구, 첨부 처리, 동적 리소스는 각각의 호출자가 기다리며 같은 isolate 안에서 일반 Hook과 교차 실행할 수 있습니다. 호출마다 별도의 인수, 환경, 미완료 Promise가 있습니다. V8 실행은 단일 스레드이며 두 호출은 `await` 경계에서 교차합니다.
- V8 단계와 호스트 I/O는 백그라운드에서 실행됩니다. 한 플러그인이 모델, 파일 선택, 네트워크를 기다려도 다른 플러그인은 이벤트를 받습니다. 동적 리소스는 최초 요청 시 실행되며 Asset 핸들은 5분 후 만료됩니다. V8 단계와 JS 정리는 각각 2초 제한입니다. 호스트 I/O 취소 후 해당 호출을 정리합니다. V8 실행 중단, 시간 초과, 정리 실패가 발생하면 해당 isolate를 닫고 다음 호출에 진입 스크립트를 다시 로드합니다. 다른 isolate는 계속 실행합니다. 큐 용량은 128입니다. 정적 Hook 구독은 발행 전에 큐 공간을 예약하며, 가득 차면 조용히 건너뛰지 않고 발행이 실패합니다. 호스트 스트리밍 이벤트는 가득 찼을 때 버려질 수 있고 Actions에는 명시적인 접수 결과가 있습니다.
- JavaScript 기준은 ECMAScript 2022이며 호스트가 WHATWG Streams를 제공합니다. 네이티브 `Uint8Array`, `ArrayBuffer`, `DataView`와 Promise를 사용할 수 있습니다. 내장 V8에서 사용할 수 있는 기능은 이 문서에 따릅니다. HTTP, 파일 선택, 모델, 영구 저장은 각각의 호스트 API를 사용합니다.

<a id="topic-3"></a>

### Web Crypto

진입 스크립트의 동기 초기화를 포함해 전역 `crypto`를 직접 쓸 수 있습니다. 난수 및 암호 연산에 추가 매니페스트 권한은 필요하지 않습니다.

- `crypto.getRandomValues(view)`는 플랫폼의 안전한 난수원으로 정수 TypedArray를 동기적으로 채우고 같은 뷰를 반환합니다. 1회 최대 65,536바이트입니다.
- `crypto.randomUUID()`는 무작위 UUID v4를 동기적으로 반환합니다.
- `crypto.subtle`는 비동기 다이제스트, 키 생성·가져오기·내보내기, 암호화·복호화, 서명·검증, 키 파생, 래핑·언래핑을 제공합니다. 데스크톱은 번들 Node.js, Android는 시스템 WebView의 네이티브 Web Crypto를 사용하며 알고리즘과 실험 기능은 플랫폼에 따라 다릅니다. [Web Crypto 사양](https://www.w3.org/TR/webcrypto/)과 [Node.js 알고리즘 표](https://nodejs.org/dist/latest-v24.x/docs/api/webcrypto.html)를 참고하세요.

`CryptoKey`는 같은 isolate의 후속 호출에서도 사용할 수 있습니다. 내보내기를 허용한 키만 `exportKey`로 내보내 영구 저장할 수 있습니다. 플러그인 삭제, 비활성화 또는 런타임 재생성 시 메모리 키는 isolate와 함께 해제됩니다. TypeScript는 `DOM` 타입 라이브러리로 표준 `Crypto` 및 `CryptoKey` 타입을 얻습니다.

```js
const bytes = Uint8Array.of(97, 98, 99);
const digest = await crypto.subtle.digest("SHA-256", bytes);
const nonce = crypto.getRandomValues(new Uint8Array(12));
```

<a id="topic-4"></a>

## 매니페스트

`manifest.library`는 ZIP 루트에 있는 UTF-8 읽기 전용 파일이며 패키지 서명에 포함됩니다. 전체 예시는 [예제 매니페스트](../../../../examples/stream-assets/plugin/manifest.jsonl)를 참고하세요.

| 필드 | 타입 및 의미 |
| --- | --- |
| `id` | UI, 플러그인 명령, 스킬 도구 접두사에 쓰는 짧은 ID. 소문자로 시작해 소문자, 숫자, 하이픈, 밑줄로 최대 48자입니다. |
| `packageName` | URL과 서명된 식별자에 쓰는 패키지 이름입니다. ASCII 소문자, 숫자, 점을 1~150자 사용하며 처음과 끝은 소문자나 숫자로 정합니다. 예약된 이름은 [공개 이름](foundations.md#공개-이름)을 참고합니다. |
| `name` | 설치 화면에 표시할 이름. 1~120자. |
| `apiVersion` | 호스트 계약 버전. 현재 `2`. |
| `entry` | ZIP 내 UTF-8 진입 경로. `.js`는 최대 2 MiB의 단일 스크립트입니다. `.mjs`는 ES 모듈 진입점으로 패키지의 `.js` 및 `.mjs` 파일 합계는 최대 2 MiB입니다. |
| `permissions` | `harness.read`, `harness.write`, `http`, `model`, `picker`, `secrets`, `workspace.execute` |
| `network` | HTTP 사용 시 `{type:"web", href:"https://example.com/"}`와 같은 정확한 HTTP(S) 출처를 나열합니다. 경로, 와일드카드, 자동 리디렉션은 권한에 포함되지 않습니다. |
| `actions` | `handlers` · `subscriptions: [{source: HookURL, target: {skill: SkillURL, method: string}}]` |
| `hooks` | `{source: HookURL, target: {handler: string}}[]` |
| `roomLoading` | 선택 사항. 군상극 인물 준비 진행도의 상한. |
| `assets` | 리소스 선언 배열. Assets 참조. |
| `skills` | `AssetURL[]` · 각 Skill마다 같은 패키지에 공개 읽기 전용 Library를 하나씩 둡니다. `manifest.skills`에는 해당 AssetURL만 나열합니다. 각 Library에 다음 여섯 테이블을 만듭니다. |
| `stateEntries` | 플러그인이 관리하는 구조화된 상태. 역할별 스킬로 세션 DB에 읽기 전용 항목으로 투영할 수 있습니다. |
| `dependencies` | `string[]` · 실행에 필요한 패키지 이름의 배열입니다. 생략할 수 있습니다. |
| `attachments` | 첨부 유형 선언 배열. |
| `settings` | 설정 노드 배열. |
| `i18n` | 선택 사항. 매니페스트에 선언한 번역 가능한 텍스트를 언어별로 재정의합니다. |

호스트는 `handlers[exportName](event, api)`로 로컬 콜백을 호출합니다. 콜백은 Promise를 반환할 수 있습니다. 로컬 등록에는 첨부 파일 및 동적 Asset 핸들러가 포함됩니다. 정적 구독은 수신 패키지의 Skill이 내보내는 타입 지정 Action을 호출합니다.

이전 형식의 `actions.handlers`는 `show-count` 같은 ID를 `globalThis.handlers`의 JavaScript 이름(예: `showCount`)과 연결합니다. 이름은 ASCII 영숫자, `_`, `$`로 최대 64자입니다. 두 번째 인수로 `api`를 받습니다. 타입 지정 Skill과 Hook 필드는 [플러그인과 Skill](foundations.md)을 참고하세요.

모듈은 isolate마다 패키지 내부 경로로 로드하며 파일당 한 번만 평가합니다. 진입점이 `globalThis.handlers`에 콜백을 등록합니다. 정적 `import`와 `export`를 사용하고 `./` 또는 `../`로 같은 서명 패키지 내 `.js` 또는 `.mjs` 파일을 참조합니다. 확장자와 대소문자를 유지하세요. 외부 의존성은 로컬에서 출력물에 번들링할 수 있습니다. 모듈 최상위는 동기 초기화용이며 비동기 호스트 API는 콜백에서 호출합니다. [여러 파일로 구성된 JavaScript](getting-started.md#topic-4)를 참고하세요.

`api.environment`는 호출 시점의 읽기 전용 스냅샷이며 `locale`, `session`, `room`, `chat`, `preset`, `agent` 및 군상극 인물 `participant`가 포함될 수 있습니다. 컨텍스트가 없으면 필드가 `null` 이거나 생략됩니다. 예를 들어 `app.ready`는 세션이 없습니다. 일반 대화에서 Chat과 Room은 UUID를 공유합니다. 군상극의 Env와 인물별 Chat/Search 세션은 Room에 속하고 이벤트의 `chat`는 상호작용이 일어난 Chat입니다. Preset 세션은 프리셋별로 공유하고 Fetch와 임시 에이전트는 작업별로 세션을 생성합니다. [데이터베이스와 상태](state.md)를 참고하세요.

플러그인 관리에서 프리셋 범위를 설정합니다. 서드파티 플러그인은 기본적으로 모든 프리셋에 적용되며 선택한 프리셋만 허용하거나 제외할 수 있습니다. 선택한 프리셋만 허용하면 프리셋 컨텍스트가 없는 이벤트도 건너뜁니다. 제외 모드에서는 컨텍스트가 없는 이벤트를 받습니다. 내장 플러그인은 항상 전역입니다. 설정은 호스트가 저장하며 서명 패키지와 그 `manifest.library`는 읽기 전용입니다.

범위는 이벤트, 스킬, 첨부, 설정 및 URL로 호출하는 Hook과 Asset에 적용됩니다. Harness API에서 프리셋을 지정하면 대상 프리셋도 확인합니다. `api.Storage.getLibraryAssetURL("sessions", {view: "presets"})`는 범위에 맞춰 페이징합니다. 프리셋을 삭제해도 범위가 자동으로 넓어지지 않습니다.

<a id="topic-5"></a>

### 군상극 준비 진행도

서명 매니페스트에 다음 설정을 작성합니다. 키는 프리셋의 인물 ID이며 값은 0부터 시작하는 해당 인물의 정수 진행도 상한입니다.

```json
{
  "roomLoading": {
    "progress": { "ada": 7, "bryn": 10 }
  }
}
```

호스트는 군상극 방을 열 때 현재 프리셋에 적용되는 활성 플러그인의 매니페스트를 읽습니다. 방에 있는 인물만 포함하고 여러 플러그인에 선언된 동일 인물의 상한을 더합니다. 인물은 `api.RoomLoading.roomProgress({progress})`로 이번 턴 자신의 진행도만 보고하며 값은 그대로이거나 증가해야 합니다. 최댓값을 보고하면 준비가 끝납니다. 최댓값을 선언하지 않은 인물은 `api.RoomLoading.roomProgress({percent})`로 최대 100까지 보고합니다. 진행 상황을 언제 보고할지는 각 인물이 결정합니다. 프리셋에 도입 지침이 있으면 도입을 끝낸 뒤 최댓값을 보고합니다. 방 진행도는 보고값의 합을 인물별 최댓값의 합으로 나눈 값입니다. 예제에서 Ada가 3, Bryn이 5를 보고하면 방 진행도는 `(3 + 5) / 17`입니다.

유효한 선언이 있어도 선언되지 않은 인물은 준비 완료를 확인합니다. 모든 인물의 준비와 도입이 끝나면 방이 열립니다. 일치하는 선언이 없으면 인물과 도입을 각각 같은 비중으로 계산합니다.

<a id="topic-6"></a>

## 현지화

매니페스트에 원문을 남기고 번역을 `i18n.locales`에 둡니다. 각 항목은 대소문자를 구분하는 RFC 6901 JSON Pointer를 사용하며 배열은 0부터 시작합니다. 경로 구간의 슬래시는 `~1`, 물결표는 `~0`로 표기합니다. 아래는 [방 당번 상태 예제](../../../../examples/room-status/plugin/manifest.jsonl)의 일부입니다.

```json
{
  "i18n": {
    "defaultLocale": "en",
    "locales": {
      "zh-Hans": {
        "/name": "房间值班状态",
        "/settings/0/title": "房间值班状态",
        "/settings/0/items/0/markdown": "记录每个房间最近一次核实的值班状态。",
        "/cards/0/title": "值班状态"
      }
    }
  }
}
```

포인터는 기존 문자열 필드만 가리킬 수 있습니다. `i18n.locales`에는 비어 있지 않은 사전이 하나 이상 필요합니다. 번역은 공백 외의 문자를 포함하고 대상 필드의 길이 제한을 따라야 합니다. 다음 필드를 지원합니다.

- 최상위 `name` 및 `description`.
- 첨부 유형의 `name` 및 `description`, 카드의 `title`와 `labels` 내 문구, 상태 항목의 `description`.
- 모든 깊이의 설정 노드에 있는 `title`, `description`, 인라인 `markdown` 및 선택지의 `title`.
- 스킬의 `title`, `description`, `instructions`, 도구의 `title`, `description` 및 도구 인수 JSON Schema의 각 하위 스키마에 있는 `title`, `description`, `markdownDescription`. 예를 들어 `/skills/0/display/report/title`는 첫 도구의 표시 이름을 번역합니다.

식별자, 권한, URL, 선택값, 스키마 제약, 프로그램, 독립 Asset 내용은 매니페스트 원래 값을 사용합니다. [OpenUI 카드](state.md#topic-4)에서는 `$title`와 `$labels`를 참조하거나 카드 데이터에 런타임 번역을 기록합니다.

언어 태그는 BCP 47(최대 128자)이며 대소문자를 구분하지 않습니다. 각 필드에서 요청한 전체 태그와 상위 태그, MiniRP UI 언어 별칭, `defaultLocale` 및 그 상위 태그, 원문 순으로 시도합니다. 예를 들어 `zh-TW`, `zh-HK`, `zh-MO`는 `zh-Hant`로, `zh-CN`와 `zh`는 `zh-Hans`로, `pt-PT`와 `pt`는 `pt-BR`로 대체할 수 있습니다. 중국어 태그에 간체·번체 문자 체계를 지정했으면 이를 우선합니다. 확장된 `en-US-u-ca-gregory`는 `en-US-u-ca`, `en-US`, `en` 순서로 시도합니다. 요청 언어가 없거나 유효하지 않으면 기본 언어부터 시작합니다. 이전 `titles` 매핑이 남아 있다면 새 사전에서 찾은 설정 제목을 우선하고 기존 방식으로 `titles` 및 원제목을 찾습니다. UI 언어를 바꾸면 서명 매니페스트는 그대로 두고 문구를 다시 결정합니다.

<a id="topic-7"></a>

### 핸들러 안에서 텍스트 번역

콜백마다 `api.environment.locale`에서 언어를 읽습니다. 설정과 Action은 호스트 UI 언어를 사용하며 에이전트 호출은 이번 턴의 언어, 최근 저장된 세션 또는 UI 언어, 영어 순으로 선택합니다. 시작 이벤트와 구버전 호스트는 언어가 비거나 없을 수 있습니다. 사전은 isolate에서 재사용하되 문구가 필요할 때마다 번역합니다.

JavaScript SDK의 `defineI18n`는 런타임 알림, 오류, 카드 문구에 사용합니다. SDK를 앱 코드와 함께 번들링한 뒤 호출하세요. `getLocale(api, fallback?)`는 현재 콜백 언어를 읽고 없거나 유효하지 않으면 전달한 언어, 그것도 없으면 영어를 사용합니다. 매니페스트 생성 시 `localePointer("cards", 0, "labels", "status")`로 번역 경로를 만들고 문자를 이스케이프할 수 있습니다.

```js
import { defineI18n, getLocale } from "@minirp/plugin-sdk";

const t = defineI18n({
    defaultLocale: "en",
    locales: {
        en: { progress: "{1} of {2} rooms checked" },
        "zh-Hans": { progress: "共 {2} 个房间，已检查 {1} 个" },
    },
});

globalThis.handlers = {
    async report(event, api) {
        return { message: t(getLocale(api), "progress", 2, 5) };
    },
};
```

런타임도 같은 언어 순서로 키마다 검색합니다. 없거나 공백뿐인 번역은 건너뛰고 마지막에는 선택적 `source` 사전의 원문 또는 키를 사용합니다. 비거나 공백뿐인 키는 빈 문자열을 반환합니다. 번호 자리표시자는 `{1}`부터 시작하며 순서 변경과 반복을 허용합니다. 인수가 없거나 `null` 또는 `undefined`이면 자리표시자가 남습니다. 숫자와 불리언은 문자열로 넣으며 삽입 텍스트는 그대로 유지합니다. HTML, Markdown 또는 OpenUI 코드에 넣을 때는 해당 형식에 맞게 이스케이프하세요.

<a id="topic-8"></a>

## 호스트 이벤트

호스트 이벤트는 모두 `name`를 포함합니다. 채팅, 도구 등의 상세 페이로드는 `harness.read` 권한이 필요합니다. 권한이 없어도 이름과 환경을 받습니다. 예약된 권한과 이벤트는 내장 확장에 사용합니다.

| 이름 | 발생 시점 및 주요 페이로드 |
| --- | --- |
| `onAppReady` | 플러그인 로드 완료. 채팅 컨텍스트 없음. |
| `onPluginEnabled` | 활성 패키지 설치·업데이트 성공 또는 사용자가 다시 활성화. |
| `onPluginCommand` | Android 또는 데스크톱 WebUI의 플러그인 상세 화면에서 사용자가 ‘실행’을 선택합니다. |
| `onChatLoaded` | 일반 채팅 또는 군상극 Room의 Chat을 열었을 때. 군상극은 `room`, `chat`, `preset` 제공. |
| `onRoomLoaded` | 군상극 Room 준비 완료 후 장면에 입장 가능. `room`, `preset`, `chats`, `config` 제공. |
| `onChatChanged` | 홈 열기 또는 프리셋 전환. `preset`, `config`. |
| `onChatTitle` | 제목 생성 또는 갱신. `id`, `name`. |
| `onRoomTitle` | 군상극 Room 제목 생성 또는 갱신. `id`, `preset`, `name`. |
| `onLibraryChanged` | 세션 또는 프리셋 목록 변경. `preset`가 포함될 수 있습니다. |
| `onPresetChanged` | 현재 프리셋 설정 변경. `config`. |
| `onPresetCreated` | 프리셋 생성 후. 환경에 새 ID가 포함되며 `harness.read` 권한이 있으면 `preset` 및 `title`도 읽을 수 있습니다. |
| `onMessageUser` | 사용자 메시지 기록. `agent`, `block`, `text`. 체크포인트나 첨부가 포함될 수 있습니다. |
| `onMessageSystem` | 시스템 메시지 기록. `agent`, `block`, `text`. |
| `onMessageCompleted` | 에이전트 답변 완료. `agent`, `text`. |
| `onTurnStarted` | 모델 요청 시작. `agent`, `block`. |
| `onTurnDelta` | 스트리밍 본문 증분. `block`, `text`. |
| `onTurnFinished` | 모델 요청 종료. `agent`, `block`, `interrupted`. |
| `onTurnCancelled` | 워크스페이스 작업 취소. `request`가 포함될 수 있습니다. |
| `onToolStarted` | 도구 실행 시작. `agent`, `block`, `name` (이벤트명이 원래 필드를 덮어씀), `arguments`. |
| `onToolFinished` | 도구 종료. `agent`, `block`, `text`. |
| `onContextCompacted` | 에이전트 기록 압축 완료. |
| `onWorldChanged` | Room 세계 상태 저장. `calendar`는 `{mode,date}`입니다. Harness 날짜 쓰기로 발생하면 `request`는 큐 접수 결과에 대응합니다. |
| `onSkillActivated` | 모델이 `activateSkill`로 처음 Skill을 명시적으로 활성화합니다. `harness.read` 권한이 있으면 페이로드에 `agent`와 SkillURL 타입의 `skill`이 포함됩니다. |
| `onSettingsChanged` | 자기 패키지 설정 저장. `key`, `value`. |

모델 턴과 도구의 수명 주기 및 Skill 활성화는 표준 `Hooks`를 통해 게시합니다. 기본 활성화와 세션에서 복원한 활성화는 `onSkillActivated`를 다시 발생시키지 않습니다. 카드 때문에 이미 기본 활성화된 OpenUI에서도 스트리밍 모드를 처음 명시적으로 활성화하면 이 Hook이 발생합니다.

첨부 처리와 동적 리소스는 각각 패키지 내부 콜백 선언을 통해 전달되며 이벤트 이름은 `attachment.process`와 `asset.requested`입니다.

감시 가능한 Asset의 `asset.changed`는 Actions 구독 경로로 전달합니다. [Asset 변경 구독](actions-assets.md#topic-5)을 참고하세요.
