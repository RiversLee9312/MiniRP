<a id="topic-1"></a>

# 플러그인 개발 시작하기

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · **한국어** · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## PluginAgent가 처음으로 초안을 맡을 때

캐릭터가 당번 상태를 보고하도록 위임받았다고 가정합니다. 먼저 “ 인수인계 완료 ”를 보내면 “인수인계 완료”가 반환되는지 확인합니다. 이 호출을 기준으로 문서를 찾고 소스를 편집하고 테스트합니다.

1. **계약 확인.** `Library`를 활성화하고 다음 `exec`에서 `api.Storage.getLibrary("manual")`을 엽니다. `topics` 저장소에서 `schema`, `state`, `development` 등을 읽습니다.
2. **할당된 소스 열기.** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainer("pluginDraft")
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: await db.get("manifest", "root")}
   } finally { await fs.close(url) }
   ```

3. **서비스 작성.** `index.ts`에 인터페이스를 선언하고 각 메서드의 JSDoc을 작성한 뒤 구현을 등록합니다. 매니페스트의 요약은 [Skill 설명 작성법](skills-settings.md#skill-description)을 참고하세요.

   ```ts
   interface Reports {
       /** 앞뒤 공백을 제거하고 빈 보고는 거부합니다. */
       report(input: {line: string}): Promise<{line: string}>
   }
   const reports: Reports = {
       async report({line}) {
           line = line.trim()
           if (!line) throw new Error("당번 상태를 입력하세요.")
           return {line}
       }
   }
   globalThis.services = {reports}
   ```

4. **문서 작성.** `api.ContainerFS.getFile(container,"guide.library",{create:true})`로 파일을 만든 뒤 파일을 열고 AssetURL을 아래 트랜잭션에 전달합니다. 처음 만드는 경우에만 저장소를 생성합니다. 기존 문서 수정에는 `readwrite`와 `put`을 사용합니다. 사용 후 핸들을 닫습니다.

   ```js
   const file = await fs.getFile(container, "guide.library", {create:true})
   const url = await fs.open(file, ["read", "write"])
   try {
     await using edit = await api.Library.transform(url)
     if (edit.version === 0) await (await edit.upgrade(1)).createStore("documentation")
     await edit.put("documentation", {body: "Use report to submit a status line."}, "root")
     await edit.finish()
   } finally { await fs.close(url) }
   ```

5. **내보내기와 권한 선언.** 기존 식별 정보와 진입점을 유지하며 `manifest/root`에 병합하고 `example.duty`를 초안 패키지 이름으로 바꿉니다. 이 예제는 같은 신뢰 그룹을 허용합니다. 호출자는 서명된 매니페스트에 같은 `groupId`를 선언하고 같은 인증서로 서명해야 합니다. ChatAgent를 허용하려면 `access`에 `"agents":["chat"]`을 추가합니다.

   ```json
   {
     "groupId": "example.duty",
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"Reports", "description":"당번 상태를 보고합니다.",
       "service":{ "type": "action", "href": "minirp://actions/example.duty/reports" },
       "documentation":{ "type": "asset", "href": "minirp://assets/example.duty/guide" },
       "access":{"plugins":["protected"]}
     }]
   }
   ```

6. **설치된 플러그인 확인.** `api.ContainerFS.close(url)`로 프로젝트 핸들을 닫고 `await (await api.Skills.open("PluginDev")).pluginDebug({})`로 컴파일, 매니페스트, 문서와 진입점 로드를 확인합니다. 게시 후 허용된 플러그인에서 `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })`를 사용합니다. 반환된 Stub의 `report`에 정상 입력과 공백을 전달합니다. 다른 인증서의 플러그인에서는 Skill을 찾거나 호출할 수 없는지 확인합니다. [패키징 및 배포](packaging.md)를 참고하세요.

<a id="topic-3"></a>

## 작업에 맞는 기본 제공 문서 찾기

`api.Storage.getLibrary("manual")`의 `skills` 주제에서 [내보내기와 권한](foundations.md), [기본 제공 Skill 목록](host-skills.md)을 확인합니다. `schema`에는 매니페스트 스키마, `sdk-types`에는 TypeScript 선언, `sdk`에는 내장 헬퍼가 있습니다. 메서드 시그니처와 타입은 각 Skill의 문서 Library에서 읽을 수 있습니다.

<a id="topic-5"></a>

## TypeScript로 개발하고 게시하기

새 초안은 `index.ts`를 사용합니다. 스크립트는 `.ts`, 모듈은 `.mts`입니다. 디버그와 게시 시 `.js` 또는 `.mjs`로 컴파일하며 패키지 안 매니페스트만 바꿉니다. 상대 경로에는 컴파일 후 확장자를 쓰고, 타입만 가져올 때는 `import type`을 사용합니다. 플러그인의 JavaScript는 자체 V8 isolate에서 실행되며 Agent의 `exec`는 PsychoScript를 사용합니다. 저장소 루트에서 SDK 의존성을 설치하고 타입을 별도로 검사합니다.

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### 예제로 시작하기

[최소 TypeScript 예제](../../../../examples/typed-actions/plugin/)에는 타입 지정 서비스, Hook, 문서 Library가 있습니다. [스트림 예제](../../../../examples/stream-assets/plugin/)는 동적 리소스와 정적 구독을 보여 줍니다.

<a id="topic-4"></a>

## 여러 파일로 구성된 JavaScript

`index.mts`에서 `import {format} from "./format.js"`로 `format.ts`를 가져옵니다. 서명 패키지에는 `index.mjs`와 컴파일된 모듈이 들어갑니다. 가져오기 경로는 대소문자를 구분합니다. 서비스를 `globalThis.services`에, 패키지 내부 Hook 핸들러를 `globalThis.handlers`에 등록합니다. Hook을 내보낼 때는 서비스 인터페이스에 읽기 전용 이벤트 필드를 선언하고 Skill의 `access`를 설정합니다. [플러그인과 Skill](foundations.md)을 참고하세요.

<a id="topic-7"></a>

## 프리셋에서 플러그인 개발 위임하기

PresetAgent가 `Subagents`의 `subagentSpawn`으로 하위 Agent를 만듭니다. 필수 `template`은 SQLite Library 템플릿의 Asset URL입니다. 기본 제공 Agent도 같은 레코드 형식을 사용합니다. 역할이 권한을 결정하며 이름이나 지침으로 확대할 수 없습니다. Copilot은 `copilot` 역할입니다. 패키지에서 공개하는 `application/vnd.sqlite3` Asset을 `agentTemplates`에 선언합니다. 템플릿의 `template/root`에는 `role`, `name`, `instructions`가 필요합니다. 기본 개발 템플릿은 `minirp://assets/minirp.base/agent-plugin`입니다.

