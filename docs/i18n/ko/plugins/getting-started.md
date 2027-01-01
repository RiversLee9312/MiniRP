<a id="topic-1"></a>

# 플러그인 개발 시작하기

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · **한국어** · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 프리셋 플러그인 프로젝트에서 개발하기

프리셋 대화에서 PresetAgent에게 새로 만들거나 복구·업데이트·제거하려는 플러그인을 알려 주세요. PresetAgent는 `PluginDev.projectList()`로 현재 프리셋의 초안 목록을 확인하고 `projectOpen({id})`로 마이그레이션된 초안을 포함한 기존 초안을 엽니다. 새 플러그인에는 `projectCreate({name})`로 별도의 초안을 만듭니다. `PluginDev`는 PresetAgent만 사용할 수 있습니다. 플러그인 개발을 위해 하위 에이전트를 만들지 마세요.

프리셋의 캐릭터가 당번 상태를 보고하도록 하려고 한다고 가정합니다. 먼저 “ 인수인계 완료 ”를 보내면 “인수인계 완료”가 반환되는지 확인합니다. 이 호출을 기준으로 문서를 찾고 소스를 편집하고 테스트합니다. 필드나 동작이 불확실하면 관련 부분을 먼저 읽고 입력 하나로 시험해 보세요.

