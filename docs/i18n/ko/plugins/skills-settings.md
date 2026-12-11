<a id="topic-1"></a>

# 스킬과 설정

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · **한국어** · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

스킬은 `{name, title?, description, agents, instructions?, tools?, hooks?}`를 선언합니다. 여러 도구를 가질 수도 있고 지침만 제공할 수도 있습니다. 도구는 소속 스킬의 `tools`에 선언합니다. `agents`에는 `chat`, `env`, `preset`, `search`, `fetch`, `temporary`를 포함할 수 있습니다. 내장 base 플러그인은 `plugin` 역할에도 스킬을 제공합니다. 도구 선언은 `{name, title?, description, parameters, handler, returnType?, presentation?}`이며 `parameters`는 최상위가 `type:"object"` 인 JSON Schema, `handler`는 자기 패키지의 Hook URL입니다. 모델에 보이는 도구명은 `plugin_<id>_<name>`이며 최대 64자이고 같은 플러그인 전체에서 고유해야 합니다.

스킬과 도구에는 사용자에게 보이는 `title`를 제공할 수 있습니다. `i18n.locales`에서 `/skills/0/title` 또는 `/skills/0/tools/0/title`로 제목을 번역합니다. 모델 호출, 플러그인 Action, 보관 데이터에서는 고정된 `name`를 계속 사용합니다.

에이전트에는 스킬 설명이 먼저 표시됩니다. `activate_skill`로 활성화한 다음 모델 요청부터 도구를 사용할 수 있습니다. 모델이 도구를 호출하면 호스트가 선언한 Action에 `event.name = "skill.tool"` 및 `skill`, `tool`, `arguments`를 전달합니다. 플러그인이 `actions.invoke`로 같은 URL을 호출하면 핸들러는 `actions.invoke` 이벤트를 받고 일반 Action 권한을 적용합니다. `skills[].hooks`는 `skill.activated`, `turn.started`, `turn.finished`, `tool.started`, `tool.finished`를 바인딩하며 콜백 값은 모두 자기 패키지의 Actions Hook URL입니다.

Code Mode는 기본적으로 활성화됩니다. 기본 시스템 프롬프트에 사용법이 들어 있으며 첫 요청부터 `exec`로 새 V8 격리 환경에서 JavaScript를 실행할 수 있습니다. `activate_skill({names: ["skill-id"]})`을 호출해 여러 스킬의 설명을 불러오고 다음 요청부터 `exec`에서 해당 도구를 사용합니다. `skills[skillId][toolName](args)`와 `inspect_skill(skillId)`는 Promise를 반환합니다. 전체 가이드는 내장 Code Mode 라이브러리에서 읽을 수 있습니다.

`returnType`의 기본값은 `"json"`입니다. `"asset-url"`로 선언하면 핸들러가 Asset URL 문자열 또는 문자열 배열(예: `return [api.assets.url("report"), api.assets.url("cover")]`)을 직접 반환합니다. 호스트는 각 리소스에 대한 플러그인의 접근을 확인하고 호출한 에이전트 세션에 권한을 부여합니다. 읽을 때마다 서명, 가시성, 프리셋 범위를 재검사합니다.

메시지 첨부와 도구가 반환한 리소스는 Asset URL로 에이전트에 전달됩니다. 첨부 URI 형식은 `minirp://assets/minirp.attachments/<id>`입니다. 모델은 `assets`를 활성화하거나 URL을 그대로 다른 도구의 인수에 전달할 수 있습니다. 수신 도구는 `api.assets.open(url)` 또는 `api.assets.read(url)`로 이번 리소스를 읽습니다. 워크스페이스 첨부와 전달된 리소스의 권한은 이번 호출로 제한됩니다. 도구는 `returnType: "asset-url"`를 선언하고 전달받은 URL을 같은 에이전트에 반환할 수 있습니다.

호스트는 세션 능력에 따라 도구를 공개합니다. Asset URL을 반환하는 도구는 읽기 권한이 있는 세션에, 카드 생성 도구는 카드를 표시할 수 있는 Chat, Env, Preset 세션에 공개합니다. 호출 시 설치 상태와 현재 프리셋에서 사용 가능한지도 재검사합니다.

