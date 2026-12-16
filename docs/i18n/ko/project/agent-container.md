<a id="topic-1"></a>

# 에이전트 컨테이너

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · **한국어** · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Android, Windows, Linux는 동일한 x86-64 Alpine 이미지와 플랫폼별 헤드리스 QEMU를 사용한다. ChatAgent, PresetAgent, PluginAgent는 `Workspace`를 활성화할 수 있다. PresetAgent와 소속 PluginAgent는 프리셋 작업 공간과 허가된 Asset을 공유한다. `workspace.execute`를 선언한 플러그인은 `api.Storage.getContainer("workspace")`로 현재 Linux 컨테이너의 ContainerURL을 얻는다. 호스트 FFmpeg와 cURL은 가상 머신 없이 동작하며 대개 더 빠르다. FFmpeg는 하드웨어 가속도 이용할 수 있다.

- `api.Workspace.shell({command, seconds?, memoryMiB?, async?})`는 `/workspace`에서 Bash를 실행해 종료 코드와 합친 출력을 반환한다. 동기 호출은 최대 1 MiB의 UTF-8 텍스트를 Code Mode에 반환한다. 잘린 결과에는 `outputTruncated`와 `outputBytes`가 포함된다. 비동기 Shell 호출은 `dbKey`와 출력 `assetUrl`을 반환합니다. 같은 세션에서 Workspace Stub의 `shellJobs`를 읽으세요. `stateFlow`로 상태를 수집하거나 `current()`로 최신 상태를 읽은 다음 `dbKey`로 필터링합니다. 수집을 종료해도 작업은 계속됩니다.
- 여러 턴에 걸쳐 Shell 결과를 받으려면 `await api.Hooks.watch(workspace.shellJobs)`로 구독하세요. 받은 편지함의 알림에 작업의 `dbKey`가 포함됩니다.
  `api.Hooks.watch({key})`로 다음 모델 호출 전 갱신을 구독하고 `api.Library.openDB(await api.Storage.getLibrary("memory"))`로 `running`, `failed`, `success` 상태를 확인한다. 0이 아닌 종료 코드, 시간 초과, 128 MiB 출력 한도 도달 또는 중단 시 `failed`로 표시되며 수집한 출력은 남는다.

