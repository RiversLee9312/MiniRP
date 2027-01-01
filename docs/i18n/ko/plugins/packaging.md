<a id="topic-1"></a>

# 패키징, 설치 및 디버깅

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · **한국어** · [Español](../../es/plugins/packaging.md) · [Français](../../fr/plugins/packaging.md) · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 인증서 생성, 패키징 및 서명 검증

프로젝트 루트에서 명령을 실행합니다. 개발에는 로컬 인증서, 릴리스에는 자체 PKCS#12 인증서를 사용할 수 있습니다. `protected` Asset을 공유하려면 매니페스트에 같은 groupId를 설정하고 같은 인증서로 서명합니다. 설치된 패키지를 업데이트할 때도 같은 인증서가 필요하므로 인증서와 개인 키를 백업하세요.

macOS ARM64에서 패키징 도구는 PFX를 메모리에 로드합니다. 사용할 서명용 개인 키만 들어 있는 PFX를 사용하세요. 전체 인증서 체인은 포함할 수 있습니다. 업데이트할 때 잘못된 인증서를 선택하지 않도록 여러 서명 ID가 있는 PFX는 거부합니다.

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

- Android 또는 데스크톱 WebUI에서 ‘설정 → 플러그인’을 열고 서명된 `.plugin` 파일을 선택합니다. 패키지 이름, 서명 지문, 권한과 허용된 네트워크 오리진을 확인하고 설치합니다.
- 서드파티 플러그인의 상세 화면에서 사용 설정을 바꾸거나, 프리셋 범위를 조정하거나, 원본 서명 패키지를 내보내거나, 제거할 수 있습니다. 기본 제공 플러그인은 항상 활성화되며 별도 패키지가 없습니다. 현재 프리셋에서 활성화된 플러그인이 실행 진입점을 선언했다면 상세 화면에서 ‘실행’을 선택합니다. 선언된 설정과 Markdown 페이지도 여기에서 엽니다.
- `stream-example` → `sizes.library` → `sizes` → `api.environment.chat + "/last-size"`
- 이전 패키지를 이전할 때는 `manifest.library`를 사용하고 패키지 이름, 짧은 ID, 서명 인증서를 유지합니다. [이전 안내](foundations.md)에 따라 Skill과 문서를 수정한 뒤 다시 서명합니다. 이전의 서명되지 않은 데이터베이스는 서명된 패키지의 ID와 별도로 저장됩니다.

<a id="topic-4"></a>

## 소유 프리셋

프리셋 소유 플러그인은 서명 전에 `presetId`를 `manifest.library`에 기록하고 값을 해당 프리셋의 소문자 UUID로 지정합니다. PresetAgent가 플러그인 프로젝트에서 만들어 게시한 플러그인은 호스트가 이 필드를 채웁니다. 프리셋 및 저장 패키지에는 해당 프리셋 소유의 원본 서명 플러그인이 포함되며 가져올 때 다시 검증합니다. 새로 설치한 플러그인의 기본 범위는 해당 프리셋입니다. 소유 관계는 어떤 프리셋과 함께 내보낼지 결정하고 실행 범위는 호스트가 관리합니다. 과거에 배포한 초안은 로컬 배포 기록으로 소유 관계와 서명을 확인할 수 있습니다.

<a id="topic-5"></a>

## 디버깅 및 배포

