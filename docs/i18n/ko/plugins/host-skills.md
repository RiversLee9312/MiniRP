# 기본 제공 Skill 목록

`api.skills.list()`로 현재 플러그인에서 찾을 수 있는 Skill, 설명, 문서 Library 참조를 확인합니다. 기본 제공 Skill URL은 `minirp://skills/minirp.api/<이름>`입니다. SDK에는 같은 이름의 바로 가기 속성도 있습니다. 두 진입점은 같은 구현과 권한 확인을 사용합니다.

```ts
const media = await api.skills.open("minirp://skills/minirp.api/media")
const result = await media.ffprobe({args:["-v","error","-show_format","-of","json",url], read_assets:[url]})
```

## 용도로 찾기

| Skill | 용도 | 매니페스트 권한 | 문서 Library |
| --- | --- | --- | --- |
| `skills` | Skill 찾기 및 열기 | 리소스 접근 규칙 | [`skills.library`](minirp://assets/minirp.api/skills) |
| `storage` | 저장소 컨테이너 찾기 | 리소스 접근 규칙 | [`storage.library`](minirp://assets/minirp.api/storage) |
| `workspace` | Linux 작업 영역 명령 실행 | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `containerFS` | 파일과 핸들 관리 | 리소스 접근 규칙 | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `library` | 데이터베이스 열기 및 트랜잭션 실행 | 리소스 접근 규칙 | [`library.library`](minirp://assets/minirp.api/library) |
| `assets` | 리소스 읽기, 쓰기 및 접근 권한 부여 | 리소스 접근 규칙 | [`assets.library`](minirp://assets/minirp.api/assets) |
| `text` | 텍스트 인코딩 및 디코딩 | 리소스 접근 규칙 | [`text.library`](minirp://assets/minirp.api/text) |
| `media` | 호스트 FFmpeg로 미디어 처리 | 리소스 접근 규칙 | [`media.library`](minirp://assets/minirp.api/media) |
| `network` | 호스트 cURL로 데이터 전송 | `http` | [`network.library`](minirp://assets/minirp.api/network) |
| `pdf` | PDF 읽기 및 생성 | 리소스 접근 규칙 | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `hooks` | 상태 발행, 핫 스트림 소비 및 호스트 수명 주기 이벤트 구독 | 리소스 접근 규칙 | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `actions` | RPC Stub 사용 | 리소스 접근 규칙 | [`actions.library`](minirp://assets/minirp.api/actions) |
| `attachments` | 이 호출의 첨부 파일 읽기 | 리소스 접근 규칙 | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `picker` | 파일 또는 미디어 선택 | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `secrets` | 인증 정보 보관, 권한 부여 및 사용 | `secrets`와 `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `harness` | 허용된 세션 작업 실행 | 메서드별로 `harness.read`, `harness.write` 또는 `model` 확인 | [`harness.library`](minirp://assets/minirp.api/harness) |

## 메서드 시그니처 읽기

`methods` 저장소에서 메서드 이름으로 용도와 전체 시그니처를 찾습니다. 시그니처에서 참조하는 SDK 타입은 같은 Library 내 `documentation` 저장소의 `root` 레코드에 있는 `types` 필드에서 읽습니다. 예를 들어 `types.NativeCommand`에는 FFmpeg 명령에 사용할 수 있는 필드가 있습니다.

```ts
const info = (await api.skills.list()).find(s => s.url === "minirp://skills/minirp.api/media")
if (info) {
    const doc = await api.library.open(info.documentation)
    try {
        return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("ffprobe"))
    } finally {
        await doc.close()
    }
}
```

호스트 이벤트는 기본 제공 `hooks` Skill에서 내보냅니다. `api.skills.list()`에서 문서 Library를 찾아 `methods` 저장소에서 `event:chat-loaded` 등의 레코드를 읽습니다. `actions.subscriptions`는 호스트나 플러그인 이벤트 URL을 이 패키지에 선언된 타입 지정 Action에 연결합니다. 이전 `hooks` 필드는 호스트 이벤트의 로컬 콜백을 계속 지원합니다.

Agent는 `read_manual`의 `api` 주제에서 목록을 보고 Code Mode에서 문서 레코드를 직접 읽을 수 있습니다.

```js
return await skills.library.transaction({
    url: "minirp://assets/minirp.api/media", store: "methods",
    operations: [{op: "get", key: "ffprobe"}]
})
```

FFmpeg와 cURL은 Linux 작업 영역 없이 호스트에서 실행됩니다. 기기와 형식에서 지원할 때 FFmpeg는 하드웨어 가속을 사용할 수 있습니다. 네트워크에 접근하려면 매니페스트에 허용할 오리진을 선언합니다.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · **한국어** · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
