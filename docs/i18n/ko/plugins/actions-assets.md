<a id="topic-1"></a>

# Actions, Assets 및 플랫폼 I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · **한국어** · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Actions & Hooks

공개 결과 필드는 camelCase를 사용합니다. `api.Text.read`의 `nextOffset`이 `null`이 될 때까지 해당 값을 다음 시작 위치로 사용하세요. `api.Pdf.renderPage`는 원본 크기를 `sourceWidth`와 `sourceHeight`로 반환합니다. `api.Actions.publishOutput`은 모든 입력의 전체 텍스트를 `output`으로 반환하며 크기에 따라 Asset으로 바꾸지 않습니다. 크기에 따른 Asset 저장은 `exec`의 모델 투영에서만 수행합니다. Code Mode의 `api.Skills.inspect`는 `displayName`을 반환합니다.

플러그인 전용 서비스도 문서가 있는 Skill을 통해 TypeScript 서비스를 공개합니다. Stub에는 Promise를 반환하는 메서드와 읽기 전용 이벤트 소스인 Hook이 있습니다. 로컬 핸들러는 비공개입니다. 호스트는 호출과 이벤트 전달 시마다 권한을 확인합니다.

소유자만 이벤트를 발행할 수 있습니다. 구독자는 `actions.subscriptions`에서 URL을 자체 핸들러에 연결합니다. 알림에는 이름이 지정된 Asset URL을 최대 16개까지 포함할 수 있습니다. 결과와 오류는 메서드의 Promise를 통해 전달됩니다.

서비스의 ActionURL로 Stub을 바인딩한 뒤 읽기 전용 필드에서 Hook을 읽습니다. Hook URL은 구독 대상을 식별합니다. Harness와 내장 플러그인에도 같은 등록 및 바인딩 규칙이 적용됩니다. 소비자는 `actions.subscriptions`에 자체 타입 지정 Action을 연결합니다.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    refresh(): Promise<void>
    readonly ready: HookField<number>
}
const reports = api.Actions.stub<Reports>("minirp://actions/example.reports/reports")
await reports.refresh()
const latest = await reports.ready.current()
const state = api.Hooks.stateFlow(reports.ready)
const events = api.Hooks.sharedFlow(reports.ready)
```

[Skills](skills-settings.md) · [API](README.md) · [SDK](../../../../sdk/javascript/index.d.ts)

발행자 또는 수신자가 프리셋 접근 권한을 잃으면 해당 프리셋에서 전송 대기 중인 이벤트가 취소됩니다. 권한을 복구해도 이전 이벤트는 다시 전달되지 않습니다. 에이전트는 해당 플러그인 Hook을 다시 구독해야 합니다. 다른 허용된 프리셋의 구독은 유지됩니다.

<a id="topic-3"></a>

### 긴 도구 출력

페이지 본문이나 로그를 제목, 종료 코드, 출처 URL과 함께 반환할 수 있습니다. Code Mode는 전체 결과를 받아 필터링하거나 합칠 수 있습니다. `api.Actions.publishOutput`도 전체 텍스트를 `{output}`으로 반환하며 크기에 따라 Asset으로 바꾸지 않습니다. 최종 `exec` 결과가 모델의 예산을 초과하면 미리 보기를 반환합니다. Asset에 접근할 수 있는 세션에는 `api.Ripgrep.search`로 검색할 수 있는 전체 결과의 URL도 반환합니다. 모델에 보이는 결과 미리 보기는 영속 `exec` 출력(exec output)과 다릅니다. 후자는 생성 순서대로 된 JSONL(`log.verbose`, `log.err`, `err`, `result`)이며 세션 데이터베이스에 7일 동안 저장됩니다. 너무 긴 블록이나 세그먼트는 같은 투영에서 짧은 미리 보기와 읽기 전용 Asset URL을 반환합니다. 전체 내용은 기존 읽기 전용 `api.Ripgrep.search` 또는 권한이 있는 `api.Assets.openRead`로 세그먼트별로 읽으며 소유 세션, 커밋된 범위, 권한, 수명을 확인합니다. 자세한 내용은 [Code Mode 가이드](codemode.md)를 참고하세요.

```js
return {
  source: page.url,
  output: page.markdown,
};
```

스트리밍 Action은 `AsyncIterable<T>`로 진행 상황을 반환하며 이 실행 안에서 `for await`로 수집합니다. 표준 Action은 `StateFlow<T>` 또는 `SharedFlow<T>`를 직접 반환할 수도 있습니다. Flow는 현재 실행에 바인딩되고 반복자를 끝내면 리더만 해제됩니다. 일반 AsyncIterable은 복원 가능한 Flow가 아닙니다.

<a id="topic-4"></a>

## Assets

`api.Ripgrep.search`와 `api.Ripgrep.replace`에는 텍스트용 `string`, 바이트용 `blob`, 허가된 AssetURL용 `asset`, 파일이나 디렉터리의 PathURL용 `path` 중 하나만 지정하세요. `before`와 `after`는 일치한 전체 범위의 앞뒤 줄 수입니다. `edits`에는 결과의 `path`, `version`과 끝이 제외된 범위를 그대로 사용하세요. 위치는 UTF-16 코드 단위나 바이트로 셉니다. `.library`에서는 `store`, `key`, `pointer`도 유지하고 허가된 레코드만 편집하세요. `dryRun: true`로 미리 확인할 수 있습니다. 변경 사항은 파일마다 따로 커밋됩니다.

Asset URL은 `minirp://assets/<packageName>/<id>`입니다. 매니페스트의 각 항목에는 `id`, `type`, `mimeType` 및 선택 사항인 `accessibility`를 지정합니다.