1. **계약 확인.** PresetAgent의 `exec`에서 `return (await api.Skills.list()).map(({url,name,active}) => ({url,name,active}))`를 실행합니다. `PluginDev`, `Assets`, `Library`를 확인하고 별도 모델 도구 `activateSkill`로 활성화되지 않은 항목을 한꺼번에 채우세요. 예: `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`. 프로젝트를 전환할 때는 현재 초안에서 열어 둔 파일을 모두 닫은 뒤 `projectOpen({id})`로 다음 초안을 여세요.
2. **현재 플러그인 프로젝트의 소스 열기.** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainerAssetURL("pluginDraft", {})
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: (await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result())[0]}
   } finally { await fs.close(url) }
   ```

3. 구현은 `globalThis.skills.Reports`에, 로컬 콜백은 `globalThis.handlers`에 등록합니다. 소유자는 `api.Hooks.source(skillUrl)`로 Hook을 발행합니다.

   ```ts
   globalThis.skills = {
     Reports: {
       async report({line}: {line: string}) {
         if (!line.trim()) throw new Error("A report needs text.")
         return {line: line.trim()}
       }
     }
   }
   ```

4. 각 Skill마다 같은 패키지에 공개 읽기 전용 Library를 하나씩 둡니다. `manifest.skills`에는 해당 AssetURL만 나열합니다. 각 Library에 다음 여섯 테이블을 만듭니다.

   ```js
   const file = await fs.getFile(container, "guide.library", {create:true})
   const guideUrl = await fs.open(file, ["read","write"])
   try {
     const allow = {status:"allowed"}
     const access = {read:allow, modify:allow, upgrade:allow, watch:allow}
     const table = {
       access:{read:allow, insert:allow, update:allow, remove:allow, removeAll:allow, rows:Selector.all()},
       fields:{}, indexes:{}
     }
     const tables = Object.fromEntries(
       ["metadata","exportedTypes","importedTypes","actions","hooks","cards"].map(name => [name, table]))
     await using edit = await api.Library.init(guideUrl, {version:1, access, tables})
     await Transform.insert({
       name:"Reports", version:1, title:"Reports", summary:"Validate a shift report.",
       access:{plugins:["protected"]}
     }, "root").apply(edit.tables.metadata)
     await Transform.insert({
       name:"report", title:"Check report", desc:"Trim the report and reject blank lines.",
       arguments:[{name:"line",type:"string",optional:false,desc:"The report text."}],
       result:{type:"{line: string}",desc:"The trimmed report."},
       availableIn:["plugin"],
       example:{plugin:'const reports = await api.Skills.open("Reports"); await reports.report({line:"Ready"})'}
     }, "report").apply(edit.tables.actions)
     await edit.finish()
   } finally { await fs.close(guideUrl) }
   ```

5. **내보내기와 권한 선언.** 기존 식별 정보와 진입점을 유지하며 `manifest/root`에 병합하고 `example.duty`를 초안 패키지 이름으로 바꿉니다. 이 예제는 같은 신뢰 그룹을 허용합니다. 호출자는 서명된 매니페스트에 같은 `groupId`를 선언하고 같은 인증서로 서명해야 합니다. ChatAgent를 허용하려면 `access`에 `"agents":["chat"]`을 추가합니다.

   ```json
   {
     "assets":[{"id":"guide","type":"file","path":"guide.library",
                "accessibility":"public","mimeType":"application/vnd.sqlite3"}],
     "skills":[{"type":"asset","href":"minirp://assets/example.duty/guide"}]
   }
   ```

6. **설치된 플러그인 확인.** `api.ContainerFS.close(url)`로 프로젝트 핸들을 닫고 `await (await api.Skills.open("PluginDev")).pluginDebug({})`로 컴파일, 매니페스트, 문서와 진입점 로드를 확인합니다. 사용자가 명시적으로 게시를 허용하면 `pluginPublish`를 호출합니다. 게시는 배포 설명과 `verification`을 반환하며, `verification.ok:false`는 설치 후 검사에 실패했다는 뜻이므로 `pluginVerify`로 현재 설치 버전을 다시 검사할 수 있습니다. 그런 다음 허용된 플러그인에서 `api.Skills.open({ type: "skill", href: "minirp://skills/example.duty/Reports" })`를 사용합니다. 반환된 Stub의 `report`에 정상 입력과 공백을 전달합니다. 다른 인증서의 플러그인에서는 Skill을 찾거나 호출할 수 없는지 확인합니다. [패키징 및 배포](packaging.md)를 참고하세요.

<a id="topic-3"></a>

## 작업에 맞는 기본 제공 문서 찾기

매뉴얼의 `knowledge` 테이블에서 `id`로 장을 찾습니다. 각 행에는 `id`, `title`, `summary`, `content`와 선택 항목인 `order`가 있습니다. SDK 공통 타입은 `await api.Skills.inspect("CodeMode")`로 조회하고, 그 외에는 접근할 수 있는 Skill 이름을 지정합니다. `exportedTypes`와 `importedTypes`는 전체 키인 `package.Skill.Type`으로 조회합니다.

<a id="topic-5"></a>

## TypeScript로 개발하고 게시하기

새 초안은 `index.ts`를 사용합니다. 스크립트는 `.ts`, 모듈은 `.mts`입니다. 디버그와 게시 시 `.js` 또는 `.mjs`로 컴파일하며 패키지 안 매니페스트만 바꿉니다. 상대 경로에는 컴파일 후 확장자를 쓰고, 타입만 가져올 때는 `import type`을 사용합니다. 플러그인의 JavaScript는 자체 V8 isolate에서 실행되며 Agent의 `exec`는 PsychoScript를 사용합니다. 저장소 루트에서 SDK 의존성을 설치하고 타입을 별도로 검사합니다.

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### 예제로 시작하기

[`Reports`](../../../../examples/typed-actions/plugin/) · [`Resources` / `Updates`](../../../../examples/stream-assets/plugin/)

<a id="topic-4"></a>

## 여러 파일로 구성된 JavaScript

`index.mts` → `index.mjs` · `import {format} from "./format.js"`

구현은 `globalThis.skills.Reports`에, 로컬 콜백은 `globalThis.handlers`에 등록합니다. 소유자는 `api.Hooks.source(skillUrl)`로 Hook을 발행합니다.

<a id="topic-7"></a>

## 독립 작업에 하위 에이전트 사용하기

플러그인 개발은 PresetAgent의 현재 플러그인 프로젝트에서 직접 하며 하위 에이전트를 사용하지 않습니다. 병렬로 처리할 수 있는 독립 작업에는 PresetAgent가 `Subagents`의 `subagentSpawn`을 사용할 수 있습니다. 필수 `template`은 허용된 SQLite Library 템플릿의 Asset URL이며 기본 제공 임시 에이전트 템플릿은 `minirp://assets/minirp.base/agent-temporary`입니다. 템플릿은 지침만 제공하며 하위 에이전트는 항상 `temporary` 권한으로 실행되고 프리셋 역할, 플러그인 프로젝트, `PluginDev`를 얻을 수 없습니다. Copilot은 별도의 `copilot` 역할을 사용합니다. 플러그인은 패키지에서 공개하는 `application/vnd.sqlite3` Asset을 `agentTemplates`에 선언하고 `template/root`에 `role`, `name`, `instructions`를 둡니다. 이전 `agent-plugin` 템플릿과 이전 플러그인 작업자는 읽기 전용 기록으로만 남으며 하위 에이전트를 만드는 데 쓸 수 없습니다.