시간이 걸리는 모든 작업은 최종 결과를 기다릴 수 있는 Promise를 제공해야 합니다. 기본적으로 완료 시 이행하고 실패나 취소 시 거부합니다. 백그라운드 작업이 시작 확인을 먼저 반환하면 작업 ID로 기다리는 메서드도 제공하세요. 취소, 반복 대기, 이미 완료된 작업의 동작을 문서화하세요. 진행률 Hook은 진행 상황만 전달하며 에이전트에 폴링을 요구하지 마세요.

Promise는 같은 `exec`에서 기다립니다. 독립 작업은 `Promise.all`로 함께 기다릴 수 있습니다. `Subagents`를 활성화한 뒤 `subagentSpawn`의 `run`을 `watchRun({run})`에 전달합니다. Flow는 같은 세션을 다시 열어도 저장된 최종 보고서를 재생하고 보고서 발행 후 끝납니다. 수집을 끝내면 리더가 해제됩니다. 작업 자체는 `cancelRun({run})`으로 취소할 수 있으며 일반 메시지는 별도로 도착할 수 있습니다.

```js
const workers = await api.Skills.open("Subagents")
const { run } = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-plugin"},
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const update of workers.watchRun({run})) {
  if (update.status !== "running") return update
}
```

PresetAgent는 `api.Storage.getContainer("preset")`로 프리셋 컨테이너를 가져옵니다. `catalog.library`의 `catalog/root`에서 템플릿 목록을 읽고, 선택한 URL을 `preset.library`의 `preset/root` 레코드에 있는 `agentTemplates[role]`에 씁니다. `templates/<role>.library`의 `template/root`를 편집하면 호스트가 현재 프리셋에 사본을 저장합니다. 두 Agent 모두 `Library`의 `api.Storage.getLibrary("manual")`을 씁니다. 상위 Agent는 `api.Communications.subscribeFlow({flow: workers.watchRun({run})})`로 최종 보고서를 자신의 Inbox에 받을 수 있습니다.

후속 지시는 `api.Communications.sendMessage`의 `to`에 하위 에이전트 ID를 넣어 전달합니다. 채팅 메시지는 현재 허용된 `chatSend`로 보냅니다. `chatSend` 및 `sendMessage`의 선택적 `attachments` 매개변수에는 승인된 `AssetURL[]`를 전달합니다. 예를 들어 `[assetUrl]` 배열의 각 항목은 `{type:"asset",href:...}` 객체이며 수신자에게 읽기 권한을 부여합니다. 본문 `text`는 텍스트로 유지하며 Markdown 링크에는 `assetUrl.href`를 사용합니다.

파일을 추가하려면 `api.Storage.getContainer("session") → api.ContainerFS.getFile(root, path, {create:true}) → api.ContainerFS.open(file, ["read","write"])`으로 원본 Asset을 만든 뒤 `api.ContainerFS.getFile(container,path,{create:true}) → api.ContainerFS.open(file,["read","write"]) → (await api.Assets.openRead(source)).body.pipeTo(await api.Assets.openWrite(url))`로 PathURL을 만듭니다. `api.ContainerFS.open(file,["read","write"])`로 AssetURL을 얻고 사용 후 `api.ContainerFS.close(url)`를 호출합니다. `api.ContainerFS.remove(file)`는 초안 파일만 지우고 원본 Asset을 유지합니다.

같은 프리셋의 PresetAgent와 PluginAgent는 Asset URL을 전달하고 `/workspace`를 공유합니다. PresetAgent는 받은 초안 Asset을 읽고 조정을 요청할 수 있습니다. 원래 PluginAgent가 같은 프로젝트에서 수정하고 다시 테스트합니다. `Curl`로 다운로드를 저장하거나 `SearchFull` Skill의 `realSearch`, `openUrl`로 설정된 검색, 페이지 가져오기와 로컬 브라우저 대체 경로를 사용할 수 있습니다.

첫 설치는 현재 프리셋으로 제한됩니다. 업데이트에는 기존 범위가 유지됩니다. `pluginUninstall`은 설치본을 제거하며 초안은 계속 편집할 수 있습니다.
