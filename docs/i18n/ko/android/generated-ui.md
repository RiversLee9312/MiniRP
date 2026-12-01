<a id="topic-1"></a>

# Android의 인터랙티브 답변

<!-- doc-languages -->
[简体中文](../../../android/generated-ui.md) · [繁體中文](../../zh-TW/android/generated-ui.md) · [English](../../en/android/generated-ui.md) · [日本語](../../ja/android/generated-ui.md) · **한국어** · [Español](../../es/android/generated-ui.md) · [Français](../../fr/android/generated-ui.md) · [Deutsch](../../de/android/generated-ui.md)
<!-- /doc-languages -->

Android의 ChatAgent는 필요할 때 `interactive-ui` 스킬을 활성화합니다. 스킬 설명은 실제로 실행 중인 OpenUI 컴포넌트 라이브러리에서 생성합니다. 에이전트는 한 답변에서도 원하는 단락 사이에 여러 UI를 배치할 수 있습니다. 기본적으로 본문에서 바로 조작하며, 시작 펜스에 `openui-lang collapsed`를 명시한 UI만 미리보기로 표시합니다. 이를 열면 패널이 사용 가능한 높이까지 확장되고 안에서 스크롤할 수 있습니다. 앱은 설정된 모델과 스트리밍 프로토콜을 그대로 사용하며, 수신한 내용을 해당 대화 항목에 반영합니다.

PresetAgent가 새 프리셋을 저장하면 ‘홈으로 돌아가기’ 카드가 나타납니다. 버튼을 누르면 현재 프리셋의 홈에서 새 대화를 시작할 수 있습니다. 프리셋 또는 플러그인 에이전트가 작업 중이면 현재 세션을 유지하고 기다려 달라는 안내를 표시합니다.

OpenUI는 레이아웃, 차트, 표, 서식 있는 텍스트, 폼, 슬라이더, 선택기, 그리기, 로컬 계산 등을 지원합니다. 지도는 MapLibre를 사용하며 바인딩 가능한 장소 선택과 연동됩니다. 필요하면 선으로 지점의 순서를 표시할 수 있습니다. 모델은 사용자가 제공했거나 검색으로 확인한 좌표와 이미지 URL을 사용합니다.

채팅의 Markdown 표와 OpenUI 카드의 표는 긴 열 제목과 셀 내용을 줄바꿈합니다. 열이 많으면 표 안을 가로로 스크롤해 나머지 열을 확인하세요.

`$变量`에 UI 상태를 저장하고 `@Set` 및 `@Reset`으로 갱신합니다. 수식과 데이터 필터는 로컬에서 계산합니다. 사용자가 `@ToAssistant`를 실행하면 호스트는 사람이 읽을 수 있는 텍스트를 사용자 메시지로 보내고 이번 폼의 필드와 명시한 컨텍스트를 첨부합니다. `$变量`로 바인딩한 폼은 제출할 값을 컨텍스트에 명시합니다(예: `@ToAssistant("比较我的方案", {plan: $plan})`). UI 프로그램은 대화에 저장되어 분기에도 이전 UI가 포함됩니다. 제출하지 않은 입력과 로컬 상태는 앱이 실행되는 동안 캐시됩니다.

구현은 `apps/android/genui`에 있습니다. Gradle은 이 디렉터리의 npm 잠금 파일로 APK에 포함될 정적 리소스를 빌드합니다. Compose는 채팅, 로딩 상태, 확장 패널을 관리합니다. 전용 WebView가 고정된 로컬 페이지에서 OpenUI를 렌더링하고, 출처를 제한한 메시지 채널로 UI 이벤트를 받습니다. 페이지는 APK에 포함된 코드만 실행합니다. 사용자는 HTTPS 링크를 열 수 있으며, 지도는 도로 지도를 가져올 때 네트워크를 사용합니다.

PluginAgent는 배포 전에 같은 WebView에서 초안 카드를 오프라인으로 렌더링해 진단 결과, 화면 텍스트, 컨트롤을 확인하고 상호작용을 재생할 수 있습니다. 미리보기 결과에는 폼과 링크 조작이 기록되며, 이미지 입력을 지원하는 모델은 렌더링된 PNG도 직접 확인할 수 있습니다. 테스트 방법은 [플러그인 연동 가이드](../plugins/automation.md#topic-4)를 참고하세요.

다음 요청으로 동작을 확인할 수 있습니다.

- “인원과 일수를 조절할 수 있는 여행 예산 계산기를 만들어 줘. 값을 바꾸면 합계를 바로 다시 계산해 줘.”
- “세 가지 안을 비교해 줘. 차트와 표를 바꿔 가며 보고 마지막에 하나를 고르게 해 줘.”
- “걸어서 갈 만한 명소 세 곳을 찾아 줘. 지도에 표시하고 누르면 해당 장소의 상세 정보가 나오게 해 줘.”

[Open Intelligent UI](https://github.com/thesysdev/open-intelligent-ui) · [OpenUI Lang](https://github.com/thesysdev/openui) · [MapLibre GL JS](https://maplibre.org/maplibre-gl-js/docs/)
