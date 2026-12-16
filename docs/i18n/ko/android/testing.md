<a id="topic-1"></a>

# Android 변경 사항 검증

<!-- doc-languages -->
[简体中文](../../../android/testing.md) · [繁體中文](../../zh-TW/android/testing.md) · [English](../../en/android/testing.md) · [日本語](../../ja/android/testing.md) · **한국어** · [Español](../../es/android/testing.md) · [Français](../../fr/android/testing.md) · [Deutsch](../../de/android/testing.md)
<!-- /doc-languages -->

[프로젝트 빌드 안내](../../../../README.ko.md)에 따라 Android arm64용 HarnessCore NativeAOT 라이브러리를 먼저 만든 뒤 Gradle로 앱과 계측 테스트를 빌드합니다. 앱은 시작할 때 JNI를 통해 라이브러리를 로드하므로 APK만 다시 빌드하면 이전에 생성한 코어를 사용합니다.

Compose UI 테스트는 탐색, 뒤로 가기 애니메이션, Room 안에서의 Chat 전환 및 편집을 검증합니다. 네트워크 테스트에서는 MockWebServer가 정해진 모델 이벤트를 보내며, 요청을 보류한 동안에도 UI가 응답하는지 확인할 수 있습니다. HarnessCore 테스트에서도 플러그인과 상태의 종단 간 동작을 검증합니다.

APK 빌드 시 컨테이너 이미지의 initrd에 현재 게스트 시작 스크립트가 포함되어 있는지 확인합니다. `ContainerPortabilityTest`는 실기기에서 채팅 및 프리셋 컨테이너를 시작하고 에이전트의 `shell`로 두 작업 디스크를 동시에 쓰며 각각 파일을 유지할 수 있는지 검증합니다.

`NativeMediaToolsTest`는 APK에 포함된 FFmpeg를 사용합니다. 에이전트의 Asset을 입력으로 H.264를 인코딩하고 `ffprobe`로 코덱과 해상도를 확인합니다. 플러그인이 만든 TemporaryAgent에서도 두 도구를 각각 실행합니다.

일반적인 기기 검증에서는 기존 앱에 덮어 설치해 대화와 설정을 보존합니다. 최초 실행을 검증할 때는 Gradle에 `-Pminirp.isolatedTest=true`를 전달하여 별도의 applicationId로 빌드합니다. 일상적으로 쓰는 앱의 데이터를 지우지 않고 빈 상태, 프리셋 생성, 플러그인 진입점을 검증할 수 있습니다.

`BackgroundTurnsTest`는 초기 상태의 테스트 앱에서 백그라운드 답변의 최초 권한 요청을 검증합니다. MockWebServer로 답변을 보류하고 홈 화면으로 이동한 뒤 응답을 재개해 답변 완료, 알림 해제, 다시 연 채팅 내용을 확인합니다. 수동 중지와 모의 오류로 중단 안내도 확인합니다. Android 16 이상에서는 앱이 보내는 Live Updates 요청을 검증합니다. 알림 승격 여부는 기기와 사용자 설정에 따라 결정됩니다.

`LiveUpdatesDeviceProbe`로 실기기 상태 표시줄을 확인합니다. 기기 소유자 계정에서 `-Pminirp.isolatedTest=true`로 빌드한 앱과 테스트 APK를 설치한 뒤 다음 명령으로 프로브를 실행합니다.

```sh
adb shell am instrument --user 0 -w -r -e inspectLiveUpdates true -e class 'com.minirp.app.LiveUpdatesDeviceProbe#observeBackgroundTurn' com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

최초 실행 시 실기기에서 독립 테스트 앱의 알림을 허용합니다. 테스트는 로컬 모델 응답을 사용해 홈으로 이동한 뒤 답변이 완료되고 알림이 해제되는지 확인합니다. 시스템 허용 여부와 요청의 유효성, 알림 승격 여부도 출력합니다. 알림을 허용한 테스트 앱에서 같은 과정을 반복해 시스템 설정별 결과를 비교할 수 있습니다.

검증한 ColorOS 17에서는 MiniRP의 ‘설정 → 백그라운드 답변 → 실시간 업데이트’에서 앱 알림 설정을 엽니다. ‘플루이드 클라우드에 실시간 활동 표시’를 켜면 답변 생성 중 홈 화면에 플루이드 클라우드가 나타납니다. 테스트 기기에서는 이 옵션이 기본적으로 꺼져 있었으며 꺼진 상태에서도 백그라운드 답변은 완료됩니다.

## 긴 대화 페이지 처리

기기 소유자 계정으로 `TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader` 테스트를 실행하세요. 맨 위로 두 번 빠르게 스크롤하고 매번 해당 이전 페이지 한 개만 요청하며 삽입 후에도 처음 보이는 메시지의 키가 유지되는지 확인하세요. `TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader` 테스트로 긴 로컬 기록이 최신 메시지에서 열리는지 확인하세요.

```sh
adb shell am instrument --user 0 -w -e class com.minirp.app.TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader,com.minirp.app.TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```

`apps/android`에서 최적화된 앱과 테스트 APK를 함께 빌드합니다. 프로파일링 빌드에서만 테스트가 호출하는 인터페이스를 유지합니다. `adb install -r --user 0`으로 앱과 테스트 APK를 차례로 덮어씁니다. Android 12 이상에서 합성 메시지 3,000개로 마이그레이션 후 처음 대화를 여는 시간을 측정합니다. 첫 페이지 도착, 마지막 메시지가 포함된 프레임 제출(`contentFrameMs`), 접근성 트리 표시(`reachedMs`) 시간을 각각 비교합니다.

```sh
./gradlew -Pminirp.optimizeDebug=true -Pminirp.profileTests=true :app:assembleDebug :app:assembleDebugAndroidTest
adb install -r --user 0 app/build/outputs/apk/debug/app-debug.apk
adb install -r --user 0 app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
adb shell am instrument --user 0 -w -e profileLongChat true -e coldLibrary true -e class 'com.minirp.app.PresetFrameTimingTest#profileLongChat' com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```