- `type: "file"`에 ZIP 내부의 `path`를 지정합니다. 호스트는 서명을 검증한 항목을 읽으며 URL을 파일 경로로 해석하지 않습니다. 경로는 ASCII 영숫자, 점, 하이픈, 밑줄 및 구분자 `/`만 사용하고 각 세그먼트는 비워 둘 수 없습니다.
- `type: "dynamic"`에는 `handler: {handler: "name"}`으로 같은 패키지의 핸들러를 연결합니다. 핸들러가 받는 `asset.requested`에는 `url`, `request` (읽기 인수), `sender` (호출 패키지 이름 또는 호스트의 `null`), 첨부 미리보기 요청의 `attachment`가 포함됩니다. `Uint8Array`, `ReadableStream<Uint8Array>` 또는 해당 Promise를 반환합니다.
- 기본값 `private`는 소유 플러그인과 호스트만 허용합니다. `protected`는 유효한 `groupId`와 검증된 X.509 인증서 지문이 모두 같아야 합니다. `public`은 다른 플러그인의 읽기를 허용합니다. 패키지 이름, 인증서 주체 또는 공개 키가 같아도 지문 검증을 대신할 수 없습니다.

<a id="topic-5"></a>

### Asset 변경 구독

Asset 선언에서 `listenable: true`를 설정하고 `changeEvent`에 같은 패키지의 표준 Skill이 공개하는 HookURL을 지정합니다. Asset마다 별도의 Hook을 사용합니다. 구독 패키지는 `actions.subscriptions`에서 자기 Skill의 `Promise<void>`를 반환하는 Action에 이 Hook을 연결합니다.

```json
{
  "actions": {
    "services": { "notes": { "source": "index.ts", "interface": "Notes" } },
    "subscriptions": [{
      "source": {"type":"hook","href":"minirp://hooks/com.example.notes/notes-changed"},
      "target": {"service": { "type": "action", "href": "minirp://actions/com.example.notes/notes" },"method":"refresh"}
    }]
  },
  "skills": [{
    "name": "Notes",
    "description": "Watch note changes.",
    "access": {"plugins": ["same-signer"]},
    "service": {"type":"action","href":"minirp://actions/com.example.notes/notes"},
    "documentation": {"type":"asset","href":"minirp://assets/com.example.notes/guide"}
  }],
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "mimeType": "application/vnd.sqlite3", "accessibility": "public"
  }, {
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": { "type": "hook", "href": "minirp://hooks/com.example.notes/notes-changed" }
  }]
}
```

