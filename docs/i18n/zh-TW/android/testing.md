<a id="topic-1"></a>

# 驗證 Android 改動

<!-- doc-languages -->
[简体中文](../../../android/testing.md) · **繁體中文** · [English](../../en/android/testing.md) · [日本語](../../ja/android/testing.md) · [한국어](../../ko/android/testing.md) · [Español](../../es/android/testing.md) · [Français](../../fr/android/testing.md) · [Deutsch](../../de/android/testing.md)
<!-- /doc-languages -->

先按照[專案建置說明](../../../../README.zh-TW.md)生成 Android arm64 的 HarnessCore NativeAOT 庫，再用 Gradle 編譯應用和 Instrumentation 測試。應用程式啟動時透過 JNI 載入該庫。只重打 APK 會繼續使用上一次生成的核心庫。

Android 端用 Compose UI 測試驗證導航、返回動畫、Room 內切換 Chat和編輯行為。網路流程用 MockWebServer 提供確定的模型事件；測試可以掛起模型請求，確認介面仍能回應操作。外掛和狀態的端到端行為也由 HarnessCore 測試覆蓋。

建置 APK 時會驗證容器映像檔裡的 initrd 是否包含目前的客體系統啟動指令碼。`ContainerPortabilityTest` 會在真機上啟動聊天和預設容器，用 Agent 的 `shell` 驗證兩個工作盤能同時使用並各自保留檔案。

`NativeMediaToolsTest` 使用隨 APK 打包的 FFmpeg 執行環境。它透過 Agent 的 Asset 輸入編碼 H.264，再用 `ffprobe` 核對編碼和解析度，也會從外掛建立的 TemporaryAgent 分別執行兩個工具。

正常裝置驗證採用覆蓋安裝，儲存已有會話和設定。需要驗證首次執行時，可以用 Gradle 參數 `-Pminirp.isolatedTest=true` 建置獨立 applicationId 版本。這樣驗證空資料、預設建立和外掛入口時無需清空日常使用的應用。

背景回覆的首次授權流程由 `BackgroundTurnsTest` 在乾淨的測試版上驗證。測試用 MockWebServer 暫停一輪迴復，切到桌面後釋放回應，檢查回覆完成、通知撤下以及重新開啟時的聊天內容。另用主動停止和模擬失敗檢查中斷提示。Android 16 及以上驗證應用發出的 Live Updates 請求，系統是否提升通知由裝置與使用者設定決定。

`LiveUpdatesDeviceProbe` 用於核對真機狀態列。在裝置所有者使用者下安裝 `-Pminirp.isolatedTest=true` 建置的應用和測試 APK，再用以下命令執行探針。

```sh
adb shell am instrument --user 0 -w -r -e inspectLiveUpdates true -e class 'com.minirp.app.LiveUpdatesDeviceProbe#observeBackgroundTurn' com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

首次執行時在真機上允許隔離測試版傳送通知。測試用本機模型回應驗證切到桌面後回覆完成、通知撤下，同時輸出系統是否允許、請求是否有效及通知是否已被提升。已開啟通知的測試版可以重複執行，用同一輪流程比較不同的系統設定。

在已驗證的 ColorOS 17 上，MiniRP 的「設定 → 背景回覆 → 即時更新」開啟應用通知設定。開啟其中的「流體雲顯示即時活動」後，進行中的回覆會在桌面顯示流體雲；本次測試裝置上的開關初始為關閉，關閉時背景回覆仍能完成。

## 長對話分頁

在裝置擁有者帳戶下執行 `TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader`。快速捲到頂端兩次，檢查每次只要求對應的上一頁，載入後第一則可見訊息的穩定鍵維持不變。再以 `TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader` 檢查本機長歷程從最新一則開啟。

```sh
adb shell am instrument --user 0 -w -e class com.minirp.app.TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader,com.minirp.app.TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```

在 `apps/android` 下同時建置最佳化的應用程式和測試套件。只有效能測試版本會保留測試呼叫的介面。使用 `adb install -r --user 0` 依序覆蓋安裝兩個 APK。Android 12 以上可用 3,000 則模擬訊息測量移轉後首次開啟對話的時間。分別比較首批資料到達、含最後一則訊息的畫面提交（`contentFrameMs`）和無障礙樹顯示（`reachedMs`）時間。

```sh
./gradlew -Pminirp.optimizeDebug=true -Pminirp.profileTests=true :app:assembleDebug :app:assembleDebugAndroidTest
adb install -r --user 0 app/build/outputs/apk/debug/app-debug.apk
adb install -r --user 0 app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
adb shell am instrument --user 0 -w -e profileLongChat true -e coldLibrary true -e class 'com.minirp.app.PresetFrameTimingTest#profileLongChat' com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```
