<a id="topic-1"></a>

# 패키징, 설치 및 디버깅

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · **한국어** · [Español](../../es/plugins/packaging.md) · [Français](../../fr/plugins/packaging.md) · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 인증서 생성, 패키징 및 서명 검증

아래 명령은 프로젝트 루트에서 실행합니다. 개발 서명에는 로컬 인증서를, 정식 배포에는 자신의 PKCS#12 인증서를 사용할 수 있습니다. 여러 플러그인이 `protected` Asset을 공유해야 한다면 같은 인증서로 서명하세요. 설치된 패키지를 업데이트할 때도 같은 인증서가 필요하므로 인증서와 개인 키를 백업하세요.

1. 현재 터미널에서 `MINIRP_SIGNING_PASSWORD`를 설정합니다. 서명 도구는 환경 변수에서 암호를 읽습니다. 키는 패키지 디렉터리 밖에 보관하세요. 저장소의 `.gitignore`는 `.keys/` 및 `.pfx`를 제외합니다.
2. 디렉터리를 준비하고 개인 키가 포함된 인증서를 만듭니다. 다음은 PowerShell 예제입니다.

       New-Item -ItemType Directory -Force .keys, artifacts/plugins
       dotnet run --project sdk/MiniRP.Plugin.Tool -- certificate .keys/dev.pfx

3. 패키지를 만들고 패키지 이름과 인증서의 SHA-256 지문을 확인합니다.

       dotnet run --project sdk/MiniRP.Plugin.Tool -- pack examples/stream-assets/plugin .keys/dev.pfx artifacts/plugins/stream-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- verify artifacts/plugins/stream-example.plugin

도구는 기존 출력물을 덮어쓰지 않습니다. 매번 새 파일명을 쓰거나 이전 파일을 옮기세요. 설치 패키지는 ZIP이며 압축 전후 크기가 각각 최대 128 MiB이고 항목은 최대 256개입니다. 분리된 CMS 서명은 `META-INF/minichat.p7s`에 저장합니다. 서명 입력은 UTF-8 바이트이며 첫 줄은 `MCPLUGIN/2`입니다. 이후 항목 이름을 ordinal 오름차순으로 정렬해 각 줄에 대문자 SHA-256 16진수 다이제스트, TAB, 정확한 항목 이름, LF를 기록합니다. 마지막에도 LF가 있으며 서명 항목 자체는 해시에서 제외합니다. 인증서는 서명 주체를 식별하며 자체 서명도 허용합니다.

