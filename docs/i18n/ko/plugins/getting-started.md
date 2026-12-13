<a id="topic-1"></a>

# 플러그인 개발 시작하기

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · **한국어** · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## PluginAgent가 처음으로 초안을 맡을 때

캐릭터가 당번 상태를 보고하도록 위임받았다고 가정합니다. 먼저 “ 인수인계 완료 ”를 보내면 “인수인계 완료”가 반환되는지 확인합니다. 이 호출을 기준으로 문서를 찾고 소스를 편집하고 테스트합니다.

1. **계약 확인.** `library`를 활성화합니다. 다음 요청에서 `exec`로 `skills.library.read_manual`를 호출합니다. 예를 들어 `{"topic":"schema","query":"stateEntries","length":1000}`로 매니페스트 필드를, `{"topic":"state","query":"state.library","length":1000}`로 상태 갱신을 확인합니다. 반환된 `next_offset`를 다음 `offset`로 전달할 수 있습니다. 이어 읽을 때는 `topic`를 유지하고 `query`를 생략합니다. `found:false`이면 해당 문자열을 찾지 못한 것이므로 다른 필드명이나 주제로 검색하세요.
2. **할당된 소스 열기.** `plugin-dev` + `assets` + `library`

   ```js
   const container = await skills["plugin-dev"].getContainer({})
   const fs = skills.containerFS
   const { files } = await fs.entries({container})
   const file = await fs.getFile({container, path:"manifest.library"})
   const url = await fs.open({file})
   const {results:[manifest]} = await skills.library.transaction({url, store:"manifest", operations:[{op:"get",key:"root"}]})
   await fs.close({url})
   return {files,manifest}
   ```

3. **서비스 작성.** `index.ts`에 인터페이스를 선언하고 각 메서드의 JSDoc을 작성한 뒤 구현을 등록합니다.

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

4. **문서 작성.** `containerFS.getFile({container,path:"guide.library",create:true})`로 파일을 만든 뒤 파일을 열고 AssetURL을 아래 트랜잭션에 전달합니다. 처음 만드는 경우에만 저장소를 생성합니다. 기존 문서 수정에는 `readwrite`와 `put`을 사용합니다. 사용 후 핸들을 닫습니다.

   ```js
   await skills.library.transaction({
       url, store:"documentation", mode:"versionchange", version:1,
       operations:[{op:"createStore"}, {op:"put", key:"root", value:{
           body:"report로 상태 한 줄을 제출합니다. 예를 들어 {line:' 인수인계 완료 '}는 {line:'인수인계 완료'}를 반환합니다."
       }}]
   })
   ```

5. **내보내기와 권한 선언.** 기존 식별 정보와 진입점을 유지하고 `manifest/root`에 아래 필드를 합칩니다. `example.duty`를 초안의 `packageName`으로 바꿉니다. 예제는 같은 인증서로 서명한 플러그인에만 허용합니다. ChatAgent에 허용하려면 `access`에 `"agents":["chat"]`를 추가합니다.

   ```json
   {
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"당번 상태를 보고합니다.",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["same-signer"]}
     }]
   }
   ```

6. **설치된 플러그인 확인.** `skills.containerFS.close({container,path:"."})`로 프로젝트 핸들을 닫고 `plugin_debug({})`로 컴파일, 매니페스트, 문서와 진입점 로드를 확인합니다. 게시 후 허용된 플러그인에서 `api.skills.open<Reports>("minirp://skills/example.duty/duty")`를 사용합니다. 반환된 Stub의 `report`에 정상 입력과 공백을 전달합니다. 다른 인증서의 플러그인에서는 Skill을 찾거나 호출할 수 없는지 확인합니다. [패키징 및 배포](packaging.md)를 참고하세요.

<a id="topic-3"></a>

## 작업에 맞는 기본 제공 문서 찾기

`read_manual`의 `skills` 주제에서 [내보내기와 권한](foundations.md), [기본 제공 Skill 목록](host-skills.md)을 확인합니다. `schema`에는 매니페스트 스키마, `sdk-types`에는 TypeScript 선언, `sdk`에는 내장 헬퍼가 있습니다. 메서드 시그니처와 타입은 각 Skill의 문서 Library에서 읽을 수 있습니다.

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

PresetAgent가 `subagents`의 `subagent_spawn`으로 하위 Agent를 만듭니다. 필수 `template`은 SQLite Library 템플릿의 Asset URL입니다. 기본 제공 Agent도 같은 레코드 형식을 사용합니다. 역할이 권한을 결정하며 이름이나 지침으로 확대할 수 없습니다. Copilot은 `copilot` 역할입니다. 패키지에서 공개하는 `application/vnd.sqlite3` Asset을 `agentTemplates`에 선언합니다. 템플릿의 `template/root`에는 `role`, `name`, `instructions`가 필요합니다. 기본 개발 템플릿은 `minirp://assets/minirp.base/agent-plugin`입니다.

PresetAgent는 `skills["preset-editing"].getContainer({})`로 프리셋 컨테이너를 가져옵니다. `catalog.library`의 `catalog/root`에서 템플릿 목록을 읽고, 선택한 URL을 `preset.library`의 `preset/root` 레코드에 있는 `agentTemplates[role]`에 씁니다. `templates/<role>.library`의 `template/root`를 편집하면 호스트가 현재 프리셋에 사본을 저장합니다. 두 Agent 모두 `library`의 `read_manual`을 씁니다. 완료 보고서는 상위 Agent의 Inbox에 도착합니다.

후속 지시는 `send_message`의 `to`에 하위 Agent ID를 넣어 전달합니다. 채팅 메시지는 `chat_send`로 보냅니다. 두 도구는 `attachments`로 허용된 Asset URL을 받고 수신자에 읽기 권한을 부여합니다.

파일을 추가하려면 `create_asset`으로 원본 Asset을 만든 뒤 `skills.containerFS.getFile({container,path,create:true,source})`로 FileURL을 만듭니다. `open({file})`로 AssetURL을 얻고 사용 후 `close({url})`를 호출합니다. `remove({file})`는 초안 파일만 지우고 원본 Asset을 유지합니다.

같은 프리셋의 PresetAgent와 PluginAgent는 Asset URL을 전달하고 `/workspace`를 공유합니다. PresetAgent는 받은 초안 Asset을 읽고 조정을 요청할 수 있습니다. 원래 PluginAgent가 같은 프로젝트에서 수정하고 다시 테스트합니다. `curl`로 다운로드를 저장하거나 `search` Skill의 `search`, `open_url`로 설정된 검색, 페이지 가져오기와 로컬 브라우저 대체 경로를 사용할 수 있습니다.

첫 설치는 현재 프리셋으로 제한됩니다. 업데이트에는 기존 범위가 유지됩니다. `plugin_uninstall`은 설치본을 제거하며 초안은 계속 편집할 수 있습니다.
