<a id="topic-1"></a>

# Android の変更を検証する

<!-- doc-languages -->
[简体中文](../../../android/testing.md) · [繁體中文](../../zh-TW/android/testing.md) · [English](../../en/android/testing.md) · **日本語** · [한국어](../../ko/android/testing.md) · [Español](../../es/android/testing.md) · [Français](../../fr/android/testing.md) · [Deutsch](../../de/android/testing.md)
<!-- /doc-languages -->

[プロジェクトのビルド手順](../../../../README.ja.md)に従って Android arm64 用の HarnessCore NativeAOT ライブラリを生成し、Gradle でアプリとインストルメンテーションテストをビルドします。アプリは起動時に JNI 経由でライブラリを読み込むため、APK だけを再ビルドすると前回生成したコアが使われます。

Compose UI テストは画面遷移、戻るアニメーション、Room 内での Chat 切り替え、編集を検証します。ネットワークテストでは MockWebServer が決まったモデルイベントを返し、リクエストを保留しても UI が応答することを確認できます。プラグインと状態の一連の動作は HarnessCore のテストでも検証します。

APK のビルド時には、コンテナイメージの initrd に現在のゲスト起動スクリプトが含まれることを検証します。`ContainerPortabilityTest` は実機上でチャット用とプリセット用のコンテナを起動し、エージェントの `shell` で二つの作業ディスクを同時に使用でき、それぞれのファイルが保持されることを確認します。

`NativeMediaToolsTest` は APK 同梱の FFmpeg を使います。エージェントの Asset を入力に H.264 をエンコードし、`ffprobe` でコーデックと解像度を確認します。また、プラグインが作成した TemporaryAgent から両方のツールを個別に実行します。

通常の実機検証は上書きインストールで行い、既存の会話と設定を保持します。初回起動を検証する場合は Gradle に `-Pminirp.isolatedTest=true` を渡して別の applicationId でビルドします。普段のアプリのデータを消去せずに、空の状態、プリセット作成、プラグインの入口を検証できます。

`BackgroundTurnsTest` はデータのないテスト版でバックグラウンド返信の初回許可を検証します。MockWebServer で返信を保留し、ホーム画面に戻った後で応答を再開し、返信完了、通知の取り下げ、再度開いた会話の内容を確認します。手動停止と疑似障害では中断の表示も確認します。Android 16 以降ではアプリが送る Live Updates の要求を検証します。通知を昇格するかどうかは端末とユーザー設定によります。

`LiveUpdatesDeviceProbe` で実機のステータスバーを確認できます。端末所有者のユーザーで `-Pminirp.isolatedTest=true` 付きのビルドとテスト APK をインストールし、次のコマンドでプローブを実行します。

```sh
adb shell am instrument --user 0 -w -r -e inspectLiveUpdates true -e class 'com.minirp.app.LiveUpdatesDeviceProbe#observeBackgroundTurn' com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

初回は実機で独立したテスト版に通知の許可を与えます。テストはローカルのモデル応答で、ホームに戻った後の返信完了と通知の取り下げを確認します。システムの許可、要求の有効性、通知の昇格結果も出力します。通知を許可したテスト版で繰り返し実行すれば、同じ手順でシステム設定を比較できます。

検証した ColorOS 17 では、MiniRP の「設定 → バックグラウンド返信 → ライブ更新」からアプリの通知設定を開けます。「流体クラウドでライブアクティビティを表示」を有効にすると、返信の生成中にホーム画面に流体クラウドが表示されます。検証端末では初期状態でオフでした。オフでもバックグラウンド返信は完了します。

## 長い会話のページ分割

端末の所有者アカウントで `TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader` を実行します。先頭まで素早く 2 回スクロールし、毎回該当する前のページだけを要求すること、追加後も最初に見えるメッセージのキーが変わらないことを確認します。`TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader` では長いローカル履歴を最新メッセージから開けることを確認します。

```sh
adb shell am instrument --user 0 -w -e class com.minirp.app.TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader,com.minirp.app.TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```

`apps/android` で最適化したアプリとテスト用 APK を同時にビルドします。計測用ビルドに限り、テストが呼び出すインターフェースを保持します。`adb install -r --user 0` でアプリ、テスト用 APK の順に上書きインストールします。Android 12 以降では、テスト用メッセージ 3,000 件を使って移行後のコールド起動を測定します。最初のページの到着、最後のメッセージを含むフレームの送信（`contentFrameMs`）、アクセシビリティツリーへの反映（`reachedMs`）を個別に比較してください。

```sh
./gradlew -Pminirp.optimizeDebug=true -Pminirp.profileTests=true :app:assembleDebug :app:assembleDebugAndroidTest
adb install -r --user 0 app/build/outputs/apk/debug/app-debug.apk
adb install -r --user 0 app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
adb shell am instrument --user 0 -w -e profileLongChat true -e coldLibrary true -e class 'com.minirp.app.PresetFrameTimingTest#profileLongChat' com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```
