# Library와 컨테이너 파일

`api.Storage.listLibraries()`로 사용할 수 있는 라이브러리와 매개변수형 질의를 확인합니다. 해당 `kind`와 `scope`를 `getLibraryAssetURL`에 전달해 AssetURL을 얻습니다. 공급자가 감시를 지원하면 `Library.watch(url)`로 확정된 변경을 받고 `read`로 다시 읽습니다. 복원 가능한 Flow는 `Communications.subscribeFlow({flow})`로 Inbox에 전달할 수 있습니다.

Library 범위는 `await using`으로 관리합니다. 읽기는 `api.Library.read(url)`, 편집은 `api.Library.modify(url)`을 사용합니다. 범위를 벗어나면 `await using`이 자동으로 `finish()`를 호출하여 성공한 편집을 확정합니다. Library 작업 실패 시 트랜잭션을 롤백합니다. URL은 `api.Storage.getLibraryAssetURL(kind, scope)` 또는 문서 참조에서 얻습니다. 호스트는 사용할 때마다 권한을 다시 확인합니다.

매뉴얼의 `knowledge` 테이블에서 `id`로 장을 찾습니다. 각 행에는 `id`, `title`, `summary`, `content`와 선택 항목인 `order`가 있습니다.

```js
await using manual = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))
const [chapter] = await Selector.where(Selector.key().eq("development")).select(manual.tables.knowledge).result()
return chapter.content
```

`getLibraryAssetURL("catalog", {})`로 얻는 공개 지식 카탈로그의 `entries` 스토어는 AssetURL 객체를 키로 사용합니다. 각 레코드에는 `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description`, `writable`이 있습니다. 허용된 콘텐츠를 읽거나 검색하거나 편집하려면 항목의 `assetUrl` 객체를 직접 전달하세요. `library` 필드는 항목이 속한 Library의 인덱스 Asset을 가리킵니다.

`await api.Storage.getLibraryAssetURL("flows", {})`는 현재 실행에서 볼 수 있는 알림만 담긴 읽기 전용 Library를 반환합니다.

빈 Library는 `Library.init(url, schema)`로 초기화합니다. `Library.upgrade(url)`로 연 트랜잭션에서 `mutableSchema()`의 변경이 코드 순서대로 적용됩니다. 스키마 변경을 커밋할 때 호스트가 버전을 올립니다. `finish()`는 트랜잭션을 커밋하고 `cancel()`은 되돌립니다. 기본 키는 필수이며 고유합니다.

`select`는 지연 평가됩니다. `await selected.result()`로 데이터를 읽습니다. `await transform.apply(selected)`는 즉시 쓰기를 실행하고 대상 항목 수를 반환합니다. `finish()`로 트랜잭션을 커밋합니다.

