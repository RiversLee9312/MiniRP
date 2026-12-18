<a id="topic-1"></a>

# 세계와 플러그인 연동

<!-- doc-languages -->
[简体中文](../../../presets/workflows.md) · [繁體中文](../../zh-TW/presets/workflows.md) · [English](../../en/presets/workflows.md) · [日本語](../../ja/presets/workflows.md) · **한국어** · [Español](../../es/presets/workflows.md) · [Français](../../fr/presets/workflows.md) · [Deutsch](../../de/presets/workflows.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 새 대화의 도입 설정

프리셋 화면에서 PresetAgent에게 원하는 도입을 설명하세요. 예를 들어 “새 대화를 만들면 여관 주인의 말투로 막 도착한 플레이어를 맞고 행동 단서를 하나 줘.”라고 요청할 수 있습니다. 지침은 `chat_agent.greeting_system_message`에 저장되며 빈 문자열로 설정하면 꺼집니다. 최대 16,000자입니다.

도입을 설정하면 Android 홈에 ‘새 대화’ 버튼이 표시됩니다. 대화를 만들면 ChatAgent가 숨겨진 시스템 메시지로 지침을 받아 사용자에게 보이는 환영 인사를 생성합니다. 군상극에서는 같은 Room의 인물마다 도입을 한 번씩 수행합니다. 참여한 여러 그룹에 말할 수도, 침묵할 수도 있습니다. Room을 다시 열면 미완료 도입이 이어집니다.

<a id="topic-3"></a>

새 대화의 초기 이름을 통일하려면 PresetAgent에게 “새 방을 만들 때 처음에는 항구라고 해 줘”와 같이 말하세요. `default_room_name`에 저장됩니다. 값을 비우면 자동으로 이름을 정합니다. EnvAgent는 현재 Room의 제목을 변경할 수 있습니다.

## 날짜 기준 선택

프리셋 대화에서 PresetAgent에게 날짜를 어떻게 진행할지 알려 주세요. “현실 날짜를 따라가” 또는 “2032년 2월 29일에 시작하고 막이 끝날 때마다 플러그인이 하루를 넘겨 줘”처럼 설명합니다. PresetAgent는 `date_mode`로 날짜 기준과 새 Room의 시작일을 저장합니다.

- **현실 날짜**는 기기의 현지 달력을 따릅니다. 새 프리셋의 기본값입니다.
- **플러그인으로 진행**하면 Room마다 자체 날짜를 저장하고 플러그인이 `sessions` Library의 `worldDate` 뷰로 읽고 씁니다. Room을 닫았다 다시 열거나 분기하고, 저장 파일을 내보내고 다시 가져와도 해당 시간선을 유지합니다. 기존 프리셋의 시뮬레이션 날짜도 이어집니다.

날짜를 직접 바꾸려면 EnvAgent에게 날짜를 지정합니다. `world` Library의 `sim_date` 필드로 현재 Room의 날짜를 `YYYY-MM-DD` 형식으로 설정합니다. 현실 날짜 모드에서는 다음 현지 날짜가 될 때까지 수동 설정을 유지합니다. 검색을 위임하면 EnvAgent와 SearchAgent가 세계 날짜를 보유하며 ChatAgent의 `{date}`는 현실 날짜를 가리킵니다. 인물에게 세계 날짜를 알려야 할 때는 플러그인 Skill 또는 EnvAgent가 통지할 수 있습니다.

<a id="topic-4"></a>

## 행동에 세계가 반응하도록 만들기

인물은 플러그인 스킬을 호출할 수 있고 플러그인은 상태를 바꾸거나 이벤트를 발행하거나 EnvAgent에 세계 갱신을 요청할 수 있습니다. EnvAgent는 규칙에 따라 실제 변화를 결정하고 영향을 받는 인물에게 시스템 메시지로 알립니다. 당번 인계, 조별 조사, 자원 배분, 퍼즐, 경기 복기, 공동 할 일 목록 등에 응용할 수 있습니다.

규칙, 상태, 이벤트, UI는 분리해 설계하는 것이 좋습니다. 판정은 EnvAgent 또는 명시적인 플러그인 로직에 맡기고 상태는 플러그인의 영속 저장소에 둡니다. 상태 카드는 이 데이터만 읽습니다. 상태를 계속 추적하는 에이전트는 DB에 투영된 내용을 구독할 수 있습니다. 전체 예제는 [플러그인 연동 가이드](../plugins/automation.md)를 참고하세요.