```ts
interface Notes {
    /** This Asset's committed revision changed. */
    readonly notesChanged: HookField<AssetChangedEvent>;
    /** Refresh the local notes view. */
    refresh(input: { name: string; url: AssetURL; source: HookURL; sender: string;
        reason: string; size?: number; assets: { asset: AssetURL } }): Promise<void>;
}
```

쓰기 가능한 Asset의 새 버전이 커밋되면 호스트가 `asset.changed`를 전달합니다. 동적 Asset 소유자는 데이터를 갱신한 뒤 `await api.Assets.notifyChanged(api.Assets.url("summary"))`를 호출할 수 있습니다. 수동 알림은 선언된 동적 Asset만 가능하며 이 이벤트 소스의 이벤트는 호스트가 생성합니다.

Action은 `url`, `source`, `sender`, `assets.asset` 및 `reason`를 받습니다. 쓰기 원인은 `write`이며 새 내용의 `size`가 포함됩니다. 동적 알림의 원인은 `invalidate`입니다. 이벤트에 포함된 리소스 URL을 읽으면 해당 프리셋의 현재 내용을 얻습니다. 변경 당시 프리셋과 언어로 그 프리셋의 읽기 권한을 가진 구독자에게만 전달합니다. 전달 전에 알림 대상인 모든 정적 구독자의 큐 공간을 예약하며, 어느 큐든 가득 차면 해당 구독자만 건너뛰지 않고 알림 발행을 실패시킵니다. `notifyChanged`는 성공 시 큐에 등록된 구독자 수를 반환합니다.

<a id="topic-6"></a>

### 동적 텍스트 게시 및 읽기

예제의 `com.example.notes`를 매니페스트의 `packageName`로 바꿉니다. `actions.handlers`에 `"summary": "summary"`를 선언한 뒤 다음 `Assets` 선언을 추가합니다.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler": {"handler":"summary"}}
```

진입점에 핸들러를 등록합니다. 호스트는 `api`를 두 번째 인수로 전달합니다. 보조 모듈은 `api`를 인수로 받을 수 있습니다.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.Text.encode("Ready");
    },
};
```

배포 후 PresetAgent는 현재 플러그인 프로젝트에서 `api.Ripgrep.search`로 `minirp://assets/com.example.notes/summary`를 열어 `Ready`와 대조합니다. 읽을 때 현재 프리셋에 설치된 리소스 핸들러를 실행합니다. Assets는 허용된 Agent에서 기본 활성화되며, 프로젝트 자체 검사는 이 프로젝트가 설치한 공개 리소스에만 접근할 수 있습니다.

| API | 인수 및 결과 |
| --- | --- |
| `api.Assets.url(id)` | 자기 패키지 리소스의 URL을 동기 생성합니다. ID 구문이 잘못되면 예외를 던집니다. |
| `api.Assets.openRead(url, options?)` | `{name, mimeType, length, body, close}`를 반환합니다. 길이를 모르면 `null` 이고 `body`는 WHATWG 읽기 가능 바이트 스트림입니다. 기본 reader, BYOB reader, 비동기 반복, 취소를 지원하며 소비·해제·취소는 호출자가 담당합니다. |
| `api.Assets.openWrite(url)` | 표준 `WritableStream<Uint8Array>`를 반환합니다. 닫으면 원자적 교체를 확정하고 중단하면 변경을 취소합니다. writer, pipeTo, await using을 지원합니다. |
| `api.Assets.read(url, options?)` | `{mimeType, bytes:Uint8Array}`를 반환합니다. 작은 리소스용으로 최대 8 MiB를 읽습니다. 더 큰 리소스는 `open`를 사용하세요. |

에이전트는 허가된 Asset URL을 스킬 도구에 전달할 수 있습니다. 이때 `api.Assets.openRead`와 `api.Assets.read`는 이번 호출 인수에 전달된 워크스페이스 첨부와 다른 도구의 리소스도 열 수 있습니다. 호스트가 열 때 원래 권한을 다시 확인합니다. 전달 방식은 [스킬 문서](skills-settings.md)를 참고하세요.

