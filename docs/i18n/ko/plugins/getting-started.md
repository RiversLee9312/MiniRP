<a id="topic-1"></a>

# 플러그인 개발 시작하기

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · **한국어** · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## PluginAgent가 처음으로 초안을 맡을 때

‘인물이 당번 상태를 보고하게 해 달라’는 의뢰를 예로 들어 보겠습니다. ‘인계 완료’라고 입력하면 카드에도 그렇게 표시되는 등 눈으로 확인할 결과를 정합니다. 이 작업을 중심으로 문서를 찾아보고 소스를 수정한 뒤 테스트합니다. 필드나 동작이 불확실하면 원문의 해당 부분을 읽고 입력 하나로 확인하세요.

1. **계약 확인.** `activate_skill({"name":"library"})`를 호출하면 다음 모델 요청부터 `read_manual`를 사용할 수 있습니다. 예를 들어 `{"topic":"schema","query":"stateEntries","length":1000}`로 매니페스트 필드를, `{"topic":"state","query":"state.set","length":1000}`로 상태 갱신을 확인합니다. 반환된 `next_offset`를 다음 `offset`로 전달할 수 있습니다. 이어 읽을 때는 `topic`를 유지하고 `query`를 생략합니다. `found:false`이면 해당 문자열을 찾지 못한 것이므로 다른 필드명이나 주제로 검색하세요.
2. **배정된 소스 열기.** `plugin-dev`를 활성화하고 `plugin_file_list({})`를 호출합니다. 새 초안에는 `manifest.json`와 `index.js`가 이미 있고 결과에 각 패키지 경로에 해당하는 Asset URL이 나옵니다. `assets`를 활성화하고 `grep`에 받은 그대로의 `url`, `pattern:"^"` 및 작은 `limit`를 전달해 읽습니다. `text_edit`로 읽은 `old_string`와 대조하여 `new_string`로 교체합니다. 호스트가 지정한 `id`, `packageName`, `presetId`를 보존하세요. 디버깅 및 배포 때마다 연결된 Asset의 최신 내용을 읽습니다.
3. **Action 하나 실행하기.** Action은 URL로 식별하는 플러그인 핸들러입니다. 아래는 당번 예제의 매니페스트 필드 두 개입니다. 초안의 `manifest.json`에 병합하고 기존 식별 정보와 진입점은 유지합니다. 예제의 `<packageName>`를 자신의 패키지 이름으로 바꾸세요. `agents`는 ChatAgent가 이 스킬을 활성화할 수 있음을 지정하고 `parameters`는 도구에 전달할 인수를 설명합니다.

   ```json
   {
     "actions": { "handlers": { "report": "report" } },
     "skills": [{
       "name": "duty",
       "description": "报告值班状态",
       "agents": ["chat"],
       "tools": [{
         "name": "report",
         "description": "提交一条值班状态",
         "parameters": {
           "type": "object",
           "properties": { "line": { "type": "string" } },
           "required": ["line"]
         },
         "handler": "minirp://hooks/<packageName>/report"
       }]
     }]
   }
   ```

   새 초안의 `index.js`에 있는 `globalThis.handlers = {};` 뒤에 핸들러를 추가합니다.

   ```js
   globalThis.handlers.report = function (event) {
       const line = String(event.arguments?.line ?? "").trim();
       if (!line) throw new Error("请填写值班状态");
       return { line };
   };
   ```

   `plugin-dev`를 활성화하고 `plugin_debug`를 호출합니다. 아래 URL의 `<packageName>`를 방금 읽은 패키지 이름으로 바꾸세요. `report`는 매니페스트의 매핑 키입니다.

   ```json
   {
     "handler": "minirp://hooks/<packageName>/report",
     "event": { "arguments": { "line": " 已交班 " } }
   }
   ```

   기대 결과는 `{"ok":true,"result":{"line":"已交班"}}`입니다. 공백 한 칸으로 바꾸면 ‘请填写值班状态’(당번 상태를 입력하세요)가 나와야 합니다. 실제 반환값이나 오류에 맞춰 고친 뒤 같은 입력으로 다시 실행하세요. `{}`만 전달하면 스크립트를 로드하기만 합니다. 실제 채팅의 도구 호출 계약은 `topic:"api", query:"skill.tool"`로 확인합니다.
