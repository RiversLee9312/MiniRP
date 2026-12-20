# macOS (Apple Silicon)

<!-- doc-languages -->
[简体中文](../../../project/macos.md) · [繁體中文](../../zh-TW/project/macos.md) · [English](../../en/project/macos.md) · [日本語](../../ja/project/macos.md) · **한국어** · [Español](../../es/project/macos.md) · [Français](../../fr/project/macos.md) · [Deutsch](../../de/project/macos.md)
<!-- /doc-languages -->

macOS ARM64 데스크톱 빌드는 네이티브 .NET 호스트와 NativeAOT 코어를 사용하며 React WebUI, SQLite Library, ClearScript V8을 공유합니다. 앱 창에는 macOS Cocoa와 WebKit을 사용하고 BrowserAgent에는 검증된 Chromium 런타임을 사용합니다.

## 소스에서 빌드

Apple Silicon Mac에 macOS 15 이상, Xcode Command Line Tools, .NET SDK 10.0.405, Node.js 26 LTS와 Python 3.11+를 준비합니다. 저장소 루트에서 다음 명령을 실행합니다.

```sh
sh eng/build-desktop.sh
./artifacts/desktop/osx-arm64/minirp --user-workspace
```

사용자 지정 작업공간에는 이미 생성한 디렉터리의 물리적 절대 경로를 지정하세요. macOS의 `/tmp`와 `/var`는 시스템 별칭이므로 작업공간의 상위 경로 링크 검증에서 거부됩니다. 다음 방법으로 독립 디렉터리를 만들 수 있습니다. 임시 작업공간 테스트에서도 `TMPDIR`를 해당 물리적 경로로 설정하세요.

```sh
workspace=$(cd "$(mktemp -d)" && pwd -P)
./artifacts/desktop/osx-arm64/minirp --web --no-open "$workspace"
```

기본 출력은 `artifacts/desktop/osx-arm64`이며 빌드 스크립트의 첫 인수로 변경할 수 있습니다. 특정 데이터를 열려면 `minirp`에 작업공간 경로를 전달합니다. `--user-workspace`의 기본 경로는 `~/Library/Application Support/MiniRP`입니다. `--web`은 시스템 브라우저를 열고 `--no-open`은 로컬 WebUI 서비스만 시작합니다. 서비스는 포그라운드에서 실행되며 로컬 전용 접속 링크를 출력합니다. Ctrl+C 또는 SIGTERM으로 종료하면 작업공간이 해제됩니다. NativeAOT 코어를 게시하려면 macOS SDK와 링커가 필요합니다.

`.app`을 빌드할 때는 공식 macOS ARM64 Node.js 26 LTS 배포본을 사용하고 `NODE_RUNTIME_DIR`을 압축 해제한 디렉터리로 지정하세요.

```sh
MINIRP_NODE_RUNTIME="$NODE_RUNTIME_DIR" sh eng/package-macos.sh
open artifacts/installers/MiniRP.app
```

로컬 임시 서명이 적용된 `MiniRP.app`은 기본적으로 `artifacts/installers`에 생성됩니다. Finder에서 열거나 Applications로 옮길 수 있습니다. 다시 빌드할 때는 다른 출력 디렉터리를 지정합니다. `MINIRP_WEB_PREBUILT`로 기존 `wwwroot`를 재사용하고 `MINIRP_BUILD_SCRATCH`로 충분한 공간이 있는 임시 저장 위치를 선택할 수 있습니다.

macOS에서는 Cocoa/WebKit 창이 일반 데스크톱 프로세스의 메인 스레드에서 실행되며 로컬 서비스도 같은 프로세스에서 실행됩니다. 창을 닫거나 ⌘Q를 누르면 서비스가 중지되고 작업공간이 해제됩니다. 접속 링크는 네이티브 창으로 직접 전달됩니다. Finder에서 `.app`을 열면 기본 작업공간은 `~/Library/Application Support/MiniRP`입니다.