Markdown 답변에 허가된 Asset 링크를 넣으면 누를 때 시스템 저장 창이 열립니다. OpenUI의 `Link`도 같은 방식으로 다운로드를 지원하고 `Image`는 PNG, JPEG, GIF, WebP, AVIF 등의 래스터 이미지를 로드합니다. 읽기 범위는 해당 답변 또는 카드로 제한됩니다. 세션에서 만든 파일과 공유한 파일 버전은 Room 또는 저장 파일과 함께 내보냅니다.

`Search`는 수집한 페이지와 검색 항목에 읽기 전용 관리 검색 캐시 Asset URL을 제공합니다. 본문은 Markdown, 항목은 JSON입니다. 캐시는 현재 Room 또는 프리셋의 `searchCache` 읽기 전용 Library에 저장되며, 호스트가 표준 Library 트랜잭션으로 전체 레코드를 기록합니다. 분기와 저장 파일에는 해당 데이터베이스 스냅샷이 유지됩니다. 예전 `research` 주소와 예전 조사 Asset은 계속 읽을 수 있습니다. 캐시된 리소스는 Room 또는 프리셋 저장 파일과 함께 내보냅니다. 호스트는 본문을 콘텐츠 해시로 저장하고 가져올 때 검증합니다.

<a id="topic-7"></a>

## 프리셋 채팅 배경

프리셋 소유의 서명된 플러그인에 이미지, GIF 또는 짧은 동영상을 Asset으로 선언합니다. 매니페스트의 `presetId`는 프리셋 UUID와 일치하고 플러그인의 범위에 해당 프리셋이 포함되어야 합니다. 프리셋 에이전트는 `PresetEditing`의 `catalog.library`로 리소스를 찾고 `appearance.background_url`로 배경을 구성합니다. 일반적인 형식은 PNG, JPEG, WebP, GIF, MP4, WebM이며 동영상은 음소거로 반복합니다.

프리셋은 `appearance`에 저장됩니다. `background_url`는 선언된 Asset URL, `background_blur`는 기본적으로 켜져 있으며 `theme_color`는 `#RRGGBB`로 배경에서 추출한 테마 색을 덮어쓸 수 있습니다. 움짤과 동영상은 미리보기 프레임에서 색을 추출해 재생 중에는 유지합니다. `background_url` 또는 `theme_color`에 빈 문자열을 전달하면 해당 설정을 지웁니다. Android 12 이상은 배경 흐림을 지원합니다. 채팅은 밝은·어두운 테마에 따라 배경 밝기도 조절합니다. 배경 리소스는 소유 플러그인과 함께 내보냅니다.

**HEIF → JPEG** 이 예제는 배경 전용 플러그인에만 사용하세요. PresetAgent에게 새 프로젝트를 만들거나 해당 프로젝트를 열어 달라고 요청하세요. PresetAgent가 해당 프로젝트에서 FFmpeg, PluginDev, Library, Assets를 활성화하고 첨부 파일의 실제 AssetURL을 입력합니다. 디버깅 후 허가를 받아 게시하고 프리셋 카탈로그에서 설치 URL을 확인하세요.

```js
async function installBackgroundFile(src) {
  const fs = api.ContainerFS
  const root = await api.Storage.getContainer("pluginDraft")
  const file = await fs.getFile(root, "postcard.jpg", {create:true, mime:"image/jpeg"})
  const dst = await fs.open(file, ["read","write"])
  try {
    const r = await api.FFmpeg.run({readAssets:[src], assetUrl:dst,
      args:["-nostdin","-y","-v","error","-i",src.href,"-frames:v","1","-c:v","mjpeg","-q:v","2","-f","image2pipe","pipe:1"]})
    if (r.exitCode !== 0) throw new Error(r.stderr)
  } finally { await fs.close(dst) }
  const url = await fs.open(await fs.getFile(root,"manifest.library"), ["read","write"])
  try {
    await using db = await api.Library.transform(url)
    const m = await db.get("manifest","root")
    const asset = {id:"postcard",type:"file",path:"postcard.jpg",mimeType:"image/jpeg",accessibility:"public"}
    m.assets = [...(m.assets || []).filter(a => a.id !== asset.id), asset]
    await db.put("manifest",m,"root")
    await db.finish()
    return {type:"asset", href:"minirp://assets/" + m.packageName + "/" + asset.id}
  } finally { await fs.close(url) }
}
return await installBackgroundFile({type:"asset", href:"REPLACE_WITH_ATTACHMENT_ASSET_URL"})
```