- `view_url_metadata`는 URL의 패키지명, 리소스 ID, 출처, MIME 타입, 알려진 바이트 수, 감시 가능 여부를 조회합니다.
- `watch_asset({url})`는 현재 세션이 읽을 수 있고 `listenable: true`를 선언한 Asset을 구독하며 선언된 이벤트 소스를 반환합니다. `unwatch_asset({url})`로 구독을 해제합니다.
- `grep`는 원문 또는 첨부 핸들러가 추출한 텍스트를 검색합니다. `pattern`는 기본적으로 ripgrep 정규식을 쓰고 `literal: true`는 원문 그대로 일치시킵니다. 결과에 행 번호, 일치한 열, 앞뒤 내용이 포함됩니다. `from_line`는 1부터 시작하며 `next_line`로 이어 검색합니다.
- `raw_grep`는 원시 바이트를 검색합니다. 한 줄에 최대 32바이트를 공백으로 나누고 8바이트마다 ` | `로 묶습니다. 정규식은 표시된 HEX 한 줄에 적용합니다. `literal: true`는 `50 4B 03 04` 같은 입력을 연속 바이트로 취급해 줄과 스트림 청크 경계를 넘을 수 있습니다. `from_offset`, `next_offset`, `match_offset`는 원시 바이트 단위이며 0부터 시작합니다.
- 이미지는 `view_image`로, 전체 오디오와 동영상은 각각 `view_video` 및 `view_audio`로 확인합니다. 전체 동영상은 Gemini 미디어 입력으로 보냅니다.
- `view_video_frame`는 `start_ms`로 동영상 프레임을 얻습니다. `view_video_audio_clip`는 `start_ms` 및 `duration_ms`로 음성 트랙을 추출하며 기본적으로 처음 10초, 1회 최대 30초입니다. `view_pdf_page`는 1부터 시작하는 `page`를 지정해 페이지를 렌더링합니다.
- `view_pdf_metadata`, `view_image_metadata`, `view_video_metadata`는 각각 PDF, 이미지, 동영상 파일 속성을 조회합니다. 반환 필드는 플랫폼과 파일에서 얻을 수 있는 속성에 따라 달라집니다.

두 검색 도구 모두 `context`로 앞뒤 최대 5줄씩 요청할 수 있습니다. `limit`는 기본 20개 일치 행이며 출력 길이 제한도 적용됩니다. `pattern: "^"`로 텍스트 또는 HEX를 이어서 볼 수 있습니다.

이미지, 동영상 프레임, PDF 페이지, OpenUI 카드 캡처의 긴 변은 최대 4096픽셀입니다. 선택 인수 `viewport: {x, y, width, height}`의 원점은 원본 왼쪽 위이며 이미지·프레임·카드는 원본 픽셀, PDF는 페이지 포인트를 사용합니다. 먼저 지정 영역을 자르거나 직접 렌더링한 뒤 출력 크기를 제한합니다. `source_width`와 `source_height`는 자르기 전 좌표 범위입니다. PDF 전체 페이지 미리보기는 1400픽셀을 유지하고 선택 영역은 4096픽셀까지 렌더링하며 카드 기본 캡처는 더 작은 미리보기 크기를 사용합니다.

`assets`는 현재 세션에 허가된 쓰기 가능 Asset을 수정합니다. 서드파티 플러그인은 서명 매니페스트에 `writable: true`를 선언하고 편집 내용은 현재 프리셋의 리소스 사본에 씁니다. 조사 Asset을 편집하면 현재 분기의 버전이 갱신됩니다.

