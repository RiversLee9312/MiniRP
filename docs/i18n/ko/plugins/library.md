# Library와 컨테이너 파일

`api.Storage.listLibraries()`로 사용할 수 있는 라이브러리와 매개변수형 질의를 확인합니다. 해당 `kind`와 `scope`를 `getLibrary`에 전달해 AssetURL을 얻습니다. 공급자가 감시를 지원하면 `Library.watch(url)`로 확정된 변경을 받고 `read`로 다시 읽습니다. 복원 가능한 Flow는 `Communications.subscribeFlow({flow})`로 Inbox에 전달할 수 있습니다.

Library 범위는 `await using`으로 관리합니다. 읽기는 `api.Library.read(url)`, 편집은 `api.Library.transform(url)`을 사용합니다. 범위를 벗어나면 `await using`이 자동으로 `finish()`를 호출하여 성공한 편집을 확정합니다. Library 작업 실패 시 트랜잭션을 롤백합니다. URL은 `api.Storage.getLibrary(kind, scope)` 또는 문서 참조에서 얻습니다. 호스트는 사용할 때마다 권한을 다시 확인합니다.

매뉴얼의 `index` 스토어에 있는 `root` 레코드에는 각 주제의 `key`, `title`, `sections`, `assetUrl: AssetURL`이 있습니다. `topics` 스토어는 주제를 텍스트 키로 식별하며 `text`와 `assetUrl: AssetURL`을 담습니다.