`shell`, `Curl`, `FFmpeg`, `FFprobe`의 `seconds`는 선택적 제한 시간이다. 생략하면 완료되거나 취소될 때까지 실행된다.
- 이미지에는 Alpine `apk`, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep(`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd`, GNU diffutils가 있다. 세 플랫폼의 사용자 모드 네트워크와 도구 인수는 같다.
- 세션 파일과 Linux 작업 공간 간에 복사 (`assets`, `container`).

```js
const root = await api.Storage.getContainer("workspace");
const file = await api.ContainerFS.getFile(root, path, {create:true});
const output = await api.ContainerFS.open(file, ["write"]);
try {
    const input = await api.Assets.open(source);
    try { await api.Assets.write(output, input.body); }
    finally { await input.close(); }
} finally { await api.ContainerFS.close(output); }
```

- `api.ContainerFS.open(file, ["read"])` → `api.Assets.open(url)` → `api.Assets.write(target, input.body)`.
- `Curl`를 따로 활성화해 `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`를 호출할 수 있다. `args`에는 명령 이름을 뺀 curl 인수 배열을 넣는다. 파일 인수는 Asset URL로 쓰고 `readAssets`나 `writeAssets`에 선언한다. `-o` 같은 명시적 대상은 성공해야 커밋된다. `stdinAsset`로 표준 입력을 주며 표준 출력은 Asset에 저장한다. 기존 쓰기 가능 파일은 `assetUrl`로 지정한다. Asset 하나의 상한은 128 MiB다. 호스트가 별도로 빌드한 curl을 제공하므로 Room VM을 기다릴 필요가 없다.

<a id="topic-2"></a>

## 호스트 미디어 스킬

`FFmpeg`와 `FFprobe`는 개별 활성화하며 `Curl`와 같은 Asset 권한을 사용한다. `args`에는 프로그램 이름 없이 원래 인수를 넣는다. 입력은 `readAssets`, 출력은 `writeAssets`에 선언한다. `stdinAsset`와 `pipe:0`로 표준 입력을 주고 `pipe:1`로 표준 출력을 쓰면 결과에 `assetUrl`가 담긴다. 성공한 후에만 출력 파일을 커밋한다.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url], readAssets: [url]})
```

호스트가 FFmpeg를 제공하면 ChatAgent, EnvAgent, PresetAgent, SearchAgent, BrowserAgent, PluginAgent와 플러그인이 만든 TemporaryAgent가 두 스킬을 쓸 수 있다. TemporaryAgent는 표준 출력으로 현재 세션에 임시 Asset을 만들 수 있다.

`image2` 입력은 `minirp:frame-%d`로 0부터 `readAssets`의 선언 순서대로 이미지를 읽는다. JPEG 한 장을 출력하려면 `image2`의 대상을 선언된 쓰기 가능 Asset으로 지정한다. `lavfi`로 테스트 영상과 음원을 생성할 수 있다.

외부 필터 리소스도 Asset으로 제공한다. Whisper의 `model`에는 whisper.cpp 모델, `arnndn`의 `model`에는 잡음 제거 모델, OCR의 `datapath`에는 `language`에 맞는 traineddata 파일 하나를 제공한다. `drawtext`의 `fontfile`와 자막 필터의 `fontsdir`에는 글꼴 파일 Asset을 넣는다.

- 미디어를 조사하려면 `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`를 전달한다. `ffprobe`는 짧은 텍스트 결과와 표준 출력 Asset을 반환한다.
- 변환할 때 쓰기 가능 Asset을 만들고 `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`를 전달한다. Asset URL에는 확장자가 없으므로 `-f`로 출력 형식을 지정한다.
- H.264 MP4는 `-c:v libx264 -pix_fmt yuv420p -f mp4`로 인코딩하고 `-preset`와 `-crf`로 속도와 품질을 조절한다. 2패스는 `-passlogfile <log-asset-url> -x264-params mbtree=0`를 사용해 첫 패스에 로그 Asset을 출력으로 선언하고 두 번째 패스에 같은 URL을 입력으로 선언한다.

호스트는 별도 프로세스에서 FFmpeg CLI를 실행한다. 공유 라이브러리의 AVIO 콜백으로 바이너리를 전송하고 선언된 Asset을 청크 단위로 임시 저장해 CLI와 x264가 임의 접근할 수 있게 한다. 배포되는 FFmpeg 런타임에는 `libx264`가 포함되며, 전체 런타임에는 GPL 3.0 이상이 적용된다. 지원 기능은 `-formats`, `-encoders`, `-decoders`, `-filters`로 확인한다. 원격 미디어는 `curl`로 받는다. 장치 캡처, 네트워크 프로토콜, 호스트 경로를 직접 사용하는 필터와 분할 형식은 제외된다.

작업 공간을 처음 사용할 때 가상 머신을 시작한다. Room을 여는 것만으로는 디스크를 만들지 않는다. 시스템은 읽기 전용 XZ 압축 SquashFS이며 홈 디렉터리 `/workspace`는 별도 희소 ext4 디스크다. 커널, 프로세스, 임시 디렉터리를 재사용하고 백그라운드 출력을 작업 공간에 저장할 수 있다. 체크포인트 생성 중에는 ext4를 잠깐 동결하고 Room을 나가면 디스크를 저장하고 종료한다.

Room마다 게스트 메모리는 최대 2 GiB이며 QEMU가 필요할 때 할당한다. 게스트가 cgroup v2 메모리 제어를 지원하면 `memoryMiB`로 명령과 자식 프로세스의 한도를 더 낮출 수 있다. 이미지의 Alpine 버전에 맞춰 musl을 다시 빌드하며 pthread 기본 스택은 8 MiB다. Android ARM64는 microVM과 TCG를 사용하고 Windows x64는 가능한 경우 WHPX를 우선하며 TCG도 지원한다.

Linux user-mode의 `-R`는 게스트 가상 주소를 예약한다. x86-64의 상위 vsyscall 페이지가 `-R 4G` 범위 밖에 있어 Android ARM64의 PRoot 시제품은 시작에 실패한다. [QEMU 옵션](https://www.qemu.org/docs/master/user/main.html) · [x86-64 로더 소스](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.4/linux-user/x86_64/elfload.c)

체크포인트는 ext4 메타데이터를 포함해 작업 디스크에서 0이 아닌 페이지만 저장한다. 256 KiB 단위로 콘텐츠 해시를 이용해 중복을 제거하고 Brotli로 압축한다. 전체 보관 파일은 프리셋 세션, 채팅, 분기가 참조하는 페이지를 포함한다. 가져올 때 크기와 SHA-256을 검사한다. 분기하면 선택한 메시지의 상태를 복원한다. 패키지 빌드 시 `eng/container/guest.py`와 `guest.sha256`을 대조하므로 스크립트 변경 후 공용 이미지를 다시 빌드한다.

이력에는 세션 원본과 세계 스냅샷을 저장하고 복원할 때 전문 검색 색인을 다시 만든다. 현재 색인은 메모와 회상 가능한 메시지를 담으며 보관 접두사로 원문을 검색한다. 이력을 로컬에서 압축해도 내보내기 형식은 유지된다. 삭제 세션은 압축 휴지통에 30일간 보관한다. 정리 시 참조 중인 이력은 유지하고 만료된 중단 VM 작업 공간과 Android 가져오기·내보내기 임시 파일을 지운다.

<a id="topic-3"></a>

## 빌드

1. x86-64 Linux 또는 WSL에서 root로 `sh eng/container/build-image.sh <repo-root>/artifacts/container-image`를 실행한다. curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, C 컴파일러, make, binutils, patch가 필요하다. Android, Windows, Linux 모두 같은 빌드의 이미지, 체크섬 목록, `ROOM_VM` 표시를 사용한다. 읽기 전용 이미지에 Python 소스와 시작 및 자주 쓰는 모듈의 바이트코드를 유지한다. 그 밖의 바이트코드 캐시는 해당 소스가 있는 경우에만 제외한다.
2. Android는 서명을 검증한 Termux aarch64 패키지에서 헤드리스 QEMU와 의존성을 풀거나 `eng/container/build-qemu.sh android`로 최소 런타임을 빌드한다. 같은 QEMU 버전에 Termux 패치와 `eng/container/qemu-android-bionic.patch`을 적용하고 NDK 컴파일러와 의존 경로를 설정한다. readelf와 patchelf를 준비하고 `python3 eng/container/prepare-android.py <termux-prefix> artifacts/container-runtime/android`를 실행한다. 직접 빌드한 파일은 `--executable`로 지정한다. `eng/build-android.ps1`로 빌드한다. 이전 이미지 때문에 빈 공간이 남지 않도록 배포 APK는 깨끗한 Gradle 출력에서 만든다. SquashFS는 APK에서 직접 읽기 전용으로 열고 커널과 initrd는 회수 가능한 캐시에 둔다.
3. Windows에서는 QEMU 프로젝트가 안내하는 배포처에서 설치하거나 압축을 푼 후 `eng/container/prepare-windows.ps1 -Qemu <qemu-dir> -Destination artifacts/container-runtime/windows`, `eng/build-desktop.ps1` 순으로 실행한다. 데스크톱 빌드에 x86-64 대상, 의존성, 이미지가 복사된다. 새 디렉터리에 풀어 실행해 PATH에 설치된 QEMU 없이 동작하는지 확인한다. 경량 버전은 Linux에서 MinGW-w64(WHPX VMX 정의 포함), GLib, zlib, 대상용 pkg-config를 준비하고 `sh eng/container/build-qemu.sh windows <source> <build>` 명령으로 QEMU 11.1.4을 빌드한다. Windows에서 `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination artifacts/qemu-headless` 명령을 실행하고 패키지 빌드 시 `-QemuRuntime artifacts/qemu-headless` 옵션을 지정한다. 기존 배포판도 사용할 수 있다.
4. `eng/curl/build.sh`로 호스트 curl을 빌드한다. curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4, Mozilla CA 번들을 준비한다. Android는 OpenLDAP 2.6.16과 Linux 호스트용 NDK도 필요하다. Linux는 시스템 OpenLDAP 개발 라이브러리를 쓰며 `eng/curl/build.sh linux`로 빌드할 수 있다. 대상에 맞게 `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows`, `artifacts/curl-runtime/linux`에 출력한다. `--version`로 프로토콜과 기능을 확인한다.
5. Linux 호스트는 배포판의 `qemu-system-x86_64`를 쓰거나 `MINIRP_QEMU_RUNTIME`로 호환 QEMU를 포함할 수 있다. `eng/build-desktop.sh`를 사용해 Linux 데스크톱 WebUI를 빌드한다. 같은 Alpine 이미지를 사용한다.
6. [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases)을 검증하고 압축을 푼 후 [x264](https://www.videolan.org/developers/x264.html) 리비전 `31e19f92f00c7003fa115047ce50978bc98c3a0d`를 준비한다. vcpkg는 `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`로 고정한다. `VCPKG_ROOT`를 설정하고 `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>`를 실행한 뒤 출력된 대상 접두 경로를 `MINIRP_FFMPEG_DEPS`에 지정한다. Python 3.11 이상, CMake, Ninja, autoconf-archive를 포함한 Autotools, pkg-config, 대상 C/C++ 도구 체인을 준비해 `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`을 실행한다. Linux에는 zlib, libva, libdrm 개발 패키지가 필요하다. Windows는 MinGW-w64를 쓰며 런타임 라이선스는 `MINIRP_MINGW_LICENSE`로 지정한다. Android는 `ANDROID_NDK_ROOT`의 Linux 호스트용 NDK를 쓴다. 기본 패키징 경로는 `artifacts/ffmpeg-complete-runtime/<platform>`이며 Windows와 Android는 `-FfmpegRuntime`, Linux는 `MINIRP_FFMPEG_RUNTIME`로 바꿀 수 있다. 설치 패키지에는 GPL 본문과 `ffmpeg-source.sha256`이 포함된다. 세 플랫폼의 런타임을 빌드한 후 앱을 패키징하기 전에 `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime` 명령을 실행한다. 공통 파일 `ffmpeg-source.zip` 을 같은 GitHub 릴리스에 첨부하고 각 설치 패키지의 체크섬 파일을 확인한다. 소스는 앱 정보에서 다운로드할 수 있다.

[QEMU 실행 옵션](https://www.qemu.org/docs/master/system/invocation.html), [WHPX 가속](https://www.qemu.org/docs/master/system/whpx.html), [Termux 헤드리스 QEMU](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless), [ext4 저널](https://docs.kernel.org/filesystems/ext4/journal.html) 참고.
