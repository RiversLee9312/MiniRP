# Library와 컨테이너 파일

Library마다 SQLite 파일이 하나씩 있습니다. 서명 패키지의 문서와 템플릿에는 `application/vnd.sqlite3`를 사용합니다. 플러그인은 읽기 권한이 있는 AssetURL을 `api.Library.openDB(url)`에 전달해 읽기 전용 스냅샷을 열 수 있습니다. 패키지 템플릿은 `template` 저장소의 `root` 레코드에 있습니다. 읽은 뒤 `await db.close()`를 호출합니다. 버전 업그레이드와 쓰기 트랜잭션에는 쓰기 가능한 파일 핸들이 필요합니다.

다음 예는 플러그인의 비공개 디렉터리에 레코드 하나를 저장합니다. 오브젝트 저장소와 인덱스는 `upgrade`로 버전을 올릴 때만 추가하거나 삭제할 수 있습니다. `db.transaction`은 트랜잭션을 동기적으로 반환합니다. 작업 후 `tx.done`을 기다려 자동 커밋을 확인하고 명시적으로 롤백하려면 `tx.abort()`를 호출합니다.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const db = await api.Library.openDB(asset, 1, {
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            const tx = db.transaction("notes", "readwrite")
            const notes = tx.store
            await notes.put({ id: "today", title: "밤하늘", body: "첫 번째 별" })
            const results = await notes.search("첫 번째")
            await tx.done
            return results
        } finally { await db.close() }
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL`은 저장소 컨테이너를, `PathURL`은 파일 또는 디렉터리를 식별합니다. 둘 다 원래 소유자에게 속합니다. 패키지 이름과 서명 인증서가 플러그인의 식별 정보입니다.
- `getDirectory(container, "")`는 루트 PathURL을 반환하고 `stat(path)`는 파일 또는 디렉터리를 확인합니다. `rename(path, newName)`은 같은 부모 안에서 이름을 바꾸며 `move`의 잠금 및 충돌 규칙을 따릅니다. 루트와 관리 파일은 이름을 바꿀 수 없습니다.
- `api.ContainerFS.open`은 기본적으로 읽기 전용입니다. 쓰기 핸들이 열려 있는 동안에는 같은 파일을 다른 읽기 또는 쓰기 핸들로 열 수 없습니다. 호출이 끝나면 호스트는 남은 핸들을 해제하고 커밋되지 않은 트랜잭션을 중단합니다.
- `api.Assets.open`은 바이트 스트림을 제공합니다. `api.Assets.write`는 Blob, ArrayBuffer, Uint8Array 또는 바이트 스트림을 받아 완료 시 파일을 원자적으로 교체합니다. 데이터베이스가 열린 동안 파일에 직접 쓰지 마세요.
- 다른 플러그인에 리소스를 공유하려면 `api.Assets.grant(asset, packageName, ["read"])`에서 반환된 URL을 사용합니다. 권한은 발급 시 해당 프리셋에서만 유효합니다. 호스트는 접근할 때마다 원래 소유자, 중간 재위임자, 수신자의 서명 식별 정보, 활성 상태, 프리셋 범위를 확인합니다. 재위임하려면 `ownership`과 위임할 모든 권한을 보유해야 합니다. 권한을 철회하면 이후 재위임된 권한도 철회됩니다. 수신자에게 알리기 전에 쓰기 핸들을 닫으세요.
- `store.iterate(range, direction)`은 비동기 반복자를 반환합니다. 인덱스는 `unique`와 `multiEntry`를 지원합니다. 문자열 필드는 자동으로 FTS5에 인덱싱하며 3자 미만인 쿼리는 짧은 문자열 일치를 사용합니다. 벡터 인덱스에 `dimensions`를 명시하고 `index.nearest(vector, limit)`로 정확한 코사인 유사도 검색을 실행합니다.
- 하나의 읽기/쓰기 트랜잭션에서 행을 삭제하려면 `for await (const row of store.iterate()) await store.delete(row.primaryKey)`를 사용하세요. 인덱스 커서는 인덱스 키와 기본 키를 함께 사용해 이어서 읽으므로 현재 행을 삭제해도 다음 행을 건너뛰지 않습니다. 인덱스 키를 변경해 행을 아직 읽지 않은 범위로 옮기면 다시 나타날 수 있습니다.

## 텍스트 임베딩과 벡터 인덱스

모델 설정에서 텍스트 임베딩에 OpenAI 호환 제공업체와 모델을 별도로 지정합니다. 기본값은 꺼짐이며 두 할당 모드에서 동일한 설정을 공유합니다. 명시적으로 호출할 때만 지정한 텍스트를 제공업체에 보냅니다. 플러그인은 `model` 권한을 선언해야 합니다. Agent는 `await api.Library.embed(text)`를 사용합니다.

```ts
const vector = await api.Library.embed("항구의 조수")
const tx = db.transaction("notes", "readonly")
const results = await tx.store.index("similarity").nearest(vector, 5)
await tx.done
```

업그레이드 트랜잭션에서 `store.createIndex("similarity", "vector", {dimensions: vector.length})`로 인덱스를 만들고 각 레코드에 `vector` 필드를 씁니다. 임베딩 네트워크 요청은 트랜잭션 밖에서 기다립니다. 임베딩 모델을 변경하면 기존 레코드의 벡터를 다시 생성한 뒤 같은 모델로 검색합니다.

## Linux 작업 컨테이너

`workspace.execute`를 선언한 서명 플러그인은 작업 컨테이너가 있는 Agent가 Action을 호출하는 동안 해당 컨테이너에 접근할 수 있습니다. 이 권한은 Linux 작업 디렉터리 전체와 명령 실행을 포함합니다. 신뢰할 수 있는 플러그인에만 부여하세요. 미리 보기, 일반 백그라운드 알림, 작업 컨테이너가 없는 세션에서는 명령을 실행할 수 없습니다. 플러그인 비공개 저장소의 ContainerURL로도 실행할 수 없습니다.

호스트가 현재 호출에 맞는 작업 공간을 선택합니다. 플러그인과 Agent는 `command`와 선택 필드인 `seconds`, `memoryMiB`, `async`를 한 객체에 담아 전달합니다. 동기 실행 결과에는 `exitCode`와 `output`이 포함됩니다. 백그라운드 작업은 `status`, `dbKey`, `assetUrl`을 반환합니다. 파일 작업에만 ContainerURL이 필요합니다. `await api.Workspace.waitShell({dbKey: job.dbKey})`로 같은 세션의 작업이 끝날 때까지 기다리고 최종 상태와 출력 Asset URL을 확인합니다.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await api.Assets.write(asset, await api.Text.encode("done"))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS는 `/workspace` 아래의 일반 파일과 디렉터리에 상대 경로로 접근하며 범위 밖의 경로와 심볼릭 링크를 거부합니다. 파일을 열 당시 버전의 스냅샷으로 읽습니다. 쓰기 또는 Library 트랜잭션 커밋이 끝나면 셸에서 결과를 볼 수 있습니다. 셸이 파일을 수정한 경우 기존 핸들을 닫고 다시 열어 변경 사항을 병합한 뒤 재시도하세요. 읽기 핸들은 여러 개 열 수 있으며 쓰기에는 배타 접근이 필요합니다. 한 번에 파일을 최대 128 MiB 전송할 수 있습니다. 작업 컨테이너 파일에는 `ownership`을 요청할 수 없고 직접 재위임할 수 없습니다.

작업 컨테이너 URL은 현재 호출 컨텍스트에 따라 전달됩니다. 플러그인 데이터에 저장해도 실행 권한은 연장되지 않습니다. 호출되는 서비스마다 실행 권한을 따로 선언해야 합니다.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · **한국어** · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