```js
const rows = [{name:"R1", ohms:100, count:3}, {name:"R2", ohms:220, count:0}]
const r = Selector.itemTemplate(rows)
const inStock = Selector.where(r.ohms.gte(100)).where(r.count.gt(0))
const selected = inStock.orderBy(r.ohms, "asc").offset(0).limit(10).select(rows)
const before = await selected.result()
await Transform.set(r.count, r.count.sub(1)).apply(selected)
await Transform.insert({name:"R3", ohms:330, count:5}).apply(rows)
await Transform.delete().apply(Selector.where(r.count.eq(0)).select(rows))
```

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainerAssetURL("plugin", {})
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const view = await api.Library.read(asset)
        const version = view.schema().version
        await view.finish()
        const allowed = {status:"allowed"} as const
        const text = (unique = false) => ({
            type:"string" as const, optional:false, unique, constraints:null,
            access:{read:allowed, insert:allowed, update:allowed}
        })
        const schema = {version:1, access:{read:allowed, modify:allowed, upgrade:allowed, watch:allowed},
            tables:{notes:{
                primaryKey:"id", fields:{id:text(true), title:text(), body:text()},
                access:{read:allowed, insert:allowed, update:allowed, remove:allowed,
                    removeAll:allowed, rows:Selector.all()},
                indexes:{title:{kind:"key" as const, keyPath:"title", unique:true, multiEntry:false}}
            }}}
        await using edit = version === 0
            ? await api.Library.init(asset, schema)
            : await api.Library.modify(asset)
        const notes = edit.tables.notes
        const today = Selector.where(Selector.key().eq("today")).select(notes)
        const note = {id:"today", title:"Night sky", body:"The first star"}
        if ((await today.result()).length)
            await Transform.set(Selector.value(), note).apply(today)
        else
            await Transform.insert(note).apply(notes)
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL`은 저장소 컨테이너를, `PathURL`은 파일 또는 디렉터리를 식별합니다. 둘 다 원래 소유자에게 속합니다. 패키지 이름과 서명 인증서가 플러그인의 식별 정보입니다.
- PresetAgent는 `PluginDev.projectOpen({id})`로 기존 초안을 열거나 `projectCreate({name})`로 새 초안을 만듭니다. `api.Storage.getContainerAssetURL("pluginDraft", {})`로 현재 프로젝트의 컨테이너를 가져오고 ContainerFS로 `manifest.library`를 열어 `manifest` 스토어의 `root` 키를 읽습니다.
- `getDirectory(container, "")`는 루트 PathURL을 반환하고 `stat(path)`는 파일 또는 디렉터리를 확인합니다. `rename(path, newName)`은 같은 부모 안에서 이름을 바꾸며 `move`의 잠금 및 충돌 규칙을 따릅니다. 루트와 관리 파일은 이름을 바꿀 수 없습니다.
- `api.ContainerFS.open`은 기본적으로 읽기 전용입니다. 쓰기 핸들이 열려 있는 동안에는 같은 파일을 다른 읽기 또는 쓰기 핸들로 열 수 없습니다. 호출이 끝나면 호스트는 남은 핸들을 해제하고 커밋되지 않은 트랜잭션을 중단합니다.
- `api.Assets.openRead`는 읽기 가능한 바이트 스트림을 제공하고 `api.Assets.openWrite`는 쓰기 가능한 바이트 스트림을 반환합니다. 닫을 때 원자적으로 교체합니다. 데이터베이스가 열려 있는 동안 직접 파일에 쓰지 마세요.
- 다른 플러그인에 리소스를 공유하려면 `api.Assets.grant(asset, packageName, ["read"])`에서 반환된 URL을 사용합니다. 권한은 발급 시 해당 프리셋에서만 유효합니다. 호스트는 접근할 때마다 원래 소유자, 중간 재위임자, 수신자의 서명 식별 정보, 활성 상태, 프리셋 범위를 확인합니다. 재위임하려면 `ownership`과 위임할 모든 권한을 보유해야 합니다. 권한을 철회하면 이후 재위임된 권한도 철회됩니다. 수신자에게 알리기 전에 쓰기 핸들을 닫으세요.
- `LibraryKey`는 문자열, 숫자, 유형이 지정된 URL 객체와 `["entry", assetUrl]` 같은 복합 키를 지원합니다. `Selector.key().eq(assetUrl)`에 URL 객체 전체를 전달합니다. 개별 Library는 키 유형을 제한할 수 있습니다.

## 키 범위, 전문 검색, 벡터 쿼리

Library 테이블에서 `result()`를 호출하면 레코드 배열이 반환됩니다. 키로 정확히 조회하면 첫 번째 항목에 레코드가 있으며, 일치하는 키가 없으면 빈 배열이 반환됩니다. 다음 페이지를 읽으려면 마지막 키를 `afterKey`로 전달합니다.

```js
await using db = await api.Library.read(url)
const papers = db.tables.papers
const key = Selector.key()
const value = Selector.value()
const page = await Selector.where(key.gt(afterKey))
    .orderBy(key).limit(20).select(papers).result({key, value})
const matches = await Selector.where(value.matchesText("전자 부품"))
    .limit(20).select(papers).result({key, value})
```

`matchesText`는 레코드의 텍스트 값에서 구문을 검색합니다. 문자열 필드 하나만 검색하려면 `Selector.field("title").matchesText(phrase)`를 사용합니다.

벡터 쿼리를 사용하려면 테이블의 `indexes`에 `semantic: {kind: "vector", keyPath: "embedding", dimensions: 3}`과 같은 인덱스를 추가하고 `embedding`을 `array` 필드로 선언합니다. 코사인 유사도 식으로 필터링하고 정렬하며 점수를 반환할 수 있습니다. 벡터는 선언된 차원과 일치하고 모든 성분이 유한하며 노름이 0이 아니어야 합니다. 인덱스 정의는 `db.schema()`에 포함됩니다.

```js
const score = Selector.field("embedding").cosineSimilarity([1, 0, 0])
const ranked = await Selector.where(score.ne(null))
    .orderBy(score, "desc").limit(10).select(papers).result({key, value, score})