`assets`를 사용할 수 있는 세션은 임시 세션을 포함해 리소스를 구독하고 구독은 세션별로 저장합니다. [Asset 변경 이벤트](actions-assets.md#topic-5)를 따라 다음 모델 요청 전에 알림을 첨부합니다. 요청 사이에 여러 번 변경되면 최신 변경을 알립니다. 전달 시 권한과 프리셋 범위를 다시 확인하며 유휴 세션은 다음 요청에서 알림을 받습니다.

`search`는 `search` 및 `open_url`를 에이전트 검색을 켠 ChatAgent와 EnvAgent, PresetAgent, PluginAgent에 제공합니다. `search-full`는 추가로 `real_search`, `real_fetch`, `virtual_search`, `cache_page`, `cache_search_results`를 제공하며 에이전트 검색을 끈 ChatAgent와 SearchAgent, BrowserAgent가 사용합니다. 한 턴에는 둘 중 하나만 배정합니다. SearchAgent는 `search-workflow`로 호출자에게 결과를 제출하고 직접 검색한 ChatAgent는 결과를 캐시한 뒤 답변을 이어 갈 수 있습니다.

BrowserAgent는 `browser`로 탐색하고 접근성 트리를 확인하며 페이지를 조작하고 Markdown을 수집합니다. 수집 작업은 `browser-fetch-workflow`의 `finish_fetch`를, 검색 결과 페이지 작업은 `browser-search-workflow`의 `finish_search`를 사용합니다. 두 흐름 모두 `fail_request`를 제공합니다.

영구 세션은 `assets`를 활성화하면 세션 소유 파일도 관리합니다. `create_asset`에 파일명과 선택적 MIME 타입을 지정해 UTF-8 텍스트, 허가된 Asset URL 또는 빈 내용에서 쓰기 가능 파일을 만듭니다. `list_assets`, `rename_asset`, `delete_asset`로 파일을 관리하고 `text_edit`, `bin_patch` 또는 `container.import_asset`로 수정합니다. 답변에는 `[下载报告](minirp://assets/minirp.agent/<uuid>)`에 생성 도구가 반환한 실제 URL을 넣어 공유합니다. 링크에는 게시 시 파일명과 버전이 유지됩니다.

`text_edit`는 `old_string`를 정확히 치환하며 중복되면 더 넓은 문맥 또는 명시적인 `replace_all`가 필요합니다. `bin_patch`는 `offset`에서 `old_hex`를 확인한 뒤 `new_hex`를 쓰며 `raw_grep`의 공백과 `|` 그룹 형식을 사용합니다. 두 종류의 쓰기 가능 Asset 모두 저장 파일에서 해당 버전을 복원할 수 있습니다.

각 보기 도구는 `url`를 받습니다. 호환 모델에는 미디어를 보내며 반환된 `sample_url`는 후속 도구 인수로 쓸 수 있습니다. 호스트는 모델의 입력 모달리티 선언과 프로토콜 제한을 적용하고 선언이 없으면 프로토콜이 지원하는 타입을 따릅니다. Android는 시스템 컴포넌트로 샘플링하며 데스크톱은 PATH의 Poppler `pdftoppm`, `pdfinfo` 및 FFmpeg `ffmpeg`, `ffprobe`로 샘플링하고 메타데이터를 읽습니다.

현재 모델이 이미지나 오디오를 입력받지 못하고 설정에서 해당 설명 모델을 선택했다면 보기 도구는 `source_url`와 텍스트 `description`를 반환합니다.

<a id="topic-3"></a>

## 도구 추적 표시

`skills[].tools[]`에 `presentation`를 추가하면 Android와 WebUI 도구 추적에 읽기 전용 OpenUI 카드를 표시합니다. `arguments`와 `result`는 각각 인수와 결과 카드를 지정하며 한쪽만 설정해도 됩니다. 값은 같은 서명 매니페스트 최상위 `cards`의 `id`이며 일반 답변용과 별도로 선언할 수 있습니다. 추적 표시용 카드는 `state` 필드를 생략합니다.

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
- `$tool`는 호스트가 제공하는 전체 도구명(예: `plugin_room-status_report`)입니다. `$phase`는 `arguments` 또는 `result`입니다.
- `$title`는 현재 언어로 결정한 카드 제목으로 바로 표시할 수 있습니다. `$locale`는 표시 요청의 언어 태그이며 없으면 빈 문자열입니다.
- 카드에 `labels`를 선언하면 `$labels.<key>`로 번역된 필드 제목과 안내를 읽을 수 있습니다. 일반 답변 카드도 같은 [카드 현지화 계약](state.md#topic-4)을 사용합니다.
- 추적용 컴포넌트에는 `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title`, `ToolFacts`가 있습니다. 읽기 전용 페이지에서는 액션을 비활성화하고 CSP로 네트워크, 이미지, Asset 로드와 Worker를 차단합니다. 순수 표현식으로 표시값을 계산할 수 있습니다. 인수와 결과는 카드 데이터로 전달하고 서명한 카드의 OpenUI 프로그램은 고정하세요.
- 모델은 기존 도구 정의와 반환값을 받으며 원본 인수와 결과는 추적에서 복사할 수 있습니다. 표시 선언이 없거나 카드 사용 불가, 렌더링 실패, 도구 오류, 표시 한도 초과 시 호스트는 원래 텍스트나 JSON을 표시합니다.

실제 채팅에서 도구를 호출하고 추적을 펼쳐 인수, 결과, 원본 복사를 따로 확인합니다. 오류나 렌더링 불가 카드를 만들어 원문을 읽고 복사할 수 있는지도 확인하세요. 좁은 창이나 휴대전화에서는 긴 필드를 점검합니다. 전체 매니페스트는 [터미널 상태 예제](../../../../examples/room-status/plugin/manifest.json)를 참고하세요.

`ToolFacts(rows, status, note, more, less)`는 읽기 전용 추적용이며 `{label, value, mono?}` 형식 필드를 최대 18개 제공합니다. 제목과 값은 일반 텍스트이고 `mono`로 값을 고정폭 글꼴로 표시할 수 있습니다. 텍스트를 선택하거나 긴 필드를 따로 펼칠 수 있습니다. `status`와 `note`는 비면 숨기며 `more`와 `less`는 펼치기와 접기 문구입니다. 카드의 `$labels`로 번역을 제공할 수 있습니다.

<a id="topic-4"></a>

## 설정

`settings.get({key})`에는 `settings` 권한이 필요합니다. 자기 패키지가 선언한 값 저장 노드를 읽고 문자열, 불리언 또는 기본 `null`를 반환합니다. 사용자 쓰기는 호스트가 처리하며 변경 시 자기 패키지의 `settings.changed`가 발생합니다.

<a id="topic-5"></a>

### Secret Storage

서명 매니페스트의 `permissions`에 `secrets`를 선언합니다. 일반 설정에는 키 ID를 저장하고 실행 시 `api.secretStorage`로 키 문자열을 읽습니다. ID는 소문자 ASCII 영문자, 숫자, 하이픈 1~128자로 구성합니다.

- `getSecret(id)`는 문자열을 반환하고 해당 ID가 없으면 `null`를 반환합니다.
- `setSecret(id, secret)`는 최대 16 KiB의 UTF-8 문자열을 쓰거나 교체합니다.
- `listSecrets()`는 저장한 키 이름을 ID 순서로 반환합니다.
- `deleteSecret(id)`는 지정한 키를 제거하며 여러 번 실행해도 안전합니다.

호출은 비동기입니다. 키는 워크스페이스, 패키지명, 서명 ID별로 격리되며 프리셋 범위를 따릅니다. 초안 미리보기는 설치된 플러그인의 키에 접근할 수 없습니다. 키는 로컬에 저장하고 프리셋 및 세션 내보내기에서 제외합니다. 인증이 필요할 때만 값을 읽으세요. 도구 및 Action 결과와 일반 로그에는 작업에 필요한 비민감 정보만 포함합니다.

```js
const id = await api.settings.get({ key: "credential" });
const token = typeof id === "string" && id ? await api.secretStorage.getSecret(id) : null;
```

Base의 검색 및 웹 수집 설정도 같은 저장소에 서비스명을 키 ID로 사용합니다. Windows는 현재 사용자의 DPAPI, Android는 Android Keystore, Linux는 사용자 전용 설정 디렉터리의 키로 암호화합니다.

Android와 데스크톱은 HarnessCore에 내장된 같은 `minirp.base` 설정 선언을 사용합니다. 그룹, 페이지 순서, 수집 옵션, 오픈소스 라이선스가 이 선언에서 제공됩니다. 모델, 제공자, 플랫폼 전용 설정은 선언의 링크로 해당 호스트 편집기를 엽니다.

| 노드 `type` | 필드 및 동작 |
| --- | --- |
| `group` | `items`로 같은 제목 아래의 자식 노드를 선언합니다. |
| `page` | `items`로 독립적으로 열 수 있는 하위 페이지를 선언합니다. |
| `boolean` | `default`는 불리언이며 스위치를 표시합니다. |
| `choice` | `options:[{value,title}]`, 1~20개 항목. `default`로 기본 선택값을 지정할 수 있습니다. |
| `text` | `default`는 문자열이며 `multiline:true`로 여러 줄 입력을 켭니다. 최대 16000자입니다. |
| `link` | `url`는 Actions Hook URL이며 누르면 해당 Action을 전달합니다. |
| `markdown` | `content`에 MIME 타입이 `text/markdown` 인 Asset ID를 지정하거나 `markdown`에 인라인 텍스트를 지정합니다. Android의 페이지 로드 한도는 256 KiB입니다. |
| `openui` | `assetUrl`는 자기 패키지가 선언한 `text/plain` Asset을 가리킵니다. 호스트는 정적 또는 동적 리소스를 읽고 목록 안에 OpenUI를 렌더링합니다. 매니페스트에는 리소스 주소만 저장합니다. |

각 노드의 `key`는 패키지 전체에서 고유해야 하며 Markdown 외에는 `title`를 지정합니다. [매니페스트 현지화](runtime.md#topic-6)로 제목, 설명, 인라인 Markdown, 선택지 제목을 번역합니다. 기존 `titles` 언어 매핑도 사용할 수 있습니다. 그룹당 최대 50개 항목, 중첩 최대 5단계입니다. 호스트 내부 설정 바인딩은 내장 플러그인만 쓸 수 있습니다.

Android는 선택 필드 `icon`로 설정 아이콘을 표시합니다(예: `"icon": "minirp://assets/example.minichat.roomstatus/settings-icon"`). URL은 자기 패키지의 `assets`에 선언한 PNG, JPEG, WebP를 가리키며 비공개 Asset도 허용합니다. 정적 및 동적 Asset은 모두 호스트의 Asset 스트림과 프리셋 범위 검증을 거치며 Android는 최대 256 KiB까지 읽습니다.

OpenUI 설정 항목은 Asset의 프리셋 범위와 가시성을 따릅니다. 호스트는 앱 플랫폼과 버전을 표시하도록 카드에 문자열 상태 `$appPlatform` 및 `$appVersion`를 제공합니다.
