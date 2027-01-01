<a id="topic-1"></a>

# 플러그인 개발

<!-- doc-languages -->
[简体中文](../../../plugins/README.md) · [繁體中文](../../zh-TW/plugins/README.md) · [English](../../en/plugins/README.md) · [日本語](../../ja/plugins/README.md) · **한국어** · [Español](../../es/plugins/README.md) · [Français](../../fr/plugins/README.md) · [Deutsch](../../de/plugins/README.md)
<!-- /doc-languages -->

[플러그인과 Skill](foundations.md)에서 Skill 선언과 접근 규칙, 검색 방법을 확인하세요. 저장소, 권한 위임, 트랜잭션과 인덱스는 [Library와 컨테이너 파일](library.md)을 참고하세요.

다른 플러그인만 사용하는 경우에도 공개하는 모든 Action, Hook, 이벤트는 Skill을 통해 내보내야 합니다. 로컬에 등록한 핸들러는 비공개입니다. 호스트는 검색, 호출, 이벤트 전달 시 Skill 접근 권한을 확인합니다.

프리셋 대화에서 PresetAgent에게 어떤 플러그인을 만들거나 수정할지 알려 주세요. PresetAgent가 `PluginDev`로 초안을 관리합니다. [프리셋 플러그인 프로젝트에서 개발하기](getting-started.md#topic-2)에서 출발해 당번 상태 예제를 따라 문서를 찾고 파일을 편집하며 Action을 테스트합니다. 직접 편집기에서 개발하려면 [로컬 환경과 예제](getting-started.md#topic-5)부터 시작하세요.

여러 에이전트와 상태, 카드를 함께 쓰려면 [전체 연동 예제](automation.md)를 참고하세요. 소스가 이미 있다면 [패키징, 설치 및 디버깅](packaging.md)을 확인하고, 배포 후에는 [실제 진입점에서 배포한 플러그인을 검증](packaging.md#topic-6)하세요.

## 내장 Skill

[기본 제공 Skill 목록](host-skills.md)에는 API별 용도, 권한과 문서 Library가 있습니다. 앱에서는 `api.Storage.getLibraryAssetURL("manual", {})`의 `skills` 주제로 확인할 수 있습니다.

<a id="topic-2"></a>

## API 레퍼런스

- [런타임, 매니페스트 및 이벤트](runtime.md)는 실행 순서, 권한, 호스트 이벤트를 설명합니다.
- [현지화](runtime.md#topic-6)에서는 매니페스트 번역, 호출 시 언어, 런타임 문구를 다룹니다.
- [Actions, Assets 및 플랫폼 I/O](actions-assets.md)에서는 플러그인 간 이벤트, 리소스 청크, 네트워크, 파일 선택을 다룹니다.
- [Harness API](harness.md)에서는 프리셋, 채팅, 방, 인물 세션, 모델 요청을 다룹니다.
- [데이터베이스와 구조화된 상태](state.md)에서는 범위, 리비전, 읽기 전용 프로젝션, OpenUI 카드를 다룹니다.
- [스킬과 설정](skills-settings.md)에서는 에이전트 도구, Asset 반환값, 설정 선언을 다룹니다.

[SDK 타입](../../../../sdk/javascript/index.d.ts) · [매니페스트 스키마](../../../../sdk/javascript/manifest.schema.json) · [프리셋 설계](../presets/README.md)

- [Code Mode 실행 가이드](codemode.md)

- [기본 제공 MiniRP 플러그인 SDK](sdk.md)