`.mjs` 진입점을 사용하면 가져올 파일을 소스 디렉터리의 해당 위치에 두고 초안에서는 대응하는 패키지 내부 경로에 연결합니다. 모든 모듈을 서명합니다. 패키징 시에는 매니페스트와 파일 제한을 검사하고 가져오기와 실행은 초안 디버깅 또는 설치된 플러그인 실행 시 검사합니다. 가져온 코드를 사용하는 Action을 호출해 실제 반환값을 확인하세요. [여러 파일로 구성된 JavaScript](getting-started.md#topic-4)를 참고하세요.

<a id="topic-3"></a>

## 설치 및 검증

- Android의 ‘설정 → 플러그인’에서 서명된 `.plugin`를 선택합니다. 설치 확인 화면에서 패키지 이름, 인증서 지문, 권한, 네트워크 출처를 확인하세요. 설치 후 예제를 실행하고 설정에서 예제가 선언한 Markdown 페이지를 열 수 있습니다.
- Android의 ‘설정 → 플러그인’에서 플러그인을 눌러 상세 화면을 엽니다. 서드파티 플러그인은 켜거나 끄고 프리셋 범위를 조정하거나 내보내고 삭제할 수 있습니다. ‘내보내기’는 시스템 파일 선택기로 원본 서명 `.plugin` 패키지를 저장합니다. 데스크톱에서는 `/plugin-export stream-example stream-example.plugin`를 사용할 수 있습니다. 내장 플러그인은 항상 활성화되며 별도의 설치 패키지가 없습니다.
- 데스크톱에서는 `/plugin-install path/to/stream-example.plugin`로 설치하고 `/plugins`로 조회하며 `/plugin-run stream-example`로 실행하고 `/plugin-remove stream-example`로 삭제합니다. 대화형 파일 선택은 그래픽 터미널 세션에서 사용할 수 있습니다.
- 예제를 테스트하기 전에 채팅을 여세요. 예제는 1,000,003바이트를 생성해 청크 단위로 읽고 크기를 플러그인의 chat DB에 있는 `stream-example/last-size`에 기록합니다. 다른 디버그 Hook에서 `api.db.get({scope:"chat",key:"stream-example/last-size"})`로 확인할 수 있습니다.
- 기존 패키지에서 이전할 때는 `packageName`를 추가하고 `apiVersion:2`를 설정한 뒤 콜백을 `actions.handlers`에 모아 등록합니다. 모든 이벤트와 콜백 선언을 Hook URL로 바꾸고 다시 서명하세요. 설치 API는 서명된 v2 패키지를 받습니다. 구버전에 설치된 패키지는 호환 읽기 경로가 있으며 기존 미서명 DB는 새 서명 ID와 별도로 저장됩니다.

<a id="topic-4"></a>

## 소유 프리셋

프리셋 소유 플러그인은 서명 전에 `presetId`를 `manifest.json`에 기록하고 값을 해당 프리셋의 소문자 UUID로 지정합니다. 프리셋에서 위임해 만든 플러그인은 호스트가 이 필드를 채웁니다. 프리셋 및 저장 패키지에는 해당 프리셋 소유의 원본 서명 플러그인이 포함되며 가져올 때 다시 검증합니다. 새로 설치한 플러그인의 기본 범위는 해당 프리셋입니다. 소유 관계는 어떤 프리셋과 함께 내보낼지 결정하고 실행 범위는 호스트가 관리합니다. 과거에 배포한 초안은 로컬 배포 기록으로 소유 관계와 서명을 확인할 수 있습니다.

<a id="topic-5"></a>

## 디버깅 및 배포

PluginAgent가 `plugin-dev`를 활성화하면 `plugin_debug({})`로 초안에 서명하고 검증한 뒤 로드합니다. 동작을 확인하려면 초안에 선언한 Action URL을 `handler`로 전달하고 핸들러가 읽는 필드를 `event`에 넣습니다. 이벤트 이름의 기본값은 `actions.invoke`입니다. 반환된 `result`는 이번 직접 호출의 결과입니다. `skill.tool` 이벤트는 실제 에이전트가 도구를 호출할 때 호스트가 생성하며 역할, Skill 활성화 여부, 리소스 권한도 검사합니다. 실행 가능한 인수와 기대값은 [처음으로 초안 인수하기](getting-started.md#topic-2)를 참고하세요.

일반 초안 디버깅은 `preset` 및 현재 호출의 `session`를 제공합니다. 격리된 설정, DB, 프로젝트 리소스 및 Actions에 접근할 수 있습니다. `chat` 또는 `room` 상태를 사용하는 카드는 한 번의 `plugin_card_preview` 호출에서 `handler`로 초기 데이터를 작성한 뒤 렌더링할 수 있습니다. 실제 네트워크, 파일 선택기, 모델, Harness 또는 다른 플러그인이 필요한 부분은 설치 후 해당 진입점에서 검증하세요.

DB 범위를 사용할 수 없으면 결과에 요청한 범위와 현재 이벤트가 제공하는 범위가 표시됩니다. `chat` 또는 `room`가 필요한 Action은 해당 컨텍스트를 제공하는 진입점에서 검증하세요. 카드 테스트는 미리보기에서 격리된 채팅 데이터를 초기화할 수 있습니다.

<a id="topic-6"></a>

### 배포된 플러그인 검증

1. 위임 요청에 배포가 포함되면 `plugin_publish`를 호출합니다. 독립 실행 가능한 테스트가 있다면 초안에서 확인한 `handler`, `event`, `expected_result_json`를 전달합니다. 호스트는 격리된 데이터로 서명된 초안을 테스트하고 통과한 경우에만 설치합니다. `handler`를 생략하면 스크립트 로드 가능 여부를 검사합니다. 업데이트는 기존 설정을 유지하며, 특히 현재 프리셋에서 사용할 수 있는지 확인하세요.

   처음에는 `plugin_debug`에서 기대값을 생략하고 실제 결과가 요구사항을 충족하는지 확인합니다. 결과가 `{"ok":true,"result":{"count":2}}` 라면 배포 시 `"expected_result_json":"{\"count\":2}"`를 전달합니다. 호스트는 이 JSON을 파싱해 필드, 타입, 배열 순서를 정확히 비교합니다. 기존 호출에서는 `expected_result`에 JSON 값을 직접 전달할 수도 있습니다. 한 번에 둘 중 한 필드만 사용하세요.
2. 사용자가 실제로 쓸 진입점과 테스트 데이터를 고릅니다. 예를 들어 ChatAgent용 스킬은 대상 프리셋의 테스트 채팅에서 인물에게 ‘인계 완료’를 보고하고 상태 카드를 표시하도록 한 뒤 도구 추적과 카드 문구를 확인합니다. PresetAgent용 스킬은 PresetAgent가 활성화한 뒤 한 번 호출합니다. `plugin.command`가 있는 플러그인은 Android의 플러그인 상세 화면 또는 데스크톱의 `/plugin-run <插件短 ID>`로 실행할 수 있습니다. 설정은 해당 화면을 열고 첨부는 테스트 파일을 선택하며 호스트 이벤트는 실제로 발생시켜 검증합니다.
3. 사용자가 원하는 결과를 확인합니다. 상태 저장은 다시 읽어서, 다른 에이전트에게 보낸 알림은 수신 측 메시지나 실제 상태 변화로 확인합니다. 진입점, 입력, 기대값, 실측값을 기록하세요. `queued` 또는 `accepted` 응답은 요청이 큐에 들어갔다는 뜻입니다.

배포 결과에는 플러그인의 `id`, `packageName`, `enabled`, `scope`, `verification`가 포함됩니다. 설치 후 호스트는 새 격리 데이터로 같은 검사를 다시 실행하고 `verification`에 실제로 검사한 `generation` 및 결과를 보고합니다. `verification.ok:false`는 설치에는 성공했지만 설치 후 검사에 실패했다는 뜻입니다. `plugin_verify`에 같은 인수를 전달하면 현재 설치 버전을 다시 검사할 수 있습니다. 설치된 코드를 읽으며 초안 디버깅의 격리 제한을 따릅니다.

결과가 다르면 실패한 단계와 기대·실제 JSON의 타입 및 내용 요약을 표시합니다. 필드, 타입, 배열 순서를 확인하세요. 기대값은 문자열인데 실제 결과는 객체나 배열이면 `expected_result`에 직렬화된 문자열을 전달했는지 확인합니다. 긴 결과의 전문은 같은 인수로 `plugin_debug` 또는 `plugin_verify`를 호출하되 기대값 필드를 생략해 확인할 수 있습니다.

PluginAgent 세션은 내장 플러그인 스킬을 제공합니다. 배포 결과와 실제 진입점의 테스트 절차를 PresetAgent에게 전달하세요. PresetAgent는 자신이 접근할 수 있는 진입점을 직접 확인할 수 있습니다. 다른 역할이나 클라이언트 조작이 필요하면 어느 대화나 화면에서 무엇을 해야 하고 무엇이 보여야 하는지 안내하고 실측 전에는 미검증으로 기록합니다. 결과가 다르면 실제 반환값이나 화면 현상을 원래 PluginAgent에 전달해 같은 프로젝트에서 수정하고 재검증합니다.

<a id="topic-7"></a>

### 수동 점검

먼저 패키징 도구로 매니페스트와 서명 오류를 잡고 설치, Hook, 리소스 읽기, 취소를 따로 검증합니다. 큰 리소스는 `assets.open`를 우선 사용해 청크 단위로 처리하고 종료할 때 reader를 취소합니다. 호출이나 프로세스 간 상태는 `api.db`에 저장하고 다시 만들 수 있는 캐시는 모듈 변수에 둡니다. 두 플러그인의 리소스 공유는 같은 인증서, 다른 인증서, 비공개 Asset 세 경우를 각각 확인합니다.

플러그인이 실패하면 호스트가 `plugin_error`를 보고하고 오류에는 플러그인의 짧은 ID와 실패 메시지가 포함됩니다. 콜백에서 호스트 API의 Promise 거부를 명시적으로 처리하세요. 같은 플러그인의 Hook과 리소스 생성이 교차 실행될 수 있으므로 공유 상태를 갱신할 때는 `await` 사이의 순서를 고려합니다. 업그레이드하거나 버전 문제를 재현할 때는 SDK API 버전, 패키지 이름, 인증서 지문, 관련 Hook URL을 기록하세요.
