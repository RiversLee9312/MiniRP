<a id="topic-1"></a>

# Actions, Assets 및 플랫폼 I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · **한국어** · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

플러그인은 Action URL을 호출 진입점으로, Asset URL을 리소스 참조로 제공합니다. Skill이 모델에 공개하는 도구는 선언된 Action URL을 참조할 수 있습니다. 플러그인이 URL을 직접 호출하면 일반 Action 권한을 적용합니다.

<a id="topic-2"></a>

## Actions

- Hook URL은 `minirp://hooks/<packageName>/<id>`입니다.
- 이벤트 소스 URL은 `minirp://hooks/<packageName>/<id>`입니다. 선언한 패키지만 발행할 수 있습니다.

MiniRP는 `minirp://` URL을 생성합니다. 기존 서명 패키지의 `minichat://` 주소도 유효하며 Actions는 두 표기 모두 같은 이벤트 소스에 매칭합니다. 서드파티 패키지는 여전히 `packageName` 및 인증서로 식별합니다.
- 구독자와 호출 대상은 각자의 권한을 사용합니다. 호스트가 `event.sender`에 호출한 패키지 이름을 넣습니다. `event.url`는 이번 Hook 또는 이벤트 소스 URL이며 `event.name`는 각각 `actions.invoke` 또는 `actions.publish`입니다.
- 바이너리는 `event.assets`의 이름 있는 URL 참조로 전달합니다. 수신자가 URL을 열 때 수신자 자격으로 접근 권한을 확인합니다. 일반 JSON Hook 인수는 각 호스트의 이벤트 구조를 따릅니다.

| API | 인수 및 결과 |
| --- | --- |
| `actions.invoke({url, assets?})` | 자신 또는 다른 플러그인이 선언한 Hook을 실행합니다. `{accepted:true}`는 대기열에 접수했음을 나타냅니다. 대상 사용 불가, 잘못된 URL, 리소스 권한 부족, 큐가 가득 찬 경우에는 거부합니다. |
| `actions.publish({url, assets?})` | 자신이 선언한 이벤트를 발행합니다. `{accepted:true, subscribers}`를 반환하며 수치는 큐에 등록한 구독자 수입니다. |
| `actions.publishOutput({text, name?, mime?})` | Skill 도구의 Action에서 텍스트 결과를 게시합니다. 유니코드 코드 포인트 8192개 이하면 `{output}`, 초과하면 `{asset_url, size, instruction}`를 반환합니다. 기본 파일명은 `tool-output.txt`, 타입은 `text/plain`입니다. |
| `assets` 인수 | `{report:"minirp://assets/com.example.notes/report"}` 형식으로 호출당 이름 있는 URL을 최대 16개 전달합니다. |
| 플랫폼 Action | 내장 설정에서 `minirp://hooks/minirp.app/language`, `providers`, `models`, `plugins`를 열 수 있습니다. 라우팅은 클라이언트가 담당합니다. |

Actions는 비동기 전달 방식입니다. 응답이 필요하면 두 번째 Hook 또는 이벤트 소스를 프로토콜에 정하고 데이터 Asset을 먼저 게시한 뒤 수신자에게 URL을 전달합니다. 중첩 전달은 최대 8단계입니다.

<a id="topic-3"></a>

### 긴 도구 출력

페이지 본문, 명령 로그, 생성한 보고서를 `api.actions.publishOutput`에 전달합니다. 반환값은 종료 코드, 제목, 출처 URL 등 요약 필드와 합칠 수 있습니다. 임시 Asset은 전체 UTF-8 내용을 최대 128 MiB까지 보관하며 해당 에이전트 세션만 읽을 수 있고 7일 후 호스트가 회수합니다. 에이전트는 `assets`로 내용을 찾거나 답변에 다운로드 링크를 제공할 수 있습니다. 공유된 링크에는 게시 당시 파일 버전이 유지됩니다.

```js
return {
  source: page.url,
  ...await api.actions.publishOutput({
    text: page.markdown,
    name: "webpage.md",
    mime: "text/markdown",
  }),
};
```

