# 기본 제공 Skill 목록

사용 가능한 Skill과 문서는 `api.Skills.list()`로 확인하세요. 표에는 SDK 속성과 대소문자를 구분하는 URL 접미사가 있습니다. `api.Skills.open()`을 호출할 때는 `minirp://skills/minirp.api/` 뒤에 접미사를 붙이세요.

```ts
const probe = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.api/FFprobe" })
const result = await probe.run({args:["-v","error","-show_format","-of","json",url.href], readAssets:[url]})
```

## 용도로 찾기

| SDK | URL | 용도 | 매니페스트 권한 | 문서 Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | 현재 주체와 직접 호출자 및 실행 정보 확인 | 리소스 접근 규칙 | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | 텍스트, 이진 데이터와 허용된 리소스 검색 및 부분 편집 | 리소스 접근 규칙 | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `Skills` | Skill 찾기 및 열기 | 리소스 접근 규칙 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `Storage` | 저장소 컨테이너 찾기 | 리소스 접근 규칙 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `Workspace` | Linux 작업 영역 명령 실행 | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `ContainerFS` | 파일과 핸들 관리 | 리소스 접근 규칙 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `Library` | 데이터베이스 열기 및 트랜잭션 실행 | 리소스 접근 규칙 | [`Library.library`](minirp://assets/minirp.api/Library) |
| `api.Assets` | `Assets` | 리소스 읽기, 쓰기 및 접근 권한 부여 | 리소스 접근 규칙 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `Text` | 텍스트 인코딩 및 디코딩 | 리소스 접근 규칙 | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `FFmpeg` | 호스트 FFmpeg로 미디어 처리 | 리소스 접근 규칙 | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `FFprobe` | 스트림, 코덱, 재생 시간 확인 | 리소스 접근 규칙 | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `Curl` | 호스트 cURL로 데이터 전송 | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `Pdf` | PDF 읽기 및 생성 | 리소스 접근 규칙 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `Hooks` | 상태 발행, 핫 스트림 소비 및 호스트 수명 주기 이벤트 구독 | 리소스 접근 규칙 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `Actions` | RPC Stub 사용 | 리소스 접근 규칙 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `Attachments` | 이 호출의 첨부 파일 읽기 | 리소스 접근 규칙 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `Picker` | 파일 또는 미디어 선택 | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `Secrets` | 인증 정보 보관, 권한 부여 및 사용 | `secrets`와 `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `Sessions` | 허용된 세션 작업 실행 | 메서드별로 `harness.read`, `harness.write` 또는 `model` 확인 | [`harness.library`](minirp://assets/minirp.api/harness) |

## 메서드 시그니처 읽기

`actions/<actionName>`에서 Action의 용도와 전체 시그니처를 찾습니다. 로컬 읽기 전용 속성은 `properties/<propertyName>`에 있습니다. 시그니처에서 참조하는 SDK 타입은 같은 Library 내 `documentation` 저장소의 `root` 레코드에 있는 `types` 필드에서 읽습니다. 예를 들어 `types.NativeCommand`에는 FFmpeg 명령에 사용할 수 있는 필드가 있습니다.

```ts
const info = (await api.Skills.list()).find(s => s.url.href === "minirp://skills/minirp.api/FFprobe")
if (info) {
    await using doc = await api.Library.read(info.documentation)
    return await doc.get("actions", "run")
}
```

기본 제공 `Hooks` Skill은 `onChatLoaded` 같은 읽기 전용 필드로 호스트 수명 주기 이벤트를 공개합니다. `api.Skills.inspect("Hooks")`에서 사용 가능한 필드를 확인하거나 문서 Library의 `hooks/onChatLoaded`를 읽습니다. 레코드의 `url`은 리플렉션 결과의 `hooks.onChatLoaded.url`과 같은 HookURL 객체 `{type:"hook",href:...}`이며, `event`에는 `chat.loaded` 같은 호스트 이벤트 이름이 있습니다. 이를 `actions.subscriptions` 항목의 `source`에 넣고 이 패키지의 Skill에서 `Promise<void>`를 반환하는 Action에 연결합니다.

이전 패키지를 업그레이드할 때 패키저는 지원되는 이전 최상위 `hooks` 선언을 변환할 수 있습니다. 유지된 연결은 등록된 호스트 수명 주기 이벤트를 같은 패키지의 콜백에 연결합니다. 같은 이벤트에 표준 구독과 로컬 콜백이 있으면 호스트는 표준 구독에 전달합니다.

Agent는 `api.Storage.getLibrary("manual")`의 `api` 주제에서 목록을 보고 Code Mode에서 문서 레코드를 직접 읽을 수 있습니다.

```js
await using db = await api.Library.read({type:"asset", href:"minirp://assets/minirp.api/ffprobe"})
return await db.get("actions", "run")
```

FFmpeg와 cURL은 Linux 작업 영역 없이 호스트에서 실행됩니다. 기기와 형식에서 지원할 때 FFmpeg는 하드웨어 가속을 사용할 수 있습니다. 네트워크에 접근하려면 매니페스트에 허용할 오리진을 선언합니다.

`@agentSkill` 표시가 있는 보호된 호스트 서비스는 해당 내장 Skill을 호출하는 동안에만 사용할 수 있습니다. 호스트는 서비스 목록 조회, 문서 열기, 메서드 실행 시 호출 출처를 확인합니다. 개발 및 하위 에이전트 핸들러는 호스트가 검증한 작업과 인수를 사용하며 다른 작업으로 바꿀 수 없습니다.

PluginDev의 디버그, 게시, 검증 및 OpenUI.preview는 담당 프로젝트에 선언된 핸들러의 HookURL을 선택적 `handler`로 받습니다. 참고 [PluginDev](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · **한국어** · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
