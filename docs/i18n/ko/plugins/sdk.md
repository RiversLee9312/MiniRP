# 기본 제공 MiniRP 플러그인 SDK

시간이 걸리는 모든 작업은 최종 결과를 기다릴 수 있는 Promise를 제공해야 합니다. 기본적으로 완료 시 이행하고 실패나 취소 시 거부합니다. 백그라운드 작업이 시작 확인을 먼저 반환하면 작업 ID로 기다리는 메서드도 제공하세요. 취소, 반복 대기, 이미 완료된 작업의 동작을 문서화하세요. 진행률 Hook은 진행 상황만 전달하며 에이전트에 폴링을 요구하지 마세요.

Queued operations return `request`. Use `api.Sessions.watchCommand({request})` to observe progress, `waitCommand({request})` for the terminal result, and `cancelCommand({request})` to request cancellation. Workspace command callbacks cannot wait on their own queue. The command can continue after collection or waiting ends.

`index.ts` 또는 `index.mts` 모듈에서 TypeScript를 사용합니다. 플러그인 개발 도구가 디버깅과 서명을 위해 초안을 JavaScript로 컴파일합니다. 상대 경로로 가져올 때는 `.js` 또는 `.mjs` 확장자를 사용합니다. 타입 검사는 별도로 실행합니다.

SDK 공통 타입은 `await api.Skills.inspect("CodeMode")`로 조회하고, 그 외에는 접근할 수 있는 Skill 이름을 지정합니다. `exportedTypes`와 `importedTypes`는 전체 키인 `package.Skill.Type`으로 조회합니다.
- [JavaScript 헬퍼](minirp://assets/minirp.library/sdk-runtime)
- [매니페스트 JSON Schema](minirp://assets/minirp.library/schema)
- [로컬 SDK 패키지 메타데이터](minirp://assets/minirp.library/sdk-package)

헬퍼를 사용하는 플러그인은 `sdk-runtime` Asset을 열고, 권한이 부여된 `ContainerFS`와 `Assets` API로 바이트를 `lib/minirp-sdk.mjs`에 복사하세요. 진입점이 `.mjs`이면 `./lib/minirp-sdk.mjs`에서 헬퍼를 가져옵니다. 기본 제공 모듈에 외부 의존성은 없습니다.

필요하면 TypeScript 타입을 로컬에서 검사할 수 있습니다. `api.Storage.getContainerAssetURL('workspace', {})`에서 `api.Assets.openWrite`를 사용해 프로젝트 안의 같은 SDK 디렉터리에 `index.js`, `manifest.schema.json`, `package.json`을 저장하세요. 타입 검사 파일은 플러그인 초안 밖에 둡니다.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · **한국어** · [Español](../../es/plugins/sdk.md) · [Français](../../fr/plugins/sdk.md) · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->