4. **실제 기능 연결.** 이제 상태를 저장하고 카드를 표시합니다. `topic:"automation", query:"声明状态和卡片"`로 선언과 렌더링 예제를 확인합니다. 카드는 `plugin_card_catalog`로 컴포넌트를 찾은 뒤 Android의 `plugin_card_preview`에 카드 `id`와 테스트용 `handler` 및 `event`를 전달합니다. 쓴 값이 화면 텍스트에 나오는지 확인하세요. 상호작용이 있으면 반환된 컨트롤 이름으로 한 단계를 재생하고 인수와 결과를 확인합니다. [초안에서 카드 디버깅](automation.md#topic-4)을 참고하세요.
5. **배포 후 재검증.** 배포 요청이 있다면 `plugin_publish`에 방금 통과한 `handler`, `event` 및 `expected_result_json: "{\"line\":\"已交班\"}"`를 전달합니다. 호스트가 같은 입력으로 서명 초안과 설치 버전을 검사합니다. 반환된 `verification`, 활성화 여부, 범위를 확인하고 실제 진입점에서 검증합니다. PresetAgent에게 테스트할 역할 또는 화면, 입력, 기대 결과를 알려 주세요. [배포된 플러그인 검증](packaging.md#topic-6)을 참고하세요.

<a id="topic-3"></a>

### 작업별 내장 문서 찾기

- `development`에는 이 안내와 패키징, 설치, 디버깅 절차가 있습니다. `api` 에서는 메서드명이나 이벤트명으로 권한, 인수, 반환값을 조회합니다. `schema`는 호스트에 포함된 매니페스트 JSON Schema입니다.
- `assets` 에서는 `query:"## Assets"`로 리소스 선언, 권한, 읽기 방법을 바로 확인할 수 있습니다.
- `state`는 상태 범위, 리비전, 카드를 다룹니다. `automation`는 스킬, 이벤트, 상태, 카드로 여러 에이전트를 연결하는 예제와 Android 카드 미리보기 절차를 설명합니다.
- 도구의 구조화된 인수나 결과를 시각적으로 표시할 때는 `topic:"api", query:"工具轨迹展示"`로 읽기 전용 카드 선언과 원본 데이터 대체 표시의 검증 방법을 조회합니다.
- `preset`는 프리셋 내 대화 분담, 검색, 작업 흐름을 설명합니다. 군상극 방만 필요하면 `rooms`를, 에이전트 검색은 `search`를 보세요.

<a id="topic-4"></a>

## 여러 파일로 구성된 JavaScript

`manifest.json`에 `"entry": "index.mjs"`를 설정하고 상대 경로로 패키지의 파일을 가져옵니다. 아래 예제는 `actions.handlers`에 `"report": "report"`를 선언하고 진입점이 같은 이름의 함수를 `globalThis.handlers`에 등록합니다.

`index.mjs`

```javascript
import { formatStatus } from "./lib/status.js";

globalThis.handlers = {
    report(event) {
        return formatStatus(event.arguments?.line);
    },
};
```

`lib/status.js`

```javascript
export function formatStatus(line) {
    return { line: String(line ?? "").trim() };
}
```

PluginAgent는 `create_asset`로 두 소스를 만들고 `text/javascript`를 선택한 뒤 `plugin_file_add`로 각각 `index.mjs`와 `lib/status.js`에 연결합니다. 매니페스트의 진입점을 바꾸고 `plugin_debug`에 `handler: "minirp://hooks/<packageName>/report"`와 `event: {"arguments":{"line":" 已交班 "}}`를 전달해 반환된 `line`가 `已交班` 인지 확인합니다. 이전 초안을 옮길 때는 새 진입점 작동을 확인한 뒤 옛 진입점의 연결을 해제합니다. 배포 후 같은 입력으로 `verification`를 확인하세요.

가져오기 경로는 `import`를 작성한 파일을 기준으로 합니다. `./` 또는 `../`, 정확한 대소문자, `.js` 또는 `.mjs` 확장자를 사용합니다. 모든 모듈을 같은 서명 패키지에 포함하세요. 구버전 MiniRP용은 `.js` 단일 파일 진입점으로 계속 배포합니다.

<a id="topic-5"></a>

## 로컬에서 플러그인 개발

서명 및 패키징에는 [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0)이 필요하며 버전은 저장소의 [global.json](../../../../global.json)을 확인하세요. 순수 JavaScript 플러그인은 편집기와 SDK면 충분합니다. TypeScript나 외부 모듈을 쓰면 [Node.js LTS](https://nodejs.org/)와 원하는 번들러를 추가로 설치합니다. Android는 10 이상이 필요하며 데스크톱 대화형 버전도 같은 V8 API 계약으로 작동합니다.

편집기의 JavaScript 타입 검사를 켜거나 [JavaScript SDK](../../../../sdk/javascript/)를 워크스페이스 의존성에 추가합니다. SDK는 TypeScript 선언, URL 헬퍼, [런타임 현지화 헬퍼](runtime.md#topic-7) 및 매니페스트 Schema를 제공합니다. 배포 패키지에는 매니페스트, 진입점, 패키지 내 모듈과 선언한 리소스를 넣고 TypeScript, npm 설정, 의존성 디렉터리는 밖에 둡니다.

<a id="topic-6"></a>

## 예제로 시작하기

[Stream assets 예제](../../../../examples/stream-assets/plugin/)는 바로 패키징할 수 있는 진입점, 동적 리소스, 이벤트 소스, 구독자, 리소스 기반 설정 페이지를 포함합니다. 진입점이 전역 객체에 함수를 등록하면 호스트가 Actions URL로 선언을 찾아 연결된 내보내기 이름을 호출합니다.

    globalThis.handlers = {
        async run(event, api) {
            const resource = await api.assets.open(api.assets.url("sample"));
            let size = 0;
            for await (const chunk of resource.body) size += chunk.byteLength;
            return { size };
        }
    };

SDK로 정적 타입 검사를 할 때는 소스 상단에 아래 JSDoc을 둘 수 있습니다. 상대 경로는 프로젝트에서 실제 참조하는 SDK 경로로 바꾸세요.

    /** @typedef {import("../../../sdk/javascript/index.js").MiniRPApi} MiniRPApi */
    /** @type {import("../../../sdk/javascript/index.js").Handler} */
    async function run(event, api) {
        return { chat: api.environment.chat ?? null };
    }
    globalThis.handlers = { run };

TypeScript나 npm 의존성을 번들링하려면 ECMAScript 2022와 IIFE 출력을 선택하고 진입점을 `globalThis.handlers`에 할당합니다. 예를 들어 esbuild가 설치된 플러그인 작업 디렉터리에서 아래 명령을 실행합니다.

    npx esbuild src/index.ts --bundle --format=iife --target=es2022 --outfile=plugin/index.js

호스트는 매니페스트에 지정한 JavaScript 진입점만 로드합니다. 호스트 모델, 네트워크, 파일, 영구 저장이 필요하면 [플러그인 API](README.md)의 해당 진입점을 사용하세요.

<a id="topic-7"></a>

## 프리셋에서 플러그인 개발 위임

PresetAgent는 `subagents`의 `subagent_spawn`으로 하위 에이전트를 만듭니다. 필수 `template` 값은 JSON 템플릿의 Asset URL입니다. 플러그인은 공개 JSON Asset을 `agentTemplates`에 선언합니다. 템플릿에는 `role`, `name`, `instructions`가 필요합니다. 플러그인 개발용 템플릿은 `minirp://assets/minirp.base/agent-plugin`입니다.

프리셋의 `agents` 스킬에서 템플릿을 조회하고 편집하거나 지정할 수 있습니다. 플러그인 템플릿을 편집하면 프리셋에 사본이 저장됩니다. 두 에이전트는 `library`의 `read_manual`로 같은 설명서를 읽습니다. 완료 보고서는 상위 에이전트의 Inbox로 전달됩니다.

추가 지시는 `send_message`의 `to`에 하위 에이전트 ID를 지정해서 보냅니다. 채팅에는 `chat_send`로 게시합니다. 두 도구 모두 `attachments`에 승인된 Asset URL 배열을 받아 수신자에게 읽기 권한을 부여합니다.

파일을 추가하려면 `assets`를 활성화하고 `create_asset`로 `text` 형식의 새 내용을 쓰거나 `source_url`로 기존 리소스를 복사합니다. 이어 `plugin_file_add`로 반환된 `url`를 패키지 안의 상대 경로 `path`에 연결합니다. 이 방법으로 임시 리소스를 영구 파일로 복사할 수 있습니다. 한 연결을 해제하려면 `plugin_file_remove`에 `url`와 `path`를 함께 전달합니다. 원본 Asset은 유지됩니다.

같은 프리셋의 PresetAgent와 PluginAgent는 Asset URL을 주고받고 컨테이너의 `/workspace`를 공유합니다. PresetAgent는 받은 초안 Asset을 읽기 전용으로 확인하고 실제 결과에 따라 수정을 요청합니다. 원래 PluginAgent가 연결된 소스를 갱신하고 다시 검사합니다. PluginAgent는 호스트의 `curl` 스킬로 다운로드를 Asset으로 저장하거나 `search` 스킬의 `search` 및 `open_url`를 호출해 앱에 설정된 검색·가져오기 서비스와 로컬 브라우저 대체 경로를 사용할 수 있습니다.

처음 배포할 때는 현재 프리셋만 범위에 포함하고 업데이트 시에는 설정된 범위를 유지합니다. 삭제를 위임한 경우 `plugin_uninstall`가 설치된 플러그인을 제거하며 프로젝트 초안은 계속 편집할 수 있습니다.

## 내장 SDK로 개발하기

앱에서는 `plugin-dev`로 JavaScript 플러그인을 편집하고 디버깅하고 게시합니다. `read_manual`의 `sdk` 주제에서 형식 선언, JavaScript 도우미, 매니페스트 스키마를 찾을 수 있습니다. `plugin_file_add`로 `minirp://assets/minirp.library/sdk-runtime`을 `lib/minirp-sdk.mjs`에 연결하고 `.mjs` 진입점에서 가져옵니다. 컨테이너에서 형식을 검사하려면 `export_asset`으로 SDK 파일을 개발 디렉터리에 복사합니다.