```

## 프리셋과 템플릿 편집(PresetEditing)

`PresetEditing`은 `api.Storage.getContainerAssetURL("preset", {})`으로 현재 프리셋의 컨테이너를 가져옵니다. 컨테이너에는 `preset.library`, `templates/<role>.library`, `catalog.library`만 나열됩니다. 모두 호스트가 관리하는 실제 SQLite Library이며 소유권, 파일 이름, 이름 변경은 호스트가 관리합니다. 원시 바이트는 Assets나 LibraryFile로 직접 노출되지 않고 표준 `api.Library.modify(url)` 또는 `api.Library.read(url)`로 읽고 쓰며 편집할 때마다 파일 핸들을 닫습니다. `preset.library`의 `preset` 스토어와 `templates/<role>.library`의 `template` 스토어는 `"root"` 키로 편집 가능한 작업 버전을 보관하고, 호스트 전용 `runnable` 스토어는 마지막으로 검증된 실행 버전을 보관합니다. 편집 역할은 `runnable`을 볼 수 없고 수정할 수도 없습니다. `catalog.library`는 읽기 전용 `catalog` 스토어(키 `"root"`) 하나만 가지며 호스트가 사용 가능한 템플릿과 설치된 배경에서 `templates`와 `backgrounds` 목록을 만듭니다.

`select`는 지연 평가됩니다. `await selected.result()`로 데이터를 읽습니다. `await transform.apply(selected)`는 즉시 쓰기를 실행하고 대상 항목 수를 반환합니다. `finish()`로 트랜잭션을 커밋합니다.

```js
await using db = await api.Library.modify(url)
const selected = Selector.where(Selector.key().eq("root")).select(db.tables[store])
const [doc] = await selected.result()
update(doc)
await Transform.set(Selector.value(), doc).apply(selected)
await db.finish()
return db.diagnostic
```

프리셋과 템플릿 Library에는 호스트가 고정한 결합 권한이 적용되어 파일 핸들 접근, `LibraryPolicy`의 스토어 읽기·쓰기 규칙, 필드 읽기·쓰기 규칙, 레코드 스키마를 함께 검사합니다. `preset` 스토어에서는 선언된 프리셋 필드를 편집할 수 있지만 `id`, `agentTemplateAssets` 같은 신원·호스트 필드는 편집 역할이 바꿀 수 없습니다. `template` 스토어에서는 `name`과 `instructions`만 편집할 수 있고 `role`, `url`, 신원 필드는 호스트가 관리합니다. 첫 편집 시 프리셋 소유 템플릿 사본을 만들고 `agentTemplates[role]`을 갱신합니다. 호출자는 역할을 고를 수 없고 스토어를 만들거나 삭제할 수 없으며 `root` 레코드를 삭제·비울 수 없고 `runnable`을 읽거나 쓸 수 없습니다. `catalog`는 편집 역할에 읽기 전용이며 쓰기는 거부됩니다. 카탈로그 파일 자체도 호스트가 원시 바이트를 관리하며 손상되면 `.before-catalog-repair` 백업을 보관하고 현재 사용 가능한 리소스에서 다시 만듭니다.

예전 `.json` 프리셋을 처음 읽으면 `preset.library`를 만들고 원본 JSON은 그대로 둡니다. `runnable`이 없는 예전 프리셋이나 템플릿 Library는 처음 열 때 두 스토어 구조로 이전되며 원시 바이트를 각각 `preset.library.before-preset-editing` 또는 `templates/<role>.library.before-template-editing`에 보관합니다. 예전 세션의 임시 편집은 작업 버전으로 옮기고 원래 단계 레코드는 아카이브로 보존합니다. 예전 내장 `agentTemplateAssets`를 `templates/<role>.library`로 옮길 때 기존 프리셋 Library는 `preset.library.before-template-assets` 백업을 남깁니다. 기존 템플릿 파일이 우선하며 덮어쓰지 않습니다. 템플릿 구조 이전, 손상 복구, 재할당은 `templates/<role>.library.before-template-editing`, `.before-template-repair`, `.before-template-reassignment` 원본 사본을, 프리셋 손상 복구는 `preset.library.before-repair`를 보존합니다. 기존 백업은 덮어쓰지 않으며 손상 파일은 격리되고 다른 프리셋은 계속 사용할 수 있습니다.

내장 템플릿은 공개 템플릿 API로 계속 제공됩니다. 각 역할에는 `minirp://assets/minirp.base/agent-<role>`의 공개 `application/vnd.sqlite3` 템플릿 Library가 있고(예: `subagentSpawn`에는 `agent-temporary` 사용), 레코드는 계속 `template/root`의 `url`, `role`, `name`, `instructions`입니다. 플러그인 매니페스트의 `agentTemplates`도 같은 템플릿 해석 진입점에서 패키지의 공개 템플릿 Library를 나열할 수 있습니다.