시간이 걸리는 모든 작업은 최종 결과를 기다릴 수 있는 Promise를 제공해야 합니다. 기본적으로 완료 시 이행하고 실패나 취소 시 거부합니다. 백그라운드 장기 작업은 통일된 Skill Action Task 계약 `Task<Controller>` 또는 `ValueTask<Controller, State>`를 사용하며 `task.controller.cancel()`, `SharedFlow`를 반환하는 `task.watch()`, `task.readHistory({cursor?,limit?})`를 제공합니다. `api.Outbox.listTasks()`는 전체 `Task[]`를 반환하고 `api.Outbox.getTask({id})`는 같은 참조를 반환합니다. State는 `ShellOutput`, `ExecOutput`, `SubagentOutput`입니다. Inbox는 알림만 전달하며 작업 추적을 하지 않습니다. `kind`는 등록된 개방형 작업 유형입니다. 공개 Outbox 작업은 `api.Outbox.listTasks()`와 `api.Outbox.getTask({id})`뿐입니다. `getTask({id})`는 완전한 호출 가능 Task(같은 참조)를 반환하지만 상태나 기록 배열을 내장하지 않습니다. 상태가 있는 작업만 `task.watch()`와 `task.readHistory({cursor?,limit?})`를 제공하며 기록의 `items`와 `SharedFlow`는 같은 State 타입을 노출합니다. 취소, 반복 대기, 이미 완료된 작업의 동작을 문서화하세요. 진행률 Hook은 진행 상황만 전달하며 에이전트에 폴링을 요구하지 마세요.

Promise는 같은 `exec`에서 기다립니다. 독립 작업은 `Promise.all`로 함께 기다릴 수 있습니다. Skill Action은 통일된 Task 계약인 `Task<Controller>` 또는 `ValueTask<Controller, State>`를 사용합니다. `Subagents`를 활성화하면 `subagentSpawn`은 `ValueTask<SubagentController,SubagentOutput>`를 반환합니다. `task.watch()`로 `SharedFlow`를, `task.readHistory({cursor?,limit?})`로 기록을, `task.controller.cancel()`로 취소를 요청합니다. `api.Outbox.listTasks()`는 확장 등록 작업을 포함한 전체 `Task[]`를 반환하고 `api.Outbox.getTask({id})`는 같은 참조를 반환합니다. Inbox는 알림을 전달할 뿐 병렬 작업 추적에 쓰지 않습니다. 상태가 있는 작업만 `task.watch()`와 `task.readHistory({cursor?,limit?})`를 제공하며 기록의 `items`와 `SharedFlow`는 같은 State 타입을 노출합니다. 일반 메시지는 별도로 도착할 수 있습니다.

```js
const workers = await api.Skills.open("Subagents")
const task = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-temporary"},
  name: "Calendar", message: "Read the notes and report three open questions. Do not modify any files."
})
const page = await task.readHistory()
const initial = page.items[0]
if (!initial) throw new Error("Subagent initial state is unavailable")
await api.Communications.sendMessage({to: initial.id, text: "Please include your sources."})
for await (const update of await task.watch()) {
  if (update.status !== "running") return update
}
```

`task.id`는 실행 ID입니다. 처음 받는 `SubagentOutput.id`는 메시지를 보낼 작업자 ID이고, `SubagentOutput.run`은 실행 ID입니다. 작업자 ID는 `subagentList`에서도 확인할 수 있습니다.