표준 빌드는 시스템 프로세스 실행 기능을 직접 사용합니다. `exec`가 `FD_CLOEXEC` 디스크립터를 유지하는 것으로 확인된 로컬 Darwin 호환 환경에서는 별도 빌드에 `MINIRP_MACOS_COMPAT_EXEC=1`을 명시적으로 설정할 수 있습니다. 이 옵션은 호스트에서 사용할 제어된 네이티브 도구 런처를 패키징하고 서명합니다.

앱 번들의 실행 파일은 `Contents/MacOS/minirp`입니다. 네이티브 라이브러리는 `Contents/Frameworks`, 도구는 `Contents/Helpers`, 관리형 런타임과 WebUI는 `Contents/Resources/runtime`에 있습니다. 터미널에서도 실행 파일에 `--web --no-open`과 작업공간 경로를 전달할 수 있습니다. NativeAOT는 주 실행 파일 옆에서 SQLite를 찾으므로 `Contents/MacOS/libe_sqlite3.dylib`는 `Frameworks`의 동일한 라이브러리를 가리키는 상대 링크입니다.

## 브라우저와 선택 도구

- 앱 창은 macOS WebKit을 사용합니다. BrowserAgent는 기본적으로 `/Applications`와 `~/Applications` 순서로 완전한 Google Chrome, Microsoft Edge, Chromium 설치를 찾은 다음 선택적으로 앱에 포함된 Playwright Chromium과 Playwright 캐시를 확인합니다. `MINIRP_BROWSER=chrome`, `msedge` 또는 `chromium`으로 해당 종류를 우선할 수 있습니다. 후보는 Chromium 135 이상과 샌드박스 MCP 검사를 통과해야 합니다. 기본 `.app`에는 서드파티 브라우저가 포함되지 않습니다. 시스템 브라우저를 별도로 설치하거나 `MINIRP_MACOS_BUNDLE_CHROMIUM=1`을 명시적으로 설정하고 원래 서명과 완성된 앱 번들의 무결성을 검증합니다.
- PDF 메타데이터, 페이지 및 영역 렌더링, 이미지 PDF 변환에는 앱과 함께 빌드되는 네이티브 CoreGraphics 및 ImageIO 도구를 사용합니다. Poppler와 img2pdf를 별도로 설치할 필요가 없습니다.
- Linux Workspace는 ARM64 QEMU TCG, mapped-xattr 지원 VirtIO 9p와 공유 Alpine 이미지를 사용합니다. `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME`, `MINIRP_LAYERFS_RUNTIME`에 검증된 이미지, QEMU, 서명된 LayerFS 도구를 지정합니다. [컨테이너](agent-container.md) 및 [LayerFS](../../../../eng/container/layerfs/README.md)를 참조합니다.
- Python, Ninja, pkg-config, GLib, Pixman, libslirp가 준비된 Mac에서는 검증한 QEMU 11.1.4 소스를 `sh eng/container/build-qemu.sh macos <소스-디렉터리> <빌드-디렉터리>`로 빌드할 수도 있습니다. 로컬 개발에서 `MINIRP_QEMU`를 `<빌드-디렉터리>/macos/qemu-system-aarch64`로 설정한 후 `node eng/container/verify-macos.mjs "$MINIRP_QEMU"`를 실행하여 QMP, TCG 및 네트워크 장치를 확인합니다. 배포 시에는 링크된 의존성과 라이선스도 수집하고 검증해야 합니다.
- 배포 또는 앱 포함에는 `python3 eng/container/prepare-macos.py "$MINIRP_QEMU" <new-runtime-directory> --licenses <actual-library-license-directory>`로 별도 복사본에 의존 라이브러리를 수집, 상대 경로 재배치 및 서명한다. QMP 검사 성공 후 출력 경로를 `MINIRP_QEMU_RUNTIME`으로 설정한다. 명시적 호환 빌드는 `--launcher <signed-minirp-exec>`를 추가할 수 있다. 앱 번들 재배치 및 서명 후 QMP를 다시 검사한다.
- 스레드 신호 전달이 불완전한 Darwin ARM64 호환 환경에서는 별도의 QEMU 11.1.4 소스 및 빌드 디렉터리를 사용하고 빌드 스크립트 실행 시 `MINIRP_QEMU_MACOS_COMPAT=1`을 명시합니다. 중첩 상대 dylib 경로를 사용하는 로컬 QEMU 런타임은 외부 디렉터리에 유지하고 `MINIRP_QEMU`로 실행 파일을 선택합니다. 앱에 포함하기 전에 실제 로드 경로가 앱의 네이티브 코드 배치와 일치하는지 확인하세요.
- 이 명시적 호환 빌드는 최소 ARM64 TCG 헤드리스 시스템 에뮬레이터로 제한되며 실제 POSIX 신호 전달을 사용한다. `test-coroutine`과 `test-darwin-arm64-signals`를 실행한다. 일반 Apple Silicon은 QEMU 기본 코루틴 및 신호 구현을 사용한다.
- 호스트의 Curl, FFmpeg, FFprobe는 MiniRP 전용 Asset I/O 빌드를 사용합니다. [컨테이너 빌드 가이드](agent-container.md)의 버전에 맞춰 소스와 종속성을 준비하고 Apple Silicon Mac에서 `eng/curl/build.sh macos`, `eng/ffmpeg/dependencies.sh macos`, `eng/ffmpeg/build.sh macos`를 실행합니다. 나머지 인수는 Linux와 동일합니다. CMake, Ninja, pkg-config도 필요합니다. 소스 아카이브에는 macOS 기본 tar를 사용합니다. 결과를 `artifacts/curl-runtime/macos` 및 `artifacts/ffmpeg-complete-runtime/macos`에 두거나 `MINIRP_CURL_RUNTIME`, `MINIRP_FFMPEG_RUNTIME`을 설정합니다. Asset I/O에는 전용 바이너리를 사용하세요. 전체 런타임을 배포할 때 `eng/ffmpeg/package-source.py`에 `--macos`를 지정해 네 대상의 대응 소스를 합칩니다. macOS CMake 종속성 포트에 Unix Makefiles를 사용하려면 새로운 종속성 빌드 디렉터리에서 `MINIRP_FFMPEG_CMAKE_GENERATOR='Unix Makefiles' sh eng/ffmpeg/dependencies.sh macos <빌드 디렉터리>`를 실행하고 `MINIRP_FFMPEG_DEPS`를 해당 `installed/arm64-minirp-osx-make` 디렉터리로 설정합니다. 기본 생성기는 그대로 사용할 수 있으며 Meson 포트는 계속 Ninja를 사용합니다. 실제 Mac triplet이 대응 소스에 포함됩니다.
- 버전이 일치하는 `ffmpeg-source.zip`를 `python3 eng/ffmpeg/reuse-source.py <아카이브> <새-디렉터리>`로 재사용하여 FFmpeg, x264 및 의존성 소스 아카이브를 복원하고 검증합니다. `VCPKG_DOWNLOADS`를 복원된 `downloads` 디렉터리로 지정하여 중복 다운로드를 피할 수 있습니다.