## 확정된 변경 구독

접근이 허용된 `memory`와 현재 세션의 `history`에서는 변경 사항과 해당 Inbox 알림이 한 트랜잭션에 저장됩니다. 알림으로 에이전트를 깨울 수 있으며 같은 세션을 다시 열면 전달이 이어집니다.

```js
const url = await api.Storage.getLibraryAssetURL("memory", {})
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 알림과 `api.Communications.inboxStatus()`의 구독 항목은 Library 소스를 `{type:"library", url:AssetURL}`로 표시합니다. `source.type === "library"`이면 `source.url`을 `api.Library.read`에 바로 전달합니다. 구독 목록은 Outbox 작업이 아니라 Inbox에 속하며 전체 구독 페이로드는 스크립트가 `Library.read` 또는 `Library.watch` Flow로 읽습니다.

Inbox의 Flow 알림은 알림 ID, 소스, 리비전, 상태 같은 위치 정보만 전달합니다. 알림을 받으면 `await api.Storage.getLibraryAssetURL("flows", {})`와 `api.Library.read`로 원본 값을 읽습니다. `values` 저장소는 알림 ID를 키로 전체 원본 값을 저장하고, `notifications` 저장소는 `{id,source,mode,revision,status,value}`를 저장합니다. 읽을 때 현재 권한을 다시 확인하며, 철회, 서명 신원 변경 또는 분기 기준점 이후에는 읽을 수 없습니다.

Room 및 Preset Library의 `Library.watch(url)` Shared 구독에서 관찰 기록이 보존 창을 벗어나거나 epoch가 재설정되거나 기록이 불연속이면 위치 정보만 담은 갭 알림을 받습니다. `kind: "gap"`, `needsResync: true`, `reason`은 `"retention"`, `"epoch"` 또는 `"discontinuity"`입니다. 업무 페이로드는 없으며 `flows` Library의 `values`와 `notifications`에도 해당 갭의 가짜 값을 만들지 않습니다. 갭 알림이 발행된 뒤 구독 커서는 현재 리비전으로 진행됩니다. 먼저 현재 Library를 다시 읽고 이후 이벤트를 소비하세요. Hook journal의 전역 `seq`가 서로 다른 소스 사이에서 건너뛰는 것은 정상이며 숫자가 연속되지 않는다는 이유만으로 갭을 오보고하지 않습니다.

이전 기록을 가져올 때 과거 알림은 전송되지 않습니다. 기록 알림으로 생성된 에이전트 응답은 기록에서 읽거나 실시간 Flow로 관찰할 수 있습니다. 같은 기록 구독에는 응답 알림을 다시 보내지 않아 반복해서 깨우는 일을 막습니다.

`world`, 방 범위의 `knowledge`, 방 범위의 `searchCache`는 현재 접근 권한이 있는 방을 관찰합니다. 프리셋 범위의 `searchCache`와 프리셋 편집 컨텍스트의 `knowledge` 시드는 현재 접근 권한이 있는 프리셋 리소스를 관찰합니다. 각 방의 `knowledge`는 독립 스냅샷이며, 이후 프리셋 시드를 수정해도 해당 방을 바꾸거나 그 구독에 알리지 않습니다. 같은 세션을 다시 열면 구독이 복원되고 관련 변경이 커밋된 뒤 `invalidate`를 보냅니다. 알림은 호스트가 캐시 레코드를 커밋한 뒤에만 생성됩니다. 각 방 또는 프리셋 관찰 소스에는 변경 리비전 최근 64개가 보관됩니다. 알림을 받으면 `await using`과 `Library.read`로 현재 레코드를 읽습니다.

`chats` Library도 `Library.watch(url)`의 영속 구독을 지원합니다. 디렉터리 및 관리 뷰는 호출자가 볼 수 있는 채팅 목록과 멤버십의 변경을 관찰합니다. `history` 뷰는 특정 Chat UUID의 허용된 기록도 관찰합니다. `current:true`를 사용해도 반환된 URL은 그때 선택한 Chat으로 고정됩니다. `query`, `before`, `limit`은 읽기에만 영향을 줍니다. 알림은 허용된 프로젝션의 확정 리비전을 전달하므로 다른 사람의 비공개 채팅과 참여 전 읽을 수 없던 메시지는 보호됩니다. 권한, 멤버십 또는 허용된 역할을 잃으면 구독이 무효가 됩니다. 다시 참여한 뒤에는 새로 구독해야 합니다. 권한이 유지된 구독은 같은 세션을 다시 열 때 리비전을 따라잡습니다. 분기는 관찰 등록을 상속하지 않습니다.

다른 프로젝션은 `Storage.listLibraries()`의 `watch` 모드와 공급자 기능, 현재 권한을 확인하세요. Inbox 구독은 복원 가능한 소스만 지원합니다.

## 텍스트 임베딩과 벡터 인덱스

모델 설정에서 텍스트 임베딩에 OpenAI 호환 제공업체와 모델을 별도로 지정합니다. 기본값은 꺼짐이며 두 할당 모드에서 동일한 설정을 공유합니다. 명시적으로 호출할 때만 지정한 텍스트를 제공업체에 보냅니다. 플러그인은 `model` 권한을 선언해야 합니다. Agent는 `await api.Library.embed(text)`를 사용합니다.

```ts
const vector = await api.Library.embed("항구의 조수")
return vector
```

## Linux 작업 컨테이너

작업 컨테이너는 Alpine Linux 3.25 ARM64(`aarch64`)를 사용합니다. 업그레이드 시 기존 파일, 체크포인트 및 분기가 보존됩니다. 이전 x86-64 ELF, Python 네이티브 확장 및 npm 네이티브 종속성은 필요할 때 Linux ARM64용으로 다시 빌드하세요.

`workspace.execute`를 선언한 서명 플러그인은 작업 컨테이너가 있는 Agent가 Action을 호출하는 동안 해당 컨테이너에 접근할 수 있습니다. 이 권한은 Linux 작업 디렉터리 전체와 명령 실행을 포함합니다. 신뢰할 수 있는 플러그인에만 부여하세요. 미리 보기, 일반 백그라운드 알림, 작업 컨테이너가 없는 세션에서는 명령을 실행할 수 없습니다. 플러그인 비공개 저장소의 ContainerURL로도 실행할 수 없습니다.

`Workspace.shell(input)`은 현재 실행 안에서 결과를 기다리며 stdout과 stderr를 합쳐 게스트 출력 한도까지 완전히 전달하고 초과하면 명확히 실패합니다. `Workspace.startShell(input)`은 `ValueTask<ShellController,ShellOutput>`를 반환합니다. Shell 작업은 시작한 세션의 Outbox가 관리하며, 생성한 `exec`가 끝나도 작업을 취소하지 않습니다. `task.watch()`로 `SharedFlow<ShellOutput>`을, `task.readHistory({cursor?,limit?})`로 기록을(인수를 생략하면 기본 기록) 읽고 `task.controller.cancel()`로 취소를 요청합니다. `const outbox = await api.Skills.open("Outbox")` 후 `outbox.listTasks()`와 `outbox.getTask({id})`로 같은 작업 참조를 얻습니다. 종료 상태에는 시작 시 정해져 전체 출력을 기록하는 고유 AssetURL이 있으며 리소스 권한이 적용됩니다. 출력 값은 크기에 따라 Asset으로 바뀌지 않습니다. 기존 `waitShell`, `watchShell`, `cancelShell`은 제거되었고 `startShell`은 더 이상 `StateFlow`를 공개하지 않습니다.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainerAssetURL("workspace", {})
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

작업 컨테이너 URL은 현재 호출 컨텍스트에 따라 전달됩니다. 플러그인 데이터에 저장해도 실행 권한은 연장되지 않습니다. 호출되는 Skill마다 실행 권한을 따로 선언해야 합니다.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · **한국어** · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
