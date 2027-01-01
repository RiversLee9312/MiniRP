<a id="topic-1"></a>

# 저장소 구조

<!-- doc-languages -->
[简体中文](../../../project/layout.md) · [繁體中文](../../zh-TW/project/layout.md) · [English](../../en/project/layout.md) · [日本語](../../ja/project/layout.md) · **한국어** · [Español](../../es/project/layout.md) · [Français](../../fr/project/layout.md) · [Deutsch](../../de/project/layout.md)
<!-- /doc-languages -->

| 디렉터리 | 내용 |
| --- | --- |
| `src/MiniRP.Core` | HarnessCore의 C# NativeAOT 구현. 에이전트, 모델 프로토콜, 세션과 버전 관리, SQLite 메모리, 매니페스트 검증, Actions, Assets, 이벤트 큐. |
| `src/MiniRP.Protocol` | 공통 프로토콜과 JSON 표현. |
| `src/MiniRP.Desktop` | 내장 ASP.NET Core WebUI를 제공하는 데스크톱 호스트와 플랫폼 어댑터. ClearScript가 V8을 제공하고 플랫폼이 HTTP, 브라우저, 파일, 도구 프로세스를 처리한다. |
| `apps/desktop-web` | React 데스크톱 UI. 공통 작업 공간 명령과 스트리밍 이벤트를 사용하고 빌드할 때 Android 언어 및 아이콘 리소스를 읽는다. |
| `apps/android` | Android Studio 프로젝트. Kotlin, Compose, Paging 3, JNI, Javet V8, OkHttp, 시스템 선택기와 WebView. |
| `tests/MiniRP.Core.Tests` | HarnessCore, 모델 프로토콜, 플러그인 종단 간 테스트. |
| `apps/android/app/src/androidTest` | Compose UI, Paging, JNI 통합 테스트. |
| `sdk/javascript` | 플러그인용 TypeScript 선언, URL 도우미, 매니페스트 스키마. |
| `sdk/MiniRP.Plugin.Tool` | 인증서 생성, 패키징, 서명과 검증. |
| `examples/stream-assets` | 서명 후 실행할 수 있는 플러그인 예제. |
| `eng` | NativeAOT, 데스크톱, Android 빌드 진입점. |
| `assets/branding` | 브랜드 이미지와 아이콘 출처. |

`sdk/javascript/declarations/`에서 타입 선언을 관리하고 `skill-types.mjs`에서 각 타입의 소속 Skill을 지정합니다. 내장 계약을 수정한 뒤 저장소 루트에서 `npm run generate --prefix sdk/javascript`를 실행하면 `index.d.ts`, Skill별로 분류된 `skill-types.json`과 C# 프로젝션이 갱신됩니다. `npm run check --prefix sdk/javascript`와 Core 회귀 테스트로 계약을 검증합니다.

에이전트는 HarnessCore의 세션 및 도구 런타임을 공유한다. UI는 C ABI로 JSON 명령과 이벤트를 교환하고 대용량 리소스는 별도 바이트 채널로 전달한다. 코어가 플러그인 선언을 해석하며 Android와 데스크톱은 V8과 플랫폼 I/O를 제공한다.

Android는 ViewModel이 UI 상태를 보유하고 Compose가 수명 주기에 맞춰 구독한다. 메시지와 Markdown 블록의 안정 키로 목록 위치를 잡고 서랍은 Paging 3로 SQLite에서 나눠 읽는다. Navigation Compose의 타입 경로와 AndroidX 및 Material 3의 뒤로 가기 제스처를 사용한다.

[.gitignore](../../../../.gitignore)는 로컬 데이터, 첨부, 플러그인 패키지, 인증서, 빌드 출력을 제외한다. SDK 및 예제 소스, 의존성 잠금 파일, 빌드 설정은 버전 관리한다.

방 파일 형식, 이전 JSON 변환과 백업 경로는 [작업 공간 마이그레이션](workspace-identifiers.md)을 참고하세요. Android와 WebUI에서 이전 메시지를 자동으로 불러오는 방식은 [실행 경로](runtime.md)에 설명되어 있습니다.