백그라운드 작업은 허가된 출력 Asset URL과 `db_key`를 먼저 반환할 수 있습니다. `running`, `failed`, `success`로 상태를 표현하고 출력을 쓴 뒤 상태를 갱신합니다. 에이전트는 `db_watch`로 키를 구독하고 `db_read`로 현재 상태를 읽습니다. 플러그인 고유의 진행도는 Skill의 `stateEntries`에 항목을 선언하면 감시 가능한 세션 DB 프로젝션을 얻습니다.

<a id="topic-4"></a>

## Assets

Asset URL은 `minirp://assets/<packageName>/<id>`입니다. 매니페스트의 각 항목에는 `id`, `type`, `mimeType` 및 선택 사항인 `accessibility`를 지정합니다.

- `type: "file"`에 ZIP 내부의 `path`를 지정합니다. 호스트는 서명을 검증한 항목을 읽으며 URL을 파일 경로로 해석하지 않습니다. 경로는 ASCII 영숫자, 점, 하이픈, 밑줄 및 구분자 `/`만 사용하고 각 세그먼트는 비워 둘 수 없습니다.
- `type: "dynamic"`에는 자기 패키지의 Actions `handler` URL을 지정합니다. 핸들러가 받는 `asset.requested`에는 `url`, `request` (읽기 인수), `sender` (호출 패키지 이름 또는 호스트의 `null`), 첨부 미리보기 요청의 `attachment`가 포함됩니다. `Uint8Array`, `ReadableStream<Uint8Array>` 또는 해당 Promise를 반환합니다.
- 기본값 `private`는 소유 플러그인과 호스트만 접근할 수 있습니다. `protected`는 동일한 X.509 인증서로 서명한 패키지도 허용하고 `public`는 다른 플러그인도 읽을 수 있습니다. 같은 패키지명, 인증서 주체 또는 공개 키로 동일한 인증서 지문 검증을 대신할 수 없습니다.

<a id="topic-5"></a>

### Asset 변경 구독

Asset 선언에서 `listenable: true`를 설정하고 `changeEvent`가 자기 패키지의 `actions.events`에 선언된 Event URL을 가리키게 합니다. Asset마다 독립적인 변경 이벤트 소스를 사용합니다. 구독자는 `actions.subscriptions`에서 해당 Event URL을 자신의 Hook URL에 연결합니다. 소유자도 같은 방식으로 구독할 수 있습니다.

```json
{
  "actions": {
    "events": ["notes-changed"],
    "handlers": { "refresh": "refresh" },
    "subscriptions": {
      "minirp://hooks/com.example.notes/notes-changed": "minirp://hooks/com.example.notes/refresh"
    }
  },
  "assets": [{
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": "minirp://hooks/com.example.notes/notes-changed"
  }]
}
```

쓰기 가능한 Asset의 새 버전이 커밋되면 호스트가 `asset.changed`를 전달합니다. 동적 Asset 소유자는 데이터를 갱신한 뒤 `await api.assets.notifyChanged(api.assets.url("summary"))`를 호출할 수 있습니다. 수동 알림은 선언된 동적 Asset만 가능하며 이 이벤트 소스의 이벤트는 호스트가 생성합니다.

Hook은 `url`, `source`, `sender`, `assets.asset` 및 `reason`를 받습니다. 쓰기 원인은 `write`이며 새 내용의 `size`가 포함됩니다. 동적 알림의 원인은 `invalidate`입니다. 이벤트에 포함된 리소스 URL을 읽으면 해당 프리셋의 현재 내용을 얻습니다. 변경 당시 프리셋과 언어로 그 프리셋의 읽기 권한을 가진 구독자에게만 전달합니다. 한정된 큐가 가득 차면 해당 구독자를 건너뜁니다. `notifyChanged`는 큐에 등록된 구독자 수를 반환합니다.

<a id="topic-6"></a>

### 동적 텍스트 게시 및 읽기

예제의 `com.example.notes`를 매니페스트의 `packageName`로 바꿉니다. `actions.handlers`에 `"summary": "summary"`를 선언한 뒤 다음 `assets` 선언을 추가합니다.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/com.example.notes/summary"}
```

진입점에 핸들러를 등록합니다. 호스트는 `api`를 두 번째 인수로 전달합니다. 보조 모듈은 `api`를 인수로 받을 수 있습니다.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.text.encode("Ready");
    },
};
```