기본 Asset에 `backgroundVariants`를 추가하고 `square`, `landscape`, `portrait`에 같은 플러그인의 Asset ID를 지정해 화면 비율별 배경을 설정할 수 있습니다. 세 비율은 필요에 따라 지정합니다. 사용 가능한 영역에 따라 전환하고 가로·세로가 비슷하면 정사각형, 해당 항목이 없으면 기본 Asset을 사용합니다. `catalog.library`는 기본 Asset 아래 `variants`에 비율별 URL을 나열합니다. `background_url`에는 항상 기본 Asset URL을 저장하고 참조 파일은 플러그인에 포함합니다.

```json
{
  "assets": [
    {
      "id": "harbor",
      "type": "file",
      "path": "harbor-square.webp",
      "mimeType": "image/webp",
      "backgroundVariants": {
        "square": "harbor",
        "landscape": "harbor-wide",
        "portrait": "harbor-tall"
      }
    },
    {"id": "harbor-wide", "type": "file", "path": "harbor-wide.webp", "mimeType": "image/webp"},
    {"id": "harbor-tall", "type": "file", "path": "harbor-tall.webp", "mimeType": "image/webp"}
  ]
}
```

<a id="topic-8"></a>

## 리소스 조회 및 변환

- `api.Assets.describe(url)`는 허가된 리소스의 MIME 타입, 출처, 이름 및 알려진 크기를 반환합니다.
- `await api.Text.encode(text, {encoding?})`는 `Uint8Array`를, `await api.Text.decode(bytes, {encoding?})`는 문자열을 반환합니다. `.trim()` 같은 문자열 메서드를 쓰기 전에 Promise를 기다리세요. UTF-8, UTF-16LE, UTF-16BE를 지원하며 1회 최대 64 KiB이고 잘못된 문자 시퀀스는 오류입니다. `await api.Text.read(url, {encoding?, offset?, length?})`로 텍스트를 나누어 읽으며 첨부 핸들러가 추출한 텍스트를 우선합니다. 파일은 BOM으로 인코딩을 선택할 수 있습니다.
- `api.FFmpeg.run(command)` · `api.FFprobe.run(command)` · `api.Curl.run(command)` — Linux 작업 공간 없이 호스트에서 FFmpeg와 ffprobe를 실행합니다. 인수에 허용된 Asset URL을 사용하고 입력과 출력을 선언하세요.
- `{args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?}` → `{exitCode, stderr?, assetUrl?, writtenAssets, bytes, output?, timedOut?}`
- `api.Pdf.metadata(url)`는 페이지 수 등 문서 정보를 조회합니다. `api.Pdf.renderPage(url, {page?})`는 1부터 세는 페이지 번호로 한 페이지를 PNG로 렌더링하고 `api.Pdf.createPage(imageUrl)`는 이미지 한 장으로 단일 페이지 PDF를 만듭니다.

언어 경계를 넘어 원시 바이트를 전달할 때는 1회 최대 64 KiB이며 TypedArray의 뷰 범위를 유지합니다. 동적 생성은 최대 128 MiB, `options` 직렬화 크기는 8 KiB, 호출당 열린 스트림은 16개, Asset 중첩은 8단계까지입니다. 핸들은 읽지 않아도 연 지 5분 후 자동으로 닫히며 자리를 반납합니다. 소유 플러그인이 업데이트되거나 삭제되면 호스트가 앱이 열었던 기존 핸들을 철회합니다.
<a id="topic-9"></a>

## HTTP, Picker 및 첨부

