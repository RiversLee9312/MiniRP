# 기본 제공 Skill 목록

사용 가능한 Skill과 문서는 `api.Skills.list()`로 확인하세요. 표에는 SDK 속성과 대소문자를 구분하는 URL 접미사가 있습니다. `api.Skills.open()`을 호출할 때는 `minirp://skills/minirp.api/` 뒤에 접미사를 붙이세요.

```ts
const probe = await api.Skills.open("minirp://skills/minirp.api/ffprobe")
const result = await probe.run({args:["-v","error","-show_format","-of","json",url], readAssets:[url]})
```

## 용도로 찾기

| SDK | URL | 용도 | 매니페스트 권한 | 문서 Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | 현재 주체와 직접 호출자 및 실행 정보 확인 | 리소스 접근 규칙 | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | 텍스트, 이진 데이터와 허용된 리소스 검색 및 부분 편집 | 리소스 접근 규칙 | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `skills` | Skill 찾기 및 열기 | 리소스 접근 규칙 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `storage` | 저장소 컨테이너 찾기 | 리소스 접근 규칙 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `workspace` | Linux 작업 영역 명령 실행 | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `containerFS` | 파일과 핸들 관리 | 리소스 접근 규칙 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `library` | 데이터베이스 열기 및 트랜잭션 실행 | 리소스 접근 규칙 | [`library.library`](minirp://assets/minirp.api/library) |
| `api.Assets` | `assets` | 리소스 읽기, 쓰기 및 접근 권한 부여 | 리소스 접근 규칙 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `text` | 텍스트 인코딩 및 디코딩 | 리소스 접근 규칙 | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `ffmpeg` | 호스트 FFmpeg로 미디어 처리 | 리소스 접근 규칙 | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `ffprobe` | 스트림, 코덱, 재생 시간 확인 | 리소스 접근 규칙 | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `curl` | 호스트 cURL로 데이터 전송 | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `pdf` | PDF 읽기 및 생성 | 리소스 접근 규칙 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `hooks` | 상태 발행, 핫 스트림 소비 및 호스트 수명 주기 이벤트 구독 | 리소스 접근 규칙 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `actions` | RPC Stub 사용 | 리소스 접근 규칙 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `attachments` | 이 호출의 첨부 파일 읽기 | 리소스 접근 규칙 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `picker` | 파일 또는 미디어 선택 | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `secrets` | 인증 정보 보관, 권한 부여 및 사용 | `secrets`와 `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `harness` | 허용된 세션 작업 실행 | 메서드별로 `harness.read`, `harness.write` 또는 `model` 확인 | [`harness.library`](minirp://assets/minirp.api/harness) |

## 메서드 시그니처 읽기

`methods` 저장소에서 메서드 이름으로 용도와 전체 시그니처를 찾습니다. 시그니처에서 참조하는 SDK 타입은 같은 Library 내 `documentation` 저장소의 `root` 레코드에 있는 `types` 필드에서 읽습니다. 예를 들어 `types.NativeCommand`에는 FFmpeg 명령에 사용할 수 있는 필드가 있습니다.

```ts
const info = (await api.Skills.list()).find(s => s.url === "minirp://skills/minirp.api/ffprobe")
if (info) {
    const doc = await api.Library.openDB(info.documentation)
    try {
        const tx = doc.transaction("methods", "readonly")
        const result = await tx.store.get("run")
        await tx.done
        return result
    } finally {
        await doc.close()
    }
}
```

호스트 이벤트는 기본 제공 `hooks` Skill에서 내보냅니다. `api.Skills.list()`에서 문서 Library를 찾아 `methods` 저장소에서 `event:chat-loaded` 등의 레코드를 읽습니다. `actions.subscriptions`는 호스트나 플러그인 이벤트 URL을 이 패키지에 선언된 타입 지정 Action에 연결합니다. 이전 `hooks` 필드는 호스트 이벤트의 로컬 콜백을 계속 지원합니다.

Agent는 `api.Storage.getLibrary("manual")`의 `api` 주제에서 목록을 보고 Code Mode에서 문서 레코드를 직접 읽을 수 있습니다.

```js
const db = await api.Library.openDB("minirp://assets/minirp.api/ffprobe")
const tx = db.transaction("methods")
const method = await tx.store.get("run")
await tx.done; await db.close()
return method
```

FFmpeg와 cURL은 Linux 작업 영역 없이 호스트에서 실행됩니다. 기기와 형식에서 지원할 때 FFmpeg는 하드웨어 가속을 사용할 수 있습니다. 네트워크에 접근하려면 매니페스트에 허용할 오리진을 선언합니다.

`@agentSkill` 표시가 있는 보호된 호스트 서비스는 해당 내장 Skill을 호출하는 동안에만 사용할 수 있습니다. 호스트는 서비스 목록 조회, 문서 열기, 메서드 실행 시 호출 출처를 확인합니다. 개발 및 하위 에이전트 핸들러는 호스트가 검증한 작업과 인수를 사용하며 다른 작업으로 바꿀 수 없습니다.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · **한국어** · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