배포 후 담당 PluginAgent가 `assets`를 활성화하고 `grep`로 `minirp://assets/com.example.notes/summary`를 열어 `Ready`와 대조합니다. 읽을 때 현재 프리셋에 설치된 리소스 핸들러를 실행합니다. 프로젝트 자체 검사는 이 프로젝트가 설치한 공개 리소스에만 접근할 수 있습니다.

| API | 인수 및 결과 |
| --- | --- |
| `assets.url(id)` | 자기 패키지 리소스의 URL을 동기 생성합니다. ID 구문이 잘못되면 예외를 던집니다. |
| `assets.open(url, options?)` | `{mimeType, length, body}`를 반환합니다. 길이를 모르면 `null` 이고 `body`는 WHATWG 읽기 가능 바이트 스트림입니다. 기본 reader, BYOB reader, 비동기 반복, 취소를 지원하며 소비·해제·취소는 호출자가 담당합니다. |
| `assets.read(url, options?)` | `{mimeType, bytes:Uint8Array}`를 반환합니다. 작은 리소스용으로 최대 8 MiB를 읽습니다. 더 큰 리소스는 `open`를 사용하세요. |

에이전트는 허가된 Asset URL을 스킬 도구에 전달할 수 있습니다. 이때 `assets.open`와 `assets.read`는 이번 호출 인수에 전달된 워크스페이스 첨부와 다른 도구의 리소스도 열 수 있습니다. 호스트가 열 때 원래 권한을 다시 확인합니다. 전달 방식은 [스킬 문서](skills-settings.md)를 참고하세요.

Markdown 답변에 허가된 Asset 링크를 넣으면 누를 때 시스템 저장 창이 열립니다. OpenUI의 `Link` 및 `@OpenUrl`도 같은 방식으로 다운로드를 지원하고 `Image`는 PNG, JPEG, GIF, WebP, AVIF 등의 래스터 이미지를 로드합니다. 읽기 범위는 해당 답변 또는 카드로 제한됩니다. 세션에서 만든 파일과 공유한 파일 버전은 Room 또는 저장 파일과 함께 내보냅니다.

`search`와 `search-full`는 수집한 페이지와 검색 항목에 비공개 Asset URL을 제공합니다. 본문은 Markdown, 항목은 JSON이며 둘 다 `assets`로 보거나 편집할 수 있습니다. 현재 세션은 도구 결과에서 권한을 얻고 분기에서는 스냅샷에 맞는 버전을 사용합니다. 임시 후보는 조사 턴에만 사용하며 캐시된 리소스는 Room이나 프리셋 저장 파일과 함께 내보냅니다. 호스트는 본문을 콘텐츠 해시로 저장해 가져올 때 검증합니다.

<a id="topic-7"></a>

## 프리셋 채팅 배경

프리셋 소유의 서명된 플러그인에 이미지, GIF 또는 짧은 동영상을 Asset으로 선언합니다. 매니페스트의 `presetId`는 프리셋 UUID와 일치하고 플러그인의 범위에 해당 프리셋이 포함되어야 합니다. 프리셋 에이전트는 `preset-editing`의 `list_chat_backgrounds`로 리소스를 찾고 `configure_chat_appearance`로 배경을 구성합니다. 일반적인 형식은 PNG, JPEG, WebP, GIF, MP4, WebM이며 동영상은 음소거로 반복합니다.

프리셋은 `appearance`에 저장됩니다. `background_url`는 선언된 Asset URL, `background_blur`는 기본적으로 켜져 있으며 `theme_color`는 `#RRGGBB`로 배경에서 추출한 테마 색을 덮어쓸 수 있습니다. 움짤과 동영상은 미리보기 프레임에서 색을 추출해 재생 중에는 유지합니다. `background_url` 또는 `theme_color`에 빈 문자열을 전달하면 해당 설정을 지웁니다. Android 12 이상은 배경 흐림을 지원합니다. 채팅은 밝은·어두운 테마에 따라 배경 밝기도 조절합니다. 배경 리소스는 소유 플러그인과 함께 내보냅니다.