| API | 권한 | 인수 및 결과 |
| --- | --- | --- |
| `api.Curl.run` | `http` | 요청마다 선언된 HTTP(S) 출처 하나만 허용됩니다. 자동 리디렉션, 프록시 및 로컬 경로를 사용할 수 없습니다. 인증 정보는 Secrets를 사용하세요. |
| `api.Picker.media` | `picker` | `{type?}`. 타입은 `image`, `video` 또는 `both`입니다. Android는 시스템 Photo Picker를 사용합니다. |
| `api.Picker.file` | `picker` | `{mimeTypes?}`. 구체적인 MIME 또는 와일드카드 타입을 지원합니다. Android는 시스템 문서 선택기, 데스크톱 대화형 모드는 파일 선택기를 사용합니다. |
| `api.Attachments.open` | 현재 호출의 파일 권한 | `{id}` → `api.Assets.openRead`와 같은 스트림 구조. 사용자 선택 또는 첨부 처리 이벤트가 허가한 파일만 열 수 있습니다. MIME 메타데이터는 Picker나 첨부 이벤트가 제공한 타입을 따릅니다. |

Picker는 `{files:[{id,name,mime}]}`를 반환하고 사용자가 취소하면 `files`가 비어 있습니다. 파일 ID는 호스트 참조이며 해당 권한을 받은 호출에서만 열 수 있습니다.

첨부 유형은 `{id,name,mimeTypes,handler,thumbnail?}`를 선언합니다. 핸들러는 `event.attachment`에서 파일을 받고 모델에 최대 64000자의 `{text}`를 반환합니다. 변환된 첨부는 모델 요청에서 텍스트로 표현하며 원본은 대화에 저장합니다. `thumbnail`는 MIME이 PNG, JPEG 또는 WebP인 비공개 이미지 Asset ID입니다. 호스트가 동적 리소스에 첨부 참조를 연결하고 UI는 필요할 때 Asset URL로 가져와 독립적으로 표시합니다.

## 지식 라이브러리

서명된 플러그인은 공개 Library와 항목을 선언할 수 있습니다. `access.read`와 `access.write`는 Agent 역할을 허용하며 `"*"`는 전체, 빈 목록은 모두 거부합니다. 읽기 권한을 생략하면 읽을 수 있고 쓰기 권한을 생략하면 읽기 전용입니다. 쓰려면 현재 프리셋에서 플러그인이 활성화되고 Asset에 `"writable": true`가 선언되어야 합니다. `api.Storage.getLibrary("catalog")`에서 허용된 항목을 찾습니다.

`getLibrary("catalog")`로 얻는 공개 지식 카탈로그의 `entries` 스토어는 AssetURL 객체를 키로 사용합니다. 각 레코드에는 `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description`, `writable`이 있습니다. 허용된 콘텐츠를 읽거나 검색하거나 편집하려면 항목의 `assetUrl` 객체를 직접 전달하세요. `library` 필드는 항목이 속한 Library의 인덱스 Asset을 가리킵니다.

`searchCache`는 검색에 쓰는 Room 또는 프리셋 범위를 유지하며 Agent와 플러그인에는 읽기 전용입니다. `await api.Library.read(await api.Storage.getLibrary("searchCache"))`로 열고, `queries`는 검색어별 전체 결과 레코드를, `pages`는 WebURL별 전체 페이지 레코드를 보관합니다. 각 레코드의 `assetUrl`은 해당 조사 Asset을 가리킵니다. 예전 `research` 주소도 읽기 전용으로 사용할 수 있습니다. 새 검색 결과는 호스트가 표준 Library 트랜잭션으로 기록합니다.

후속 지시는 `api.Communications.sendMessage`의 `to`에 하위 에이전트 ID를 넣어 전달합니다. 채팅 메시지는 현재 허용된 `chatSend`로 보냅니다. `chatSend` 및 `sendMessage`의 선택적 `attachments` 매개변수에는 승인된 `AssetURL[]`를 전달합니다. 예를 들어 `[assetUrl]` 배열의 각 항목은 `{type:"asset",href:...}` 객체이며 수신자에게 읽기 권한을 부여합니다. 본문 `text`는 텍스트로 유지하며 Markdown 링크에는 `assetUrl.href`를 사용합니다.

이전 Room 저장 파일의 문자열 `asset_urls`는 마이그레이션에서 변환됩니다. 공개 메시지 API의 첨부 매개변수에는 AssetURL 객체를 사용합니다.
