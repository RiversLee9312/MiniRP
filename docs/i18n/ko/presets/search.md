<a id="topic-1"></a>

# 웹 검색

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · **한국어** · [Español](../../es/presets/search.md) · [Français](../../fr/presets/search.md) · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 웹 검색 방식

프리셋 전체에 공통인 `search_enabled`는 프리셋 하나의 유일한 웹 검색 스위치이며 기본값은 켜짐입니다. 켜면 채팅 인물, EnvAgent, PresetAgent가 통합된 `Search` 스킬로 실제 웹 페이지를 조회할 수 있습니다. 별도 검색 에이전트에 위임하지 않고 같은 검색·수집 설정과 캐시를 공유합니다. 끄면 `Search` 스킬과 `search`, `openUrl`을 쓸 수 없지만 기존 검색 캐시는 Room이나 프리셋 범위에서 계속 읽을 수 있고 다시 켜면 이어서 사용합니다.

검색은 설정된 검색 API(DeepSeek, Tavily, Exa, Brave Search)에만 요청하고, 미설정이거나 실패하면 Mwmbl의 키 없는 검색 API를 시도합니다. 호스트는 질의를 바꾸지 않으며 로컬 브라우저로 검색 엔진을 조작하지 않습니다. `search({query, limit?})`는 전체 결과 레코드를 반환하고 `limit`은 최대 반환 개수입니다(1~50, 기본 8). 실제 반환 개수는 이보다 적을 수 있으며 Tavily와 Brave Search는 요청당 최대 20개 결과를 반환합니다. 결과와 페이지 본문은 읽기 전용 `searchCache` Library와 관리 대상 Asset에 기록되며 Agent와 플러그인은 캐시를 직접 쓸 수 없습니다.

`openUrl({url, backend?})`는 페이지 Markdown을 읽습니다. 기본 `auto`는 먼저 캐시를 재사용한 뒤 호스트 수집 정책에 따라 설정된 수집 API(DeepSeek, Tavily, Exa)를 호출합니다. API가 실패하거나 빈 본문을 반환하거나 명시적으로 잘림을 알린 경우에만 모델 없는 로컬 브라우저로 대체합니다. `backend`로 `api`, `local`, `api_then_local`을 명시할 수 있습니다. 로컬 브라우저는 페이지 JavaScript를 실행해 전체 본문을 수집하며 모델이 클릭, 스크롤, 검색 엔진 조작, 본문 조작을 하지 않습니다. 로컬 수집은 본문 DOM과 동일 출처 포함 프레임이 안정될 때까지 제한된 시간만 기다립니다. 읽을 수 없는 포함 프레임은 `partial`, 대기 시간 초과는 `unknown`으로 표시하며 완전하다고 간주하지 않습니다. 데스크톱 앱은 로컬 페이지 수집에 격리된 브라우저 프로필을 사용합니다. Android는 현재 격리된 브라우저 프로필을 제공하지 않으므로 자동 수집은 API만 사용하고 명시적 `local`을 거부합니다. 데스크톱 버전의 로컬 본문 추출은 Defuddle 0.19.13을 사용해 템플릿 노이즈를 제거하고 GFM 표, 절대 링크, 전체 장문 본문을 보존합니다. 동일 출처 포함 프레임의 본문은 결과 끝에 추가됩니다.

PresetAgent는 프리셋을 만들 때 웹 검색 허용 여부를 묻고 선택을 `preset.library`의 불리언 `search_enabled`에 저장합니다. 명확한 선택이나 위임이 있으면 그대로 따르고, 아직 정하지 않았을 때만 묻습니다. 예전 `agentic_search`는 true와 false 모두 검색을 허용했으므로 읽을 때 `search_enabled = true`로 이전하고 원본 파일 백업을 남깁니다.

<a id="topic-3"></a>

### 범위와 설정

- `templates/chat.library → template → root → instructions`에는 인물이나 게임 마스터의 행동, 말투, 결정 권한, 플레이어와의 경계를 적습니다.
- 검색 결과와 페이지는 외부 근거입니다. 세계 설정은 `world.summary`, `world.rules`, `canon`, 단계 정책에 기록합니다. 채팅 지침은 인물 관점에서 쓰고 무대 뒤 설정은 세계와 프리셋 설정에 둡니다.
- `search_enabled`는 프리셋 전체가 공유하는 유일한 웹 검색 스위치이며 역할이나 대화 모드별로 위임하지 않습니다. 꺼도 기존 캐시는 읽을 수 있고 다시 켜면 검색을 이어 갑니다.