## 검증

```sh
dotnet run --project tests/MiniRP.Core.Tests
npm ci
node tests/desktop-web-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-backend-process-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-macos-window-smoke.mjs ./artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib
node tests/desktop-macos-app-smoke.mjs ./artifacts/installers/MiniRP.app/Contents/MacOS/minirp
```

WebUI 스모크 테스트는 임시 작업공간과 로컬 모의 모델을 사용합니다. `MINIRP_TEST_BROWSER=chrome`으로 설치된 Chrome을 선택할 수 있습니다. 대상 Mac에서 SQLite, V8, 브라우저 수집, 첨부파일, Curl, FFmpeg, Linux 작업 컨테이너의 첫 호출과 종속성이 없는 경우를 모두 검증합니다.

`node eng/media/macos/verify-browser.mjs <node_modules가 포함된 실제 런타임 디렉터리> <브라우저 실행 파일 절대 경로>`로 격리된 프로필에서 샌드박스 MCP의 `about:blank` 탐색, 평가 및 종료를 확인합니다. `dotnet run --project tests/MiniRP.Core.Tests -- --filter FullyQualifiedName~BrowserTests.PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary`는 BrowserAgent의 실제 시스템 브라우저 검색과 로컬 긴 페이지 전체 캡처를 확인합니다.