기본 Asset에 `backgroundVariants`를 추가하고 `square`, `landscape`, `portrait`에 같은 플러그인의 Asset ID를 지정해 화면 비율별 배경을 설정할 수 있습니다. 세 비율은 필요에 따라 지정합니다. 사용 가능한 영역에 따라 전환하고 가로·세로가 비슷하면 정사각형, 해당 항목이 없으면 기본 Asset을 사용합니다. `list_chat_backgrounds`는 기본 Asset 아래 `variants`에 비율별 URL을 나열합니다. `background_url`에는 항상 기본 Asset URL을 저장하고 참조 파일은 플러그인에 포함합니다.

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

- `api.assets.describe(url)`는 허가된 리소스의 MIME 타입, 출처, 이름 및 알려진 크기를 반환합니다.
- `await api.text.encode(text, {encoding?})`는 `Uint8Array`를, `await api.text.decode(bytes, {encoding?})`는 문자열을 반환합니다. `.trim()` 같은 문자열 메서드를 쓰기 전에 Promise를 기다리세요. UTF-8, UTF-16LE, UTF-16BE를 지원하며 1회 최대 64 KiB이고 잘못된 문자 시퀀스는 오류입니다. `await api.text.read(url, {encoding?, offset?, length?})`로 텍스트를 나누어 읽으며 첨부 핸들러가 추출한 텍스트를 우선합니다. 파일은 BOM으로 인코딩을 선택할 수 있습니다.
- `api.image.metadata(url)`는 크기와 알려진 형식 정보를 조회합니다. `api.image.decode(url)`는 `AssetBody`와 함께 `width`, `height`, `pixel_format:"rgba8"`를 반환합니다. 스트림은 행 순서의 RGBA 바이트입니다. `api.image.encode(url, {format?, quality?})`는 원본 이미지를 PNG, JPEG 또는 WebP로 인코딩합니다. 디코딩 및 재인코딩 시 긴 변은 최대 2048픽셀입니다.
- `api.media.videoMetadata(url)`는 동영상 속성을 조회하고 `api.media.decodeFrame(url, {start_ms?})`는 PNG를 출력합니다. `api.media.decodeAudio(url, {start_ms?, duration_ms?})`는 오디오나 동영상 음성 트랙의 한 구간을 PCM WAV로 읽습니다. `api.media.encodeAudio`도 같은 구간을 PCM WAV로 내보내며 `api.media.encodeVideo`는 같은 시간 인수로 H.264/AAC MP4를 출력합니다. 구간은 기본 10초, 최대 30초입니다.
- `api.pdf.metadata(url)`는 페이지 수 등 문서 정보를 조회합니다. `api.pdf.renderPage(url, {page?})`는 1부터 세는 페이지 번호로 한 페이지를 PNG로 렌더링하고 `api.pdf.createPage(imageUrl)`는 이미지 한 장으로 단일 페이지 PDF를 만듭니다.

결과는 현재 호출 안에서 소비할 수 있는 `AssetBody`입니다. 동적 Asset 핸들러가 `body`를 반환하면 스킬 도구는 `returnType: "asset-url"`로 해당 URL을 반환할 수 있습니다. Android는 시스템 이미지·오디오·PDF API를 사용하고 MP4 변환에는 Media3 Transformer를 사용합니다. 데스크톱은 PATH의 FFmpeg, Poppler 및 PDF 생성용 `img2pdf`를 사용합니다. 변환에도 Asset 접근, 파일 크기, 시간, 플러그인 호출 제한을 적용합니다.

