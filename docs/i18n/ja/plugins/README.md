<a id="topic-1"></a>

# プラグイン開発

<!-- doc-languages -->
[简体中文](../../../plugins/README.md) · [繁體中文](../../zh-TW/plugins/README.md) · [English](../../en/plugins/README.md) · **日本語** · [한국어](../../ko/plugins/README.md) · [Español](../../es/plugins/README.md) · [Français](../../fr/plugins/README.md) · [Deutsch](../../de/plugins/README.md)
<!-- /doc-languages -->

まず[プラグインと Skill](foundations.md)で、 Skill の宣言やアクセスの設定、探索方法を確認します。ストレージ、権限の付与、トランザクション、インデックスは [Library とコンテナーのファイル](library.md)を参照してください。

他のプラグインだけが使う場合も、公開する Action、Hook、イベントは必ず Skill からエクスポートします。ローカルに登録したハンドラーは非公開です。ホストは検索、呼び出し、イベント配信のたびに Skill の権限を確認します。

プリセットの会話で、作成または変更したいプラグインを PresetAgent に伝えます。PresetAgent が `PluginDev` で下書きを管理します。[プリセットのプラグインプロジェクトで開発する](getting-started.md#topic-2)から始め、当番の状態を例に文書の参照、ファイル編集、Action のテストを進めます。自分のエディターを使う場合は[ローカル環境とサンプル](getting-started.md#topic-5)から始めてください。

複数のエージェント、状態、カードを組み合わせる場合は[連携の実例](automation.md)を参照してください。すでにソースがある場合は[パッケージ化、インストール、デバッグ](packaging.md)へ進みます。公開後は[実際の入口からプラグインを検証](packaging.md#topic-6)してください。

## 組み込みの Skill

[組み込み Skill 一覧](host-skills.md)では用途、権限、ドキュメント Library を確認できます。アプリ内では `api.Storage.getLibraryAssetURL("manual", {})` の `skills` トピックを使います。

<a id="topic-2"></a>

## API リファレンス

- [ランタイム、マニフェスト、イベント](runtime.md)では実行順序、権限、ホストイベントを説明します。
- [ローカライズ](runtime.md#topic-6)ではマニフェストの翻訳、呼び出し時の言語、実行時の文言を扱います。
- [Actions、Assets、プラットフォーム I/O](actions-assets.md)ではプラグイン間のイベント、リソースの分割転送、ネットワーク、ファイル選択を扱います。
- [Harness API](harness.md) ではプリセット、チャット、ルーム、人物セッション、モデルリクエストを扱います。
- [データベースと構造化状態](state.md)ではスコープ、リビジョン、読み取り専用の投影、OpenUI カードを扱います。
- [スキルと設定](skills-settings.md)ではエージェントのツール、Asset の戻り値、設定の宣言を扱います。

[SDK の型](../../../../sdk/javascript/index.d.ts) · [マニフェストのスキーマ](../../../../sdk/javascript/manifest.schema.json) · [プリセットの設計](../presets/README.md)

- [Code Mode の実行ガイド](codemode.md)

- [同梱の MiniRP プラグイン SDK](sdk.md)
