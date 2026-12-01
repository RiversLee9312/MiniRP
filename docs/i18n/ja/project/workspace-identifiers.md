<a id="topic-1"></a>

# ワークスペース識別子と移行

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · [English](../../en/project/workspace-identifiers.md) · **日本語** · [한국어](../../ko/project/workspace-identifiers.md) · [Español](../../es/project/workspace-identifiers.md) · [Français](../../fr/project/workspace-identifiers.md) · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

コアは Preset、Room、Chat に小文字の UUID を割り当てます。通常の会話では Room と Chat が同じ UUID を使います。群像モードでは Room と各 Chat の作成時に別々の UUID を割り当てます。プラグインは [Harness API](../plugins/harness.md) または Environment から ID を取得します。名前と役割ラベルは表示と検索に使います。

古いワークスペースの初回起動時はカタログ、セッション、プラグインを開く前に移行します。計画を `identity-migration.json` に保存し、最後に完了を記録します。セッションと SQLite の復旧ファイルを移し、分岐、プリセットセッション、世界、スコープ、カード、購読の既知の参照を更新して一覧索引を再構築します。元の JSON は `identity-backup/` に残ります。中断した計画は再起動時に再開します。

ホストは自ら管理する保存先とフィールドを移行します。プラグイン独自のデータに旧 ID がある場合、一覧 API またはイベントのコンテキストから新しい UUID を取得して更新してください。データベース名の衝突や所有元が不明な場合、ホストは元ファイルを残し、作者が内容を確認して復旧できます。