PresetAgent는 `PluginDev.projectList`, `projectOpen`, `projectCreate`로 현재 프리셋의 초안을 관리합니다. 활성화가 필요하면 `activateSkill`을 별도로 호출해 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`를 전달하고 다음 모델 요청에서 대상 초안을 엽니다. 프로젝트를 전환하거나 아래 검사를 실행하기 전에 초안의 파일 핸들을 모두 닫으세요.

```js
const dev = await api.Skills.open("PluginDev")
return await dev.pluginDebug({})
```

이 호출은 초안에 서명하고 검증한 뒤 로드합니다. 로드에 성공했다는 것은 진입점을 읽을 수 있다는 뜻일 뿐이므로 실제로 Skill을 호출해 동작을 확인해야 합니다. 내부 핸들러를 테스트하려면 초안에 선언된 Hook URL을 `handler`로 지정하고, 필요한 필드를 `event`로 전달합니다. 이벤트 기본값은 `actions.invoke`이며 `result`는 직접 호출의 결과입니다. Skill API를 검증하려면 허용된 플러그인에서 Stub을 호출하거나 역할이 맞는 Agent에서 Skill을 활성화하고 Code Mode로 호출합니다. [프리셋 플러그인 프로젝트에서 개발하기](getting-started.md#topic-2)를 참고하세요.

디버그 호출의 선택적 `handler`에는 같은 패키지에서 선언한 핸들러의 HookURL을 전달합니다. `parseURL("minirp://hooks/<owner>/<handler>", "hook")`에 실제 패키지 이름과 핸들러 ID를 넣거나 이미 얻은 해당 HookURL 객체를 사용합니다. 호스트는 디버그 이벤트의 `event.url`을 HookURL 객체로 채웁니다.

일반 초안 디버깅은 `preset` 및 현재 호출의 `session`를 제공합니다. 격리된 설정, DB, 프로젝트 리소스 및 Actions에 접근할 수 있습니다. `chat` 또는 `room` 상태를 사용하는 카드는 한 번의 `api.OpenUI.preview` 호출에서 `handler`로 초기 데이터를 작성한 뒤 렌더링할 수 있습니다. 실제 네트워크, 파일 선택기, 모델, Harness 또는 다른 플러그인이 필요한 부분은 설치 후 해당 진입점에서 검증하세요.

캡처에 성공하면 `api.OpenUI.preview`가 PNG의 `assetUrl`을 반환할 수 있습니다. `api.Assets.openRead`으로 읽고 사용 후 닫으세요.

DB 범위를 사용할 수 없으면 결과에 요청한 범위와 현재 이벤트가 제공하는 범위가 표시됩니다. `chat` 또는 `room`가 필요한 Action은 해당 컨텍스트를 제공하는 진입점에서 검증하세요. 카드 테스트는 미리보기에서 격리된 채팅 데이터를 초기화할 수 있습니다.

<a id="topic-6"></a>

### 배포된 플러그인 검증

1. 사용자가 명시적으로 게시를 요청하면 `pluginPublish`를 호출합니다. 독립 실행 가능한 테스트가 있다면 초안에서 확인한 `handler`, `event`, `expectedResultJson`를 전달합니다. 호스트는 격리된 데이터로 서명된 초안을 테스트하고 통과한 경우에만 설치합니다. `handler`를 생략하면 스크립트 로드 가능 여부를 검사합니다. 업데이트는 기존 설정을 유지하며, 특히 현재 프리셋에서 사용할 수 있는지 확인하세요.

   처음에는 `pluginDebug`에서 기대값을 생략하고 실제 결과가 요구사항을 충족하는지 확인합니다. 결과가 `{"ok":true,"result":{"count":2}}` 라면 배포 시 `"expectedResultJson":"{\"count\":2}"`를 전달합니다. 호스트는 이 JSON을 파싱해 필드, 타입, 배열 순서를 정확히 비교합니다. 기존 호출에서는 `expectedResult`에 JSON 값을 직접 전달할 수도 있습니다. 한 번에 둘 중 한 필드만 사용하세요.
2. 사용자가 실제로 쓸 진입점과 테스트 데이터를 고릅니다. 예를 들어 ChatAgent용 스킬은 대상 프리셋의 테스트 채팅에서 인물에게 ‘인계 완료’를 보고하고 상태 카드를 표시하도록 한 뒤 도구 추적과 카드 문구를 확인합니다. PresetAgent용 스킬은 PresetAgent가 활성화한 뒤 한 번 호출합니다. `plugin.command`가 있는 플러그인은 Android나 데스크톱 WebUI의 플러그인 상세 화면에서 ‘실행’을 선택합니다. 설정은 해당 화면을 열고 첨부는 테스트 파일을 선택하며 호스트 이벤트는 실제로 발생시켜 검증합니다.
3. 사용자가 원하는 결과를 확인합니다. 상태 저장은 다시 읽어서, 다른 에이전트에게 보낸 알림은 수신 측 메시지나 실제 상태 변화로 확인합니다. 진입점, 입력, 기대값, 실측값을 기록하세요. `queued` 또는 `accepted` 응답은 요청이 큐에 들어갔다는 뜻입니다.

배포 결과에는 플러그인의 `id`, `packageName`, `enabled`, `scope`, `verification`가 포함됩니다. 설치 후 호스트는 새 격리 데이터로 같은 검사를 다시 실행하고 `verification`에 실제로 검사한 `generation` 및 결과를 보고합니다. `verification.ok:false`는 설치에는 성공했지만 설치 후 검사에 실패했다는 뜻입니다. `pluginVerify`에 같은 인수를 전달하면 현재 설치 버전을 다시 검사할 수 있습니다. 설치된 코드를 읽으며 초안 디버깅의 격리 제한을 따릅니다.

결과가 다르면 실패한 단계와 기대·실제 JSON의 타입 및 내용을 생략하지 않고 모두 표시합니다. 필드, 타입, 배열 순서를 확인하세요. 기대값은 문자열인데 실제 결과는 객체나 배열이면 `expectedResult`에 직렬화된 문자열을 전달했는지 확인합니다. 오류를 `exec` 결과로 반환할 때 예산에 맞게 압축하고 전체 결과의 Asset URL을 제공하는 것은 `exec`의 모델 투영뿐입니다.

게시와 프로젝트 복구는 모두 같은 프리셋의 PresetAgent가 담당합니다. PresetAgent는 자신이 접근할 수 있는 진입점을 직접 확인할 수 있습니다. 다른 역할이나 클라이언트 조작이 필요하면 어느 대화나 화면에서 무엇을 해야 하고 무엇이 보여야 하는지 안내하고 실측 전에는 미검증으로 기록합니다. 결과가 다르면 실제 반환값이나 화면 현상을 바탕으로 같은 플러그인 프로젝트에서 수정하고 재검증합니다.

<a id="topic-7"></a>

### 수동 점검

먼저 패키징 도구로 매니페스트와 서명 오류를 잡고 설치, Hook, 리소스 읽기, 취소를 따로 검증합니다. 큰 리소스는 `api.Assets.openRead`를 우선 사용해 청크 단위로 처리하고 종료할 때 reader를 취소합니다. 호출이나 프로세스 간 상태는 `api.Library`에 저장하고 다시 만들 수 있는 캐시는 모듈 변수에 둡니다. 두 플러그인의 리소스 공유는 같은 인증서, 다른 인증서, 비공개 Asset 세 경우를 각각 확인합니다.

플러그인이 실패하면 호스트가 `plugin_error`를 보고하고 오류에는 플러그인의 짧은 ID와 실패 메시지가 포함됩니다. 콜백에서 호스트 API의 Promise 거부를 명시적으로 처리하세요. 같은 플러그인의 Hook과 리소스 생성이 교차 실행될 수 있으므로 공유 상태를 갱신할 때는 `await` 사이의 순서를 고려합니다. 업그레이드하거나 버전 문제를 재현할 때는 SDK API 버전, 패키지 이름, 인증서 지문, 관련 Hook URL을 기록하세요.

## 이전 플러그인 업그레이드

패키저는 항상 서명된 매니페스트에 `skillContractVersion: 5`을 기록하며, 일반 런타임과 패키지 판독기는 이전 guide를 읽거나 JavaScript를 실행하기 전에 구버전을 거부합니다. 원본 서명 패키지와 서명자 신원은 바뀌지 않습니다. 진본 구버전 서명 패키지에서 편집 가능한 v5 초안을 만들려면 구 플러그인을 비활성으로 유지한 채 명시적 오프라인 마이그레이션 명령을 사용합니다.

```sh
dotnet run --project sdk/MiniRP.Plugin.Tool -- migrate <legacy.plugin> <new-draft-dir> [expected-signer-fingerprint]
```

이 명시적 진입점만 이전 guide를 읽습니다. 잘못된 서명, 손상된 guide, 이미 존재하는 대상을 거부하며 구 JavaScript를 실행하지 않습니다. 원래 서명자로 초안을 패키징하고 검증하며 다른 서명자는 거부됩니다. 원본 아카이브와 데이터는 보존합니다. 구독에 현재 계약이나 검증 가능한 권한이 없으면 표준 Flow로 다시 등록하며, 이미 Inbox에 전달된 메시지는 유지됩니다. 구 플러그인이 비활성인 동안에도 해당 프리셋의 복구 및 설정 진입점은 유지되고 다른 프리셋은 영향을 받지 않습니다.

이전 `PluginAgent` 작업자와 그 기록은 읽기 전용 기록으로만 남습니다. 추가 메시지를 보내거나 재개, 보관, 다시 만들 수 없으며 이전 `agent-plugin` 템플릿도 하위 Agent를 만드는 데 쓸 수 없습니다. 프리셋이나 플러그인 프로젝트 목록을 열 때 호스트는 이전 작업자에서 인식 가능한 초안을 원래 패키지 이름, 소스, 서명 자료, 기존 배포 기록을 유지한 사본으로 등록하고 원래 작업자 디렉터리는 바꾸지 않습니다. PresetAgent는 `PluginDev.projectList()`로 `legacy: true`인 항목을 찾고 `projectOpen({id})`로 복구할 초안을 엽니다.

먼저 원래 프로젝트의 소스, 패키지 이름, 서명, 프리셋 범위를 확인합니다. 이전 패키지는 비활성으로 두고 이전 진입점을 실행해 스스로를 마이그레이션하게 하지 마세요. 구문을 해석할 수 있는 이전 `manifest.json`은 `manifest.library`로 변환됩니다. 매니페스트가 손상되었거나 기존 `manifest.library`와 충돌하면 ContainerFS로 확인하고 백업하며 복구하세요. 충돌이 해결되기 전에는 빌드가 실패합니다. 소스가 없으면 호스트가 등록된 사본에 최소 복구 시작 파일을 만듭니다. 서명 자료가 없으면 부족한 항목을 명확히 보고하고, 검증을 우회하려고 다시 서명하거나 권한을 확대하지 말고 원래 패키지를 유지하세요. 프로젝트에 저장된 원래 서명자를 계속 사용하고 같은 플러그인 ID와 패키지 식별자로 게시하며 다른 플러그인, 사용자 데이터, 세계, 기록을 보존합니다.

파괴적인 변경은 플러그인과 프리셋별로 마이그레이션합니다. 새 버전을 읽을 수 있고 이전 데이터를 복구할 수 있으며 설치된 진입점이 동작하는지 확인한 뒤 의존 기능을 복원합니다. 손상된 패키지와 정상 패키지 공존, 업데이트 도중 종료, 같은 업그레이드 반복을 테스트합니다.