`image.preview`, `media.decodeFrame`, `pdf.renderPage`는 선택 사항인 `viewport`를 받고 원본 크기와 실제 출력 크기를 반환합니다. Android는 영역 디코딩과 PDF 부분 렌더링을, 데스크톱은 FFmpeg 자르기와 Poppler 렌더링을 사용합니다. [Android 영역 디코딩](https://developer.android.com/reference/android/graphics/BitmapRegionDecoder) · [Android PDF 부분 렌더링](https://developer.android.com/reference/android/graphics/pdf/PdfRenderer.Page) · [FFmpeg crop 필터](https://ffmpeg.org/ffmpeg-filters.html#crop)

언어 경계를 넘어 원시 바이트를 전달할 때는 1회 최대 64 KiB이며 TypedArray의 뷰 범위를 유지합니다. 동적 생성은 최대 128 MiB, `options` 직렬화 크기는 8 KiB, 호출당 열린 스트림은 16개, Asset 중첩은 8단계까지입니다. 핸들은 읽지 않아도 연 지 5분 후 자동으로 닫히며 자리를 반납합니다. 소유 플러그인이 업데이트되거나 삭제되면 호스트가 앱이 열었던 기존 핸들을 철회합니다.
<a id="topic-9"></a>

## HTTP, Picker 및 첨부

| API | 권한 | 인수 및 결과 |
| --- | --- | --- |
| `http.request` | `http` | `{url,method?,headers?,body?,timeout_ms?}` → `{status,headers,body}`. GET, HEAD, POST, PUT, PATCH, DELETE를 지원하며 기본은 GET입니다. 요청 본문은 256 Ki자, UTF-8 응답 본문은 1 MiB, 타임아웃은 1~30초(기본 15초)입니다. 3xx 응답도 그대로 반환합니다. |
| `picker.media` | `picker` | `{type?}`. 타입은 `image`, `video` 또는 `both`입니다. Android는 시스템 Photo Picker를 사용합니다. |
| `picker.file` | `picker` | `{mimeTypes?}`. 구체적인 MIME 또는 와일드카드 타입을 지원합니다. Android는 시스템 문서 선택기, 데스크톱 대화형 모드는 파일 선택기를 사용합니다. |
| `attachments.open` | 현재 호출의 파일 권한 | `{id}` → `assets.open`와 같은 스트림 구조. 사용자 선택 또는 첨부 처리 이벤트가 허가한 파일만 열 수 있습니다. MIME 메타데이터는 Picker나 첨부 이벤트가 제공한 타입을 따릅니다. |

Picker는 `{files:[{id,name,mime}]}`를 반환하고 사용자가 취소하면 `files`가 비어 있습니다. CLI stdio 모드는 대화형 선택기를 제공하지 않습니다. 파일 ID는 호스트 참조이며 해당 권한을 받은 호출에서만 열 수 있습니다.

첨부 유형은 `{id,name,mimeTypes,handler,thumbnail?}`를 선언합니다. 핸들러는 `event.attachment`에서 파일을 받고 모델에 최대 64000자의 `{text}`를 반환합니다. 변환된 첨부는 모델 요청에서 텍스트로 표현하며 원본은 대화에 저장합니다. `thumbnail`는 MIME이 PNG, JPEG 또는 WebP인 비공개 이미지 Asset ID입니다. 호스트가 동적 리소스에 첨부 참조를 연결하고 UI는 필요할 때 Asset URL로 가져와 독립적으로 표시합니다.

## 지식 라이브러리

서명된 플러그인은 `libraries`에서 라이브러리를 선언합니다. `asset`과 `entries`는 공개 Asset을 가리킵니다. `access.read`와 `access.write`에 Agent 역할을 지정합니다. `"*"`는 모든 역할이고, 빈 목록은 모든 역할을 제외합니다. 읽기 목록을 생략하면 모두 읽을 수 있고, 쓰기를 생략하면 읽기 전용입니다. 편집하려면 읽기 권한, 현재 프리셋에 대해 활성화된 플러그인, Asset의 `"writable": true` 설정이 필요합니다. `search_library`는 편집 가능 여부를 보여 줍니다. `read_library_entry`로 읽고 `write_library_entry`로 수정하며, 긴 글은 `assets`의 `grep`으로 읽을 수 있습니다. `cache_library_research`는 페이지와 검색 결과를 기존 범위에 저장합니다. 세계의 사실은 Room이나 분기에 보존되며 EnvAgent가 프리셋 지식과 함께 편집할 수 있습니다.

추가 지시는 `send_message`의 `to`에 하위 에이전트 ID를 지정해서 보냅니다. 채팅에는 `chat_send`로 게시합니다. 두 도구 모두 `attachments`에 승인된 Asset URL 배열을 받아 수신자에게 읽기 권한을 부여합니다.
