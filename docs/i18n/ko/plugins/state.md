<a id="topic-1"></a>

# 데이터베이스와 구조화된 상태

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · **한국어** · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## DB

SQLite로 데이터를 영구 저장합니다. 플러그인은 자신의 `session`, `room`, `chat` 또는 `preset` 파티션만 열 수 있으며 기본값은 `session`입니다. 모든 메서드에는 `db` 권한이 필요합니다. 키는 1~500자의 문자열이며 쓰기 및 치환 텍스트는 UTF-16 기준 256 Ki자까지 허용합니다. `revision`로 다른 호출이 이미 커밋한 변경을 덮어쓰지 않도록 합니다.

| API | 인수 및 결과 |
| --- | --- |
| `db.get` | `{scope?,key,start?,length?}` → 찾지 못하면 `{missing:true}`, 찾으면 `{key,revision,content,total_chars,start,next_offset}`. `length`의 기본값은 12000, 최댓값은 64000입니다. `next_offset:null`이면 끝까지 읽은 것입니다. |
| `db.put` | `{scope?,key,content,expected_revision?}` → `{key,revision,total_chars}`. 기존 키는 현재 리비전이 일치해야 합니다. 생성할 때는 `0`를 전달할 수 있습니다. |
| `db.patch` | `{scope?,key,old_string,new_string,replace_all?,expected_revision?}` → `{key,revision,total_chars}`. 기본적으로 `old_string`가 유일해야 하며 찾지 못하거나 충돌하면 거부합니다. |
| `db.delete` | `{scope?,key,expected_revision}` → `{deleted:true,key}`。 |
| `db.list` | `{scope?,prefix?,after?,limit?,notes_only?}` → `{entries,next_after}`. `entries`는 `key,revision,chars,snippet`를 포함합니다. 이전 페이지의 `next_after`를 다음 페이지의 `after`로 사용합니다. |
| `db.search` | `{scope?,query,match?,prefix?,offset?,limit?,newest_first?,notes_only?}` → `{matches,next_offset,algorithm}`. `match`는 `all`, `keys`, `content` 중에서 선택합니다. SQLite FTS5 trigram 또는 리터럴 검색을 사용합니다. |

`db.list` 및 `db.search`의 `limit`는 기본값이 30이며 1~200 사이에서 지정합니다. `notes_only`로 밑줄로 시작하는 레코드를 제외할 수 있습니다.
<a id="topic-3"></a>

## 구조화된 상태와 카드

`api.environment`에서 `session`, `chat`, `room`, `preset`, `agent` 및 군상극의 `participant`를 제공할 수 있습니다. 해당 이벤트에 대상이 없으면 필드가 빠지거나 `null` 일 수 있습니다. DB API와 구조화된 상태는 모두 `session`, `room`, `chat` 및 `preset`를 지원합니다. 일반 대화에서 `room`와 `chat`는 같은 저장 범위를 가리킵니다. 군상극의 Room 범위는 그 안의 모든 Chat을 포함하며 호스트가 Room과 Chat 두 단계로 Chat 범위를 격리합니다.

| API | 인수 및 결과 |
| --- | --- |
| `state.get` | `{key}` → `{key,scope,value,revision}`. 이 플러그인이 선언했고 현재 컨텍스트가 있는 항목만 읽을 수 있습니다. |
| `state.set` | `{key,value,expected_revision}` → 위와 동일합니다. 리비전이 일치해야 하며 `value`는 최대 32,768자의 JSON 객체입니다. |
| `stateEntries[].onChange` | 새 값을 저장한 뒤 이 패키지의 Hook에 `{name:"state.changed",key,scope,value,previous,revision}`를 보냅니다. 같은 값을 쓰면 기존 리비전을 유지합니다. |
| `skills[].stateEntries` | 지정한 역할에 이 플러그인이 선언한 항목의 읽기를 허용합니다. 생성된 읽기 도구가 반환하는 `db_key`는 `db_read` 및 `db_watch`에서 사용합니다. 수정은 플러그인의 업무 도구가 처리합니다. |
| `skills[].cards` | 지정한 역할에 이 플러그인이 선언한 카드의 참조를 허용합니다. 카드에 바인딩된 상태는 현재 범위에서 읽습니다. |

`onChange`를 선언한 항목은 SQLite에 쓰기 전에 알림을 보낼 큐 공간을 확보합니다. 큐가 가득 차면 `state.set`는 오류를 반환하고 값과 리비전 번호를 그대로 유지합니다. 호출자는 나중에 현재 리비전 번호로 재시도할 수 있습니다.

전체 필드, 예제 프로그램, 구독 동작, 이벤트 중복 방지는 [플러그인 연동 가이드](automation.md)를 참고하세요.

<a id="topic-4"></a>

### 카드 현지화

`cards[].labels`에 번역할 문구를 선언합니다. 카드마다 문구 키 1~48개를 선언할 수 있습니다. 키는 영문자로 시작하며 영문자, 숫자, 밑줄을 포함해 최대 48자입니다. 각 문구는 최대 240자입니다.

```json
{
  "cards": [{
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
  }],
  "i18n": {
    "locales": {
      "zh-Hans": {
        "/cards/0/title": "值班状态",
        "/cards/0/labels/current": "最新上报"
      },
      "zh-Hant": {
        "/cards/0/title": "值班狀態",
        "/cards/0/labels/current": "最新回報"
      }
    }
  }
}
```

`labels`를 선언한 카드에는 `$labels`, `$title`, `$locale`가 자동으로 추가되므로 카드에 바인딩하는 상태에서는 이 세 키를 피하세요. 카드를 열거나 화면 언어를 바꾸면 호스트가 [매니페스트 현지화 규칙](runtime.md#topic-6)에 따라 문구를 다시 결정하고 저장된 상태와 같은 서명 프로그램을 사용합니다. 사용자 입력이나 보고서 내용 같은 상태 필드는 원문으로 표시합니다. [도구 추적 카드](skills-settings.md#topic-3)에도 이 선언을 사용할 수 있습니다.

핸들러에서 언어별 콘텐츠를 생성하려면 SDK의 `defineI18n`를 사용할 수 있습니다. 예를 들어 도구가 반환값에 번역문을 추가하면 결과 카드가 `$data`로 참조합니다. 콜백마다 해당 호출의 언어에 맞춰 문구를 계산하세요. 화면 언어가 바뀔 때 즉시 갱신되어야 하는 독립 필드 레이블은 `cards[].labels`에 둡니다.