`getLibrary("catalog")`로 얻는 공개 지식 카탈로그의 `entries` 스토어는 AssetURL 객체를 키로 사용합니다. 각 레코드에는 `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description`, `writable`이 있습니다. 허용된 콘텐츠를 읽거나 검색하거나 편집하려면 항목의 `assetUrl` 객체를 직접 전달하세요. `library` 필드는 항목이 속한 Library의 인덱스 Asset을 가리킵니다.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        await using edit = await api.Library.transform(asset)
        if (edit.version === 0) {
            const schema = await edit.upgrade(1)
            await schema.createStore("notes", { keyPath: "id" })
            await schema.createIndex("notes", "title", "title", { unique: true })
        }
        const notes = edit.store("notes")
        await notes.put({ id: "today", title: "Night sky", body: "The first star" })
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL`은 저장소 컨테이너를, `PathURL`은 파일 또는 디렉터리를 식별합니다. 둘 다 원래 소유자에게 속합니다. 패키지 이름과 서명 인증서가 플러그인의 식별 정보입니다.
- `getDirectory(container, "")`는 루트 PathURL을 반환하고 `stat(path)`는 파일 또는 디렉터리를 확인합니다. `rename(path, newName)`은 같은 부모 안에서 이름을 바꾸며 `move`의 잠금 및 충돌 규칙을 따릅니다. 루트와 관리 파일은 이름을 바꿀 수 없습니다.
- `api.ContainerFS.open`은 기본적으로 읽기 전용입니다. 쓰기 핸들이 열려 있는 동안에는 같은 파일을 다른 읽기 또는 쓰기 핸들로 열 수 없습니다. 호출이 끝나면 호스트는 남은 핸들을 해제하고 커밋되지 않은 트랜잭션을 중단합니다.
- `api.Assets.openRead`는 읽기 가능한 바이트 스트림을 제공하고 `api.Assets.openWrite`는 쓰기 가능한 바이트 스트림을 반환합니다. 닫을 때 원자적으로 교체합니다. 데이터베이스가 열려 있는 동안 직접 파일에 쓰지 마세요.
- 다른 플러그인에 리소스를 공유하려면 `api.Assets.grant(asset, packageName, ["read"])`에서 반환된 URL을 사용합니다. 권한은 발급 시 해당 프리셋에서만 유효합니다. 호스트는 접근할 때마다 원래 소유자, 중간 재위임자, 수신자의 서명 식별 정보, 활성 상태, 프리셋 범위를 확인합니다. 재위임하려면 `ownership`과 위임할 모든 권한을 보유해야 합니다. 권한을 철회하면 이후 재위임된 권한도 철회됩니다. 수신자에게 알리기 전에 쓰기 핸들을 닫으세요.
- `store.iterate(range, direction)`은 비동기 반복자를 반환합니다. 인덱스는 `unique`와 `multiEntry`를 지원합니다. 문자열 필드는 자동으로 FTS5에 인덱싱하며 3자 미만인 쿼리는 짧은 문자열 일치를 사용합니다. 벡터 인덱스에 `dimensions`를 명시하고 `index.nearest(vector, limit)`로 정확한 코사인 유사도 검색을 실행합니다.
- `LibraryKey`는 문자열, 숫자, 표준 `TypedURL<URLType>` 객체와 `["entry", assetUrl]`처럼 이 값들이 포함된 복합 배열 키를 지원합니다. 읽기, 쓰기, 범위 경계(`only`, `lower`, `upper`), 커서는 같은 키 유형을 사용합니다. URL 키는 객체로 전달하고 커서에서 받은 `key`와 `primaryKey`를 이후 조회에 재사용할 수 있습니다. 개별 Library는 키 유형을 제한할 수 있습니다.
- 하나의 읽기/쓰기 트랜잭션에서 행을 삭제하려면 `for await (const row of store.iterate()) await store.delete(row.primaryKey)`를 사용하세요. 인덱스 커서는 인덱스 키와 기본 키를 함께 사용해 이어서 읽으므로 현재 행을 삭제해도 다음 행을 건너뛰지 않습니다. 인덱스 키를 변경해 행을 아직 읽지 않은 범위로 옮기면 다시 나타날 수 있습니다.

## 확정된 변경 구독

접근이 허용된 `memory`와 현재 세션의 `history`에서는 변경 사항과 해당 Inbox 알림이 한 트랜잭션에 저장됩니다. 알림으로 에이전트를 깨울 수 있으며 같은 세션을 다시 열면 전달이 이어집니다.

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 알림과 `api.Communications.inboxStatus()`의 구독 항목은 Library 소스를 `{type:"library", url:AssetURL}`로 표시합니다. `source.type === "library"`이면 `source.url`을 `api.Library.read`에 바로 전달합니다.

이전 기록을 가져올 때 과거 알림은 전송되지 않습니다. 기록 알림으로 생성된 에이전트 응답은 기록에서 읽거나 실시간 Flow로 관찰할 수 있습니다. 같은 기록 구독에는 응답 알림을 다시 보내지 않아 반복해서 깨우는 일을 막습니다.

`world`와 `facts`, 방 범위의 `research`는 현재 접근 권한이 있는 방을 관찰합니다. 프리셋 범위의 `research`와 `knowledge`는 현재 접근 권한이 있는 프리셋 리소스를 관찰합니다. 같은 세션을 다시 열면 구독이 복원되고 관련 변경이 확정된 뒤 `invalidate`를 보냅니다. 아직 캐시에 저장되지 않은 조사 초안은 알림을 생성하지 않습니다. 각 방 또는 프리셋 관찰 소스에는 변경 리비전 최근 64개가 보관됩니다. 알림을 받으면 `await using`과 `Library.read`로 현재 레코드를 읽습니다.

`chats` Library도 `Library.watch(url)`의 영속 구독을 지원합니다. 디렉터리 및 관리 뷰는 호출자가 볼 수 있는 채팅 목록과 멤버십의 변경을 관찰합니다. `history` 뷰는 특정 Chat UUID의 허용된 기록도 관찰합니다. `current:true`를 사용해도 반환된 URL은 그때 선택한 Chat으로 고정됩니다. `query`, `before`, `limit`은 읽기에만 영향을 줍니다. 알림은 허용된 프로젝션의 확정 리비전을 전달하므로 다른 사람의 비공개 채팅과 참여 전 읽을 수 없던 메시지는 보호됩니다. 권한, 멤버십 또는 허용된 역할을 잃으면 구독이 무효가 됩니다. 다시 참여한 뒤에는 새로 구독해야 합니다. 권한이 유지된 구독은 같은 세션을 다시 열 때 리비전을 따라잡습니다. 분기는 관찰 등록을 상속하지 않습니다.

다른 프로젝션은 `Storage.listLibraries()`의 `watch` 모드와 공급자 기능, 현재 권한을 확인하세요. Inbox 구독은 복원 가능한 소스만 지원합니다.

## 텍스트 임베딩과 벡터 인덱스

모델 설정에서 텍스트 임베딩에 OpenAI 호환 제공업체와 모델을 별도로 지정합니다. 기본값은 꺼짐이며 두 할당 모드에서 동일한 설정을 공유합니다. 명시적으로 호출할 때만 지정한 텍스트를 제공업체에 보냅니다. 플러그인은 `model` 권한을 선언해야 합니다. Agent는 `await api.Library.embed(text)`를 사용합니다.

```ts
const vector = await api.Library.embed("항구의 조수")
await using db = await api.Library.read(asset)
return await db.store("notes").index("similarity").nearest(vector, 5)
```

업그레이드 트랜잭션에서 `schema.createIndex("notes", "similarity", "vector", {dimensions: vector.length})`로 인덱스를 만들고 각 레코드에 `vector` 필드를 씁니다. 임베딩 네트워크 요청은 트랜잭션 밖에서 기다립니다. 임베딩 모델을 변경하면 기존 레코드의 벡터를 다시 생성한 뒤 같은 모델로 검색합니다.

## Linux 작업 컨테이너

작업 컨테이너는 Alpine Linux 3.25 ARM64(`aarch64`)를 사용합니다. 업그레이드 시 기존 파일, 체크포인트 및 분기가 보존됩니다. 이전 x86-64 ELF, Python 네이티브 확장 및 npm 네이티브 종속성은 필요할 때 Linux ARM64용으로 다시 빌드하세요.

`workspace.execute`를 선언한 서명 플러그인은 작업 컨테이너가 있는 Agent가 Action을 호출하는 동안 해당 컨테이너에 접근할 수 있습니다. 이 권한은 Linux 작업 디렉터리 전체와 명령 실행을 포함합니다. 신뢰할 수 있는 플러그인에만 부여하세요. 미리 보기, 일반 백그라운드 알림, 작업 컨테이너가 없는 세션에서는 명령을 실행할 수 없습니다. 플러그인 비공개 저장소의 ContainerURL로도 실행할 수 없습니다.

`Workspace.shell(input)`은 현재 실행에서 결과를 기다립니다. 백그라운드 작업은 `Workspace.startShell(input)`으로 시작하고 반환된 `id`를 `watchShell({id})` 또는 `waitShell({id})`에 전달합니다. 에이전트는 `Communications.subscribeFlow({flow})`로 세션 Inbox에 Flow를 구독할 수 있습니다. 수집을 끝내면 리더가 해제됩니다. 작업 취소는 `cancelShell({id})`를 사용합니다. 출력 AssetURL에는 리소스 권한이 적용됩니다.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await ReadableStream.from([await api.Text.encode("done")]).pipeTo(await api.Assets.openWrite(asset))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS는 `/workspace` 아래의 일반 파일과 디렉터리에 상대 경로로 접근하며 범위 밖의 경로와 심볼릭 링크를 거부합니다. 파일을 열 당시 버전의 스냅샷으로 읽습니다. 쓰기 또는 Library 트랜잭션 커밋이 끝나면 셸에서 결과를 볼 수 있습니다. 셸이 파일을 수정한 경우 기존 핸들을 닫고 다시 열어 변경 사항을 병합한 뒤 재시도하세요. 읽기 핸들은 여러 개 열 수 있으며 쓰기에는 배타 접근이 필요합니다. 한 번에 파일을 최대 128 MiB 전송할 수 있습니다. 작업 컨테이너 파일에는 `ownership`을 요청할 수 없고 직접 재위임할 수 없습니다.

작업 컨테이너 URL은 현재 호출 컨텍스트에 따라 전달됩니다. 플러그인 데이터에 저장해도 실행 권한은 연장되지 않습니다. 호출되는 서비스마다 실행 권한을 따로 선언해야 합니다.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · **한국어** · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