PresetAgent는 `api.Storage.getContainerAssetURL("preset", {})`로 프리셋 컨테이너를 가져옵니다. 읽기 전용 `catalog.library`의 `catalog/root`에서 템플릿 목록을 읽고, 선택한 URL을 `preset.library`의 `preset/root` 레코드에 있는 `agentTemplates[role]`에 씁니다. `preset.library`의 `preset` 스토어와 `templates/<role>.library`의 `template` 스토어는 호스트가 관리하는 실제 작업 버전이며 표준 `api.Library.modify`으로 커밋합니다. 템플릿을 편집하면 호스트가 현재 프리셋에 사본을 저장하고 검증된 커밋은 다음 턴부터 적용되며, 미게시 진단은 계속 복구할 수 있도록 `db.diagnostic`에 남습니다. PresetAgent는 `Library`의 `api.Storage.getLibraryAssetURL("manual", {})`로 기본 제공 문서를 읽습니다. `api.Outbox.getTask({id})`는 같은 작업 참조를 반환하고 `api.Outbox.listTasks()`는 전체 목록을 반환합니다. 진행 상황과 보고서는 `task.watch()` 또는 `task.readHistory({cursor?,limit?})`로 읽습니다. Inbox는 알림만 전달하며 병렬 작업 추적을 하지 않습니다.

후속 지시는 `api.Communications.sendMessage`의 `to`에 하위 에이전트 ID를 넣어 전달합니다. 채팅 메시지는 현재 허용된 `chatSend`로 보냅니다. `chatSend` 및 `sendMessage`의 선택적 `attachments` 매개변수에는 승인된 `AssetURL[]`를 전달합니다. 예를 들어 `[assetUrl]` 배열의 각 항목은 `{type:"asset",href:...}` 객체이며 수신자에게 읽기 권한을 부여합니다. 본문 `text`는 텍스트로 유지하며 Markdown 링크에는 `assetUrl.href`를 사용합니다.

열려 있는 초안에 파일을 직접 만들 수 있습니다. `const container = await api.Storage.getContainerAssetURL("pluginDraft", {})`로 컨테이너를 가져오고 `const file = await api.ContainerFS.getFile(container, path, {create:true})`로 PathURL을 가져옵니다. `const url = await api.ContainerFS.open(file, ["read","write"])`로 AssetURL을 얻고 쓰기가 끝나면 `finally`에서 `await api.ContainerFS.close(url)`로 닫습니다. 파일을 삭제하려면 `await api.ContainerFS.remove(file)`에 PathURL을 전달하세요.

PresetAgent는 프리셋 공용 작업 공간(`/workspace`)과 허가된 Asset을 사용하며 현재 플러그인 프로젝트에서 초안 파일을 읽거나 만들 수 있습니다. 호스트 `Curl` 스킬로 다운로드를 Asset으로 저장하거나 `Search` Skill의 `search`와 `openUrl`로 설정된 검색, 페이지 가져오기 서비스와 로컬 브라우저 대체 경로를 사용할 수 있습니다.

첫 설치는 현재 프리셋으로 제한됩니다. 업데이트에는 기존 범위가 유지됩니다. 사용자가 제거를 요청하면 `pluginUninstall`이 설치된 플러그인을 제거하고 프로젝트 초안은 편집 가능한 상태로 남깁니다.

## 이전 프로젝트 인수하기

이전 `PluginAgent` 작업자와 그 기록은 읽기 전용 기록으로만 남습니다. 메시지를 보내거나 재개, 보관, 다시 만들 수 없으며 이전 `agent-plugin` 템플릿도 폐기되었습니다. 프리셋이나 플러그인 프로젝트 목록을 열 때 호스트는 이전 플러그인 프로젝트에서 인식 가능한 초안을 소스, 패키지 이름, 서명 자료, 기존 배포 기록을 유지한 사본으로 등록하고 원래 작업자 디렉터리는 바꾸지 않습니다. PresetAgent는 `PluginDev.projectList()`로 `legacy: true`인 항목을 찾고 `projectOpen({id})`로 복구할 초안을 엽니다.

업그레이드 경로는 대상 플러그인을 완전히 비활성화한 상태에서도 동작해야 합니다. 먼저 원래 프로젝트의 소스, 패키지 이름, 서명, 프리셋 범위를 확인합니다. 이전 패키지는 비활성으로 두고 이전 진입점을 실행해 스스로를 마이그레이션하게 하지 마세요. 원래 패키지 식별자와 서명자를 유지하고, 서명 자료가 없으면 부족함을 보고하며 검증을 우회하려고 다시 서명하거나 권한을 넓히지 마세요. 먼저 격리 데이터로 디버깅한 뒤 참조된 Asset과 진입점을 검증하고, 중단되었다면 이미 반영된 작업을 확인한 뒤 계속합니다. 자세한 내용은 [이전 플러그인 업그레이드](packaging.md#이전-플러그인-업그레이드)를 참고하세요.
