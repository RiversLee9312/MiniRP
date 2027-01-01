# 同梱の MiniRP プラグイン SDK

時間のかかるすべての操作に、最終結果を待てる Promise を用意します。原則として完了時に解決し、失敗やキャンセル時に拒否します。バックグラウンド処理で開始通知を先に返す場合は、タスク ID で待機するメソッドも提供します。キャンセル、再度の待機、完了済みの場合の動作を明記します。進捗 Hook は経過の表示に使い、エージェントにポーリングを求めないでください。

Queued operations return `request`. Use `api.Sessions.watchCommand({request})` to observe progress, `waitCommand({request})` for the terminal result, and `cancelCommand({request})` to request cancellation. Workspace command callbacks cannot wait on their own queue. The command can continue after collection or waiting ends.

`index.ts` または `index.mts` モジュールで TypeScript を使います。プラグイン開発ツールは、デバッグや署名に向けて草稿を JavaScript にコンパイルします。相対インポートには `.js` または `.mjs` を使います。型検査は別途行います。

SDK の共通型は `await api.Skills.inspect("CodeMode")` で、他の型は権限のある Skill 名を指定して調べます。`exportedTypes` と `importedTypes` は完全なキー `package.Skill.Type` で検索します。
- [JavaScript ヘルパー](minirp://assets/minirp.library/sdk-runtime)
- [マニフェストの JSON Schema](minirp://assets/minirp.library/schema)
- [ローカル SDK パッケージのメタデータ](minirp://assets/minirp.library/sdk-package)

ヘルパーを使う場合は、`sdk-runtime` Asset を開き、許可された `ContainerFS` と `Assets` の API でバイトを `lib/minirp-sdk.mjs` にコピーします。`.mjs` のエントリーポイントでは `./lib/minirp-sdk.mjs` からインポートします。同梱モジュールに外部依存関係はありません。

必要に応じてローカルで TypeScript の型を検査できます。`api.Storage.getContainerAssetURL('workspace', {})` 内で `api.Assets.openWrite` を使って、プロジェクト内の同じ SDK ディレクトリに `index.js`、`manifest.schema.json`、`package.json` を保存します。型検査用ファイルはプラグインの草稿の外に置きます。

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · [English](../../en/plugins/sdk.md) · **日本語** · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · [Français](../../fr/plugins/sdk.md) · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->
