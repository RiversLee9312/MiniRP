<a id="topic-1"></a>

# リポジトリ構成

<!-- doc-languages -->
[简体中文](../../../project/layout.md) · [繁體中文](../../zh-TW/project/layout.md) · [English](../../en/project/layout.md) · **日本語** · [한국어](../../ko/project/layout.md) · [Español](../../es/project/layout.md) · [Français](../../fr/project/layout.md) · [Deutsch](../../de/project/layout.md)
<!-- /doc-languages -->

| ディレクトリ | 内容 |
| --- | --- |
| `src/MiniRP.Core` | HarnessCore の C# NativeAOT 実装。エージェント、モデルプロトコル、セッションと履歴、SQLite メモリ、マニフェスト検証、Actions、Assets、イベントキュー。 |
| `src/MiniRP.Protocol` | 共通プロトコルと JSON 表現。 |
| `src/MiniRP.Desktop` | 組み込み ASP.NET Core WebUI のデスクトップホストとプラットフォームアダプター。 ClearScript が V8 を提供し、HTTP、ブラウザー、ファイル、ツールプロセスはプラットフォームが扱う。 |
| `apps/desktop-web` | React デスクトップ UI。共通のワークスペースコマンドとストリームイベントを使い、ビルド時に Android の言語・アイコンリソースを読む。 |
| `apps/android` | Android Studio プロジェクト。Kotlin、Compose、Paging 3、JNI、Javet V8、OkHttp、システムピッカー、WebView。 |
| `tests/MiniRP.Core.Tests` | HarnessCore、モデルプロトコル、プラグインの E2E テスト。 |
| `apps/android/app/src/androidTest` | Compose UI、Paging、JNI の統合テスト。 |
| `sdk/javascript` | プラグイン開発用 TypeScript 型定義、URL ヘルパー、マニフェストスキーマ。 |
| `sdk/MiniRP.Plugin.Tool` | 証明書作成、パッケージ化、署名、署名検証。 |
| `examples/stream-assets` | 署名して実行できるプラグインの例。 |
| `eng` | NativeAOT、デスクトップ、Android のビルド入口。 |
| `assets/branding` | ブランド画像とアイコンの出典。 |

型宣言は `sdk/javascript/declarations/` で管理し、各型の所属先の Skill は `skill-types.mjs` で指定します。組み込み契約を変更したら、リポジトリのルートで `npm run generate --prefix sdk/javascript` を実行し、`index.d.ts`、Skill 別の `skill-types.json` と C# プロジェクションを更新します。`npm run check --prefix sdk/javascript` と Core の回帰テストで契約を検証します。

エージェントは HarnessCore のセッションとツール実行機構を共有する。UI は C ABI で JSON コマンドとイベントを送受信し、大容量リソースは専用のバイト転送経路を使う。プラグイン宣言はコアが解析し、Android とデスクトップは V8 とプラットフォーム I/O を提供する。

Android では ViewModel が UI 状態を保持し、Compose がライフサイクルに合わせて購読する。メッセージと Markdown ブロックの安定キーで一覧を位置付け、ドロワーは Paging 3 で SQLite から分割取得する。Navigation Compose は型付きルートを使い、戻るジェスチャーは AndroidX と Material 3 が扱う。

[.gitignore](../../../../.gitignore) はローカルデータ、添付、プラグインパッケージ、証明書、ビルド成果物を除外する。SDK とサンプルのソース、依存ロックファイルとビルド設定は版管理する。

ルームの保存形式、旧 JSON の変換、バックアップ先は[ワークスペースの移行](workspace-identifiers.md)を参照してください。Android と WebUI で過去のメッセージを自動取得する仕組みは[実行経路](runtime.md)で説明しています。
