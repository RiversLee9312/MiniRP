<a id="topic-1"></a>

# 작업 공간 식별자와 마이그레이션

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · [English](../../en/project/workspace-identifiers.md) · [日本語](../../ja/project/workspace-identifiers.md) · **한국어** · [Español](../../es/project/workspace-identifiers.md) · [Français](../../fr/project/workspace-identifiers.md) · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

코어는 Preset, Room, Chat에 소문자 UUID를 부여합니다. 일반 대화의 Room과 Chat은 UUID를 공유합니다. 군상 모드에서는 Room과 각 Chat이 생성 시 별개의 UUID를 받습니다. 플러그인은 [Harness API](../plugins/harness.md)나 Environment로 실제 ID를 얻습니다. 이름과 역할 표시는 표시 및 검색에 사용합니다.

이전 작업 공간을 처음 열면 호스트가 카탈로그, 세션, 플러그인을 열기 전에 마이그레이션합니다. 계획은 `identity-migration.json`에 기록하며 마지막에 완료로 표시합니다. 세션 및 SQLite 복구 파일을 옮기고 분기, 프리셋 세션, 세계, 범위, 카드, 구독의 알려진 참조를 갱신한 뒤 목록 색인을 다시 만듭니다. 원본 JSON은 `identity-backup/`에 보관합니다. 중단된 계획은 재시작하면 이어집니다.

호스트는 직접 관리하는 위치와 필드를 이전합니다. 플러그인 자체 데이터에 이전 ID가 있으면 목록 API나 현재 이벤트 문맥에서 새 UUID를 얻어 항목을 갱신하세요. 데이터베이스 이름이 충돌하거나 소유자가 불명확하면 원본을 보존하므로 작성자가 데이터를 대조해 복구할 수 있습니다.
