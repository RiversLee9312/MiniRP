<a id="topic-1"></a>

# Testing Android changes

<!-- doc-languages -->
[简体中文](../../../android/testing.md) · [繁體中文](../../zh-TW/android/testing.md) · **English** · [日本語](../../ja/android/testing.md) · [한국어](../../ko/android/testing.md) · [Español](../../es/android/testing.md) · [Français](../../fr/android/testing.md) · [Deutsch](../../de/android/testing.md)
<!-- /doc-languages -->

First follow the [project build instructions](../../../../README.en.md) to generate the Android arm64 HarnessCore NativeAOT library. Then build the app and instrumentation tests with Gradle. The app loads this library through JNI at startup. Rebuilding only the APK reuses the previously generated core library.

Compose UI tests cover navigation, back animations, switching chats within a room and editing. MockWebServer supplies deterministic model events for network flows. Tests can suspend a model request to verify that the UI remains responsive. HarnessCore tests also cover end-to-end plugin and state behavior.

The APK build checks that the container image’s initrd contains the current guest startup script. `ContainerPortabilityTest` starts the chat and preset containers on a physical device and uses the agent’s `shell` to verify that both work disks can be used simultaneously and retain their own files.

`NativeMediaToolsTest` uses the FFmpeg runtime packaged with the APK. It encodes H.264 using agent Asset input, checks the codec and resolution with `ffprobe`, and runs both tools from a TemporaryAgent created by a plugin.

For routine device testing, install over the existing app to preserve conversations and settings. To test the first run, build a separate application ID using the Gradle argument `-Pminirp.isolatedTest=true`. You can then test empty data, preset creation and plugin entry points without clearing the everyday installation.

`BackgroundTurnsTest` tests first-time authorization for background replies in a clean test installation. MockWebServer pauses a reply. The test switches to the home screen, releases the response and checks completion, notification dismissal and the conversation shown on reopening. Explicit cancellation and simulated failure also exercise the interruption notice. On Android 16 and later, the test checks the app’s Live Updates request. The device and user settings determine whether the system promotes the notification.

`LiveUpdatesDeviceProbe` checks the status bar on a physical device. Install the app built with `-Pminirp.isolatedTest=true` and its test APK under the device owner’s user account, then run the probe with the following command.

```sh
adb shell am instrument --user 0 -w -r -e inspectLiveUpdates true -e class 'com.minirp.app.LiveUpdatesDeviceProbe#observeBackgroundTurn' com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

On the first run, grant the isolated test app notification permission on the device. A local model response verifies that the reply finishes after switching to the home screen and that the notification disappears. The test reports whether the system permits promotion, whether the request qualifies and whether promotion occurred. Once notifications are allowed, rerun the same flow under different system settings to compare results.

On the tested ColorOS 17 device, MiniRP’s Settings → Background replies → Live updates opens the app’s notification settings. Enabling the option to show live activities in Fluid Cloud displays an ongoing reply there on the home screen. This option was initially off on the test device. Background replies still finish when it is off.

## Long conversation history

Run `TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader` under the device owner account. Scroll rapidly to the top twice. Verify that each pass requests only the corresponding previous page and that the first visible message keeps the same stable key after insertion. Use `TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader` to check that a long local transcript opens at the latest message.

```sh
adb shell am instrument --user 0 -w -e class com.minirp.app.TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader,com.minirp.app.TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```

Build both optimized APKs from `apps/android`. Only the profiling build retains the interfaces used by instrumentation. Install the app and then the test APK with `adb install -r --user 0`. On Android 12 or newer, measure a cold open after migration with 3,000 synthetic messages. Compare first-page arrival, submission of the frame containing the last message (`contentFrameMs`) and accessibility visibility (`reachedMs`) separately.

```sh
./gradlew -Pminirp.optimizeDebug=true -Pminirp.profileTests=true :app:assembleDebug :app:assembleDebugAndroidTest
adb install -r --user 0 app/build/outputs/apk/debug/app-debug.apk
adb install -r --user 0 app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
adb shell am instrument --user 0 -w -e profileLongChat true -e coldLibrary true -e class 'com.minirp.app.PresetFrameTimingTest#profileLongChat' com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```
