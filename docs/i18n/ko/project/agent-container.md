<a id="topic-1"></a>

# 에이전트 컨테이너

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · **한국어** · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Windows, Linux, macOS는 헤드리스 QEMU를 사용하고 Android는 단일 APK의 PRoot를 사용합니다. 네 플랫폼은 Alpine 3.25 ARM64 사용자 공간과 LayerFS 파일 버전을 공유합니다. 각 작업 공간은 영구 디렉터리를 가지며 데스크톱은 VirtIO 9p, Android는 PRoot를 사용합니다. ChatAgent, PresetAgent는 `Workspace`를 활성화할 수 있다. PresetAgent는 프리셋 공용 작업 공간과 허가된 Asset을 사용한다. `workspace.execute`를 선언한 플러그인은 `api.Storage.getContainerAssetURL("workspace", {})`로 현재 Linux 컨테이너의 ContainerURL을 얻는다. 호스트 FFmpeg와 cURL은 가상 머신 없이 동작하며 대개 더 빠르다. FFmpeg는 하드웨어 가속도 이용할 수 있다.

`Workspace.shell(input)`은 현재 실행 안에서 결과를 기다리며 stdout과 stderr를 합쳐 게스트 출력 한도까지 완전히 전달하고 초과하면 명확히 실패합니다. `Workspace.startShell(input)`은 `ValueTask<ShellController,ShellOutput>`를 반환합니다. Shell 작업은 시작한 세션의 Outbox가 관리하며, 생성한 `exec`가 끝나도 작업을 취소하지 않습니다. `task.watch()`로 `SharedFlow<ShellOutput>`을, `task.readHistory({cursor?,limit?})`로 기록을(인수를 생략하면 기본 기록) 읽고 `task.controller.cancel()`로 취소를 요청합니다. `const outbox = await api.Skills.open("Outbox")` 후 `outbox.listTasks()`와 `outbox.getTask({id})`로 같은 작업 참조를 얻습니다. 종료 상태에는 시작 시 정해져 전체 출력을 기록하는 고유 AssetURL이 있으며 리소스 권한이 적용됩니다. 출력 값은 크기에 따라 Asset으로 바뀌지 않습니다. 기존 `waitShell`, `watchShell`, `cancelShell`은 제거되었고 `startShell`은 더 이상 `StateFlow`를 공개하지 않습니다.

`shell`, `Curl`, `FFmpeg`, `FFprobe`의 `seconds`는 선택적 제한 시간이다. 생략하면 완료되거나 취소될 때까지 실행된다.
- 이미지에는 Alpine `apk`, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep(`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd`, GNU diffutils가 있다. 데스크톱 QEMU는 공통 사용자 모드 네트워크를, Android PRoot는 호스트 네트워크를 사용합니다. 도구 인수는 공통입니다.
- 세션 파일과 Linux 작업 공간 간에 복사 (`Assets`, `container`).

```js
const root = await api.Storage.getContainerAssetURL("workspace", {});
const file = await api.ContainerFS.getFile(root, path, {create:true});
const output = await api.ContainerFS.open(file, ["write"]);
try {
    const input = await api.Assets.openRead(source);
    try { await input.body.pipeTo(await api.Assets.openWrite(output)); }
    finally { await input.close(); }
} finally { await api.ContainerFS.close(output); }
```

- `api.ContainerFS.open(file, ["read"])` → `api.Assets.openRead(url)` → `input.body.pipeTo(await api.Assets.openWrite(target))`.
- `Curl`를 따로 활성화해 `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`를 호출할 수 있다. `args`에는 명령 이름을 뺀 curl 인수 배열을 넣는다. 파일 인수는 Asset URL로 쓰고 `readAssets`나 `writeAssets`에 선언한다. `-o` 같은 명시적 대상은 성공해야 커밋된다. `stdinAsset`로 표준 입력을 주며 표준 출력은 Asset에 저장한다. 기존 쓰기 가능 파일은 `assetUrl`로 지정한다. Asset 하나의 상한은 128 MiB다. 호스트가 별도로 빌드한 curl을 제공하므로 Room VM을 기다릴 필요가 없다.

## Android 작업 컨테이너

Android Linux 작업 공간은 앱 APK 안의 PRoot를 사용합니다. PRoot는 Android 커널, 앱의 시스템 실행 권한과 루프백 주소를 포함한 호스트 네트워크를 공유합니다. 각 실행에 별도의 루트, 작업 공간 및 임시 디렉터리를 사용합니다. 앱 수준의 경로 및 프로세스 제한은 신뢰할 수 있는 명령과 승인된 플러그인을 위한 것입니다. PRoot는 독립적인 게스트 커널 보안 영역을 제공하지 않습니다.

네 플랫폼은 LayerFS Store, Project, Branch, Commit을 공유합니다. 체크포인트는 게스트나 PRoot 추적 프로세스를 정지시킨 후 변경분을 커밋합니다. 변경이 없으면 기존 Commit을 재사용하고 같은 버전을 정상 재시작할 때 파일을 복사하지 않습니다. 정상 명령의 백그라운드 프로세스는 유지되며 취소 또는 시간 초과 시 해당 후손을 종료하고 저장 후 다른 작업을 재개합니다. 종료 시 모든 후손을 정리합니다. PRoot의 `memoryMiB`는 프로세스별 주소 공간 제한입니다.

메타데이터를 무손실 표현할 수 없거나 권한·I/O 오류가 발생하면 새 커밋을 거부하고 기존 저장 버전을 유지합니다. 이전 디스크는 읽기 전용 마이그레이션과 복구용으로 보존합니다.



<a id="workspace-recovery"></a>

## 이전 작업 공간 복구

이전 ext4 체크포인트에 처음 접근하면 원본 블록을 검증하고 읽기 전용 변환기로 파일과 메타데이터를 가져온 뒤 LayerFS 버전을 검증하여 참조를 갱신합니다. 원본 디스크, 과거 분기 및 복구 사본을 보존합니다. 이전 ELF, Python과 npm 네이티브 종속성을 필요할 때 다시 빌드합니다. 검증된 이전 서명 플러그인은 소유 프리셋 복구까지 비활성 상태이며 다른 프리셋은 사용할 수 있습니다.

앱을 종료하고 원본 작업 공간을 백업하세요. 현재 저장소 SDK로 체크포인트를 검증하거나 별도 복구 사본을 만듭니다. 프리셋과 방의 UUID를 지정하고 공유 컨테이너는 `room`에 `preset`을 사용합니다. 새 디렉터리는 원본 외부의 존재하지 않는 경로여야 합니다. `source`에는 전체 원본 작업 공간 경로를, `newWorkspace`에는 독립 복사본 경로를 지정합니다. 검증된 원래 서명자가 이전 플러그인을 업데이트하면 호스트는 이전 서명 패키지를 복구 사본으로 유지합니다.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

오프라인 복구는 앱을 종료한 후 원래 체크포인트를 존재하지 않는 새 디렉터리로 내보냅니다. 결과에는 `workspace.raw`, `checkpoint.json`, `SHA256SUMS` 및 존재하는 preARM 사본이 포함됩니다.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export-container-original "$source" "$preset" "$room" "$newDirectory"
```

<a id="topic-2"></a>

## 호스트 미디어 스킬

`FFmpeg`와 `FFprobe`는 개별 활성화하며 `Curl`와 같은 Asset 권한을 사용한다. `args`에는 프로그램 이름 없이 원래 인수를 넣는다. 입력은 `readAssets`, 출력은 `writeAssets`에 선언한다. `stdinAsset`와 `pipe:0`로 표준 입력을 주고 `pipe:1`로 표준 출력을 쓰면 결과에 `assetUrl`가 담긴다. 성공한 후에만 출력 파일을 커밋한다.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url.href], readAssets: [url]})
```

호스트가 FFmpeg를 제공하면 ChatAgent, EnvAgent, PresetAgent, TemporaryAgent가 두 스킬을 쓸 수 있다. TemporaryAgent는 표준 출력으로 현재 세션에 임시 Asset을 만들 수 있다.

`image2` 입력은 `minirp:frame-%d`로 0부터 `readAssets`의 선언 순서대로 이미지를 읽는다. JPEG 한 장을 출력하려면 `image2`의 대상을 선언된 쓰기 가능 Asset으로 지정한다. `lavfi`로 테스트 영상과 음원을 생성할 수 있다.

외부 필터 리소스도 Asset으로 제공한다. Whisper의 `model`에는 whisper.cpp 모델, `arnndn`의 `model`에는 잡음 제거 모델, OCR의 `datapath`에는 `language`에 맞는 traineddata 파일 하나를 제공한다. `drawtext`의 `fontfile`와 자막 필터의 `fontsdir`에는 글꼴 파일 Asset을 넣는다.

- 미디어를 조사하려면 `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`를 전달한다. `ffprobe`는 짧은 텍스트 결과와 표준 출력 Asset을 반환한다.
- 변환할 때 쓰기 가능 Asset을 만들고 `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`를 전달한다. Asset URL에는 확장자가 없으므로 `-f`로 출력 형식을 지정한다.
- H.264 MP4는 `-c:v libx264 -pix_fmt yuv420p -f mp4`로 인코딩하고 `-preset`와 `-crf`로 속도와 품질을 조절한다. 2패스는 `-passlogfile <log-asset-url> -x264-params mbtree=0`를 사용해 첫 패스에 로그 Asset을 출력으로 선언하고 두 번째 패스에 같은 URL을 입력으로 선언한다.

호스트는 별도 프로세스에서 FFmpeg CLI를 실행한다. 공유 라이브러리의 AVIO 콜백으로 바이너리를 전송하고 선언된 Asset을 청크 단위로 임시 저장해 CLI와 x264가 임의 접근할 수 있게 한다. 배포되는 FFmpeg 런타임에는 `libx264`가 포함되며, 전체 런타임에는 GPL 3.0 이상이 적용된다. 지원 기능은 `-formats`, `-encoders`, `-decoders`, `-filters`로 확인한다. 원격 미디어는 `curl`로 받는다. 장치 캡처, 네트워크 프로토콜, 호스트 경로를 직접 사용하는 필터와 분할 형식은 제외된다.

데스크톱 QEMU는 작업 공간에 처음 접근할 때 실행됩니다. 읽기 전용 SquashFS ARM64 게스트는 VirtIO 9p로 영구 `/workspace` 디렉터리를 이용합니다. 이후 커널, 프로세스, 임시 디렉터리를 재사용합니다. 체크포인트에서 게스트를 정지시키고 Room에서 나갈 때 저장을 확인하고 종료합니다.

QEMU 모드에서 Room마다 게스트 메모리는 최대 2 GiB이며 필요할 때 할당한다. 게스트가 cgroup v2 메모리 제어를 지원하면 `memoryMiB`로 명령과 자식 프로세스의 한도를 더 낮출 수 있다. 이미지의 Alpine 버전에 맞춰 musl을 다시 빌드하며 pthread 기본 스택은 8 MiB다. 데스크톱 플랫폼에서 ARM virt, GICv3, cortex-a72, VirtIO MMIO와 TCG를 사용하며 커널과 initrd를 직접 부팅한다.

작업 공간 버전은 불변 LayerFS 콘텐츠 트리, 중복 제거된 파일 객체와 분기 참조를 사용합니다. 범위 지정 아카이브는 선택한 기록과 필요한 조상만 포함하며 콘텐츠와 식별자를 검증합니다. 복원은 영구 디렉터리에 변경분을 적용합니다. 패키징 전 `guest.sha256`으로 게스트 스크립트와 이미지를 확인합니다.

명시적 아카이브 가져오기는 같은 볼륨의 비공개 후보 Store에서 내용을 재생하고 검증한 뒤 원자적으로 게시합니다. 대상 Store 데이터베이스와 입력 아카이브를 위한 임시 공간을 확보하세요. 일반 Commit, 버전 변경, 정상 재시작에는 전체 Store 복사가 없습니다.

기록은 원본 대화와 세계 스냅샷을 보존하고 복원 시 전문 검색 인덱스를 재구축합니다. 삭제된 대화의 보존 기간은 그대로 적용되며 영구 작업 디렉터리는 자동 정리하지 않고 참조된 LayerFS 기록을 유지합니다.

<a id="topic-3"></a>

## 빌드

1. x86-64 Linux 또는 WSL에서 root로 `sh eng/container/build-image.sh <repo-root>/artifacts/container-image`를 실행한다. curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, C 컴파일러, make, binutils, patch가 필요하다. Windows, Linux, macOS는 이 빌드의 이미지, 체크섬, `ROOM_VM`, `ARM64_VIRT`, `HOST_FFMPEG`, `LAYERFS_WORKSPACE` 표시를 사용한다. Android PRoot는 같은 루트 이미지로 사용자 공간 리소스를 생성한다. 읽기 전용 이미지에 Python 소스와 시작 및 자주 쓰는 모듈의 바이트코드를 유지한다. 그 밖의 바이트코드 캐시는 해당 소스가 있는 경우에만 제외한다. x64 빌드 호스트는 전용 빌드 네임스페이스에 qemu-aarch64-static을 등록해 chroot에서 AArch64 실행 파일을 직접 실행할 수 있어야 하며 AArch64 C 교차 컴파일러와 대상 컴파일러 런타임도 필요하다.
2. Android는 [PRoot 빌드 가이드](../../../../eng/container/proot/README.md)와 [LayerFS 빌드 가이드](../../../../eng/container/layerfs/README.md)에 따라 브리지와 읽기 전용 변환기를 빌드하고 `eng/build-android.ps1 -ProotRuntime <디렉터리> -LayerfsRuntime <디렉터리>`를 실행합니다. APK에는 QEMU가 없습니다.
3. Windows x64에는 고정 QCW 및 MiniRP VirtFS 패치가 적용된 QEMU 11.1.4가 필요합니다. Linux/WSL에서 MinGW-w64, GLib, zlib, Ninja, 교차 pkg-config를 준비하고 `sh eng/container/build-qemu.sh windows <검증된 소스> <빌드 디렉터리>`를 실행합니다. Windows에서 `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination <런타임 디렉터리>`로 DLL을 수집합니다. `eng/build-desktop.ps1 -QemuRuntime <디렉터리> -LayerfsRuntime <디렉터리>`로 빌드하고 시스템 PATH 없이 검증합니다.
4. `eng/curl/build.sh`로 호스트 curl을 빌드한다. curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4, Mozilla CA 번들을 준비한다. Android는 OpenLDAP 2.6.16과 Linux 호스트용 NDK도 필요하다. Linux는 시스템 OpenLDAP 개발 라이브러리를 쓰며 `eng/curl/build.sh linux`로 빌드할 수 있다. 대상에 맞게 `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows`, `artifacts/curl-runtime/linux`에 출력한다. `--version`로 프로토콜과 기능을 확인한다.
5. Linux x64와 Apple Silicon Mac은 VirtIO 9p와 mapped-xattr을 지원하는 QEMU가 필요합니다. `MINIRP_QEMU_RUNTIME`, `MINIRP_LAYERFS_RUNTIME`을 설정하고 [LayerFS 빌드 가이드](../../../../eng/container/layerfs/README.md)와 [macOS 가이드](macos.md)를 참조하여 실제 게스트와 호스트를 검증합니다.
6. [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases)을 검증하고 압축을 푼 후 [x264](https://www.videolan.org/developers/x264.html) 리비전 `31e19f92f00c7003fa115047ce50978bc98c3a0d`를 준비한다. vcpkg는 `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`로 고정한다. `VCPKG_ROOT`를 설정하고 `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>`를 실행한 뒤 출력된 대상 접두 경로를 `MINIRP_FFMPEG_DEPS`에 지정한다. Python 3.11 이상, CMake, Ninja, autoconf-archive를 포함한 Autotools, pkg-config, 대상 C/C++ 도구 체인을 준비해 `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`을 실행한다. Linux에는 zlib, libva, libdrm 개발 패키지가 필요하다. Windows는 MinGW-w64를 쓰며 런타임 라이선스는 `MINIRP_MINGW_LICENSE`로 지정한다. Android는 `ANDROID_NDK_ROOT`의 Linux 호스트용 NDK를 쓴다. 기본 패키징 경로는 `artifacts/ffmpeg-complete-runtime/<platform>`이며 Windows와 Android는 `-FfmpegRuntime`, Linux는 `MINIRP_FFMPEG_RUNTIME`로 바꿀 수 있다. 설치 패키지에는 GPL 본문과 `ffmpeg-source.sha256`이 포함된다. 세 플랫폼의 런타임을 빌드한 후 앱을 패키징하기 전에 `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime` 명령을 실행한다. 공통 파일 `ffmpeg-source.zip` 을 같은 GitHub 릴리스에 첨부하고 각 설치 패키지의 체크섬 파일을 확인한다. 소스는 앱 정보에서 다운로드할 수 있다.

배포 시 데스크톱 QEMU와 포함된 라이브러리의 `qemu-source-desktop.zip`, 공유 Alpine의 `container-source-all.zip`, Android PRoot의 `proot-source-android.zip`, 읽기 전용 마이그레이션 도구의 `legacy-source-all.zip`을 제공합니다. 소스 수집은 `eng/container/package-source.py`, `eng/container/package-image-source.py`, `eng/container/proot/collect-source.py`, `eng/container/layerfs/legacy/package-source.py`를 사용하며, 실제 포함된 macOS 라이브러리 소스도 제공합니다.



[QEMU 실행 옵션](https://www.qemu.org/docs/master/system/invocation.html), [ARM virt](https://www.qemu.org/docs/master/system/arm/virt.html), [Termux PRoot](https://github.com/termux/proot/tree/v5.1.107.105), [ext4 저널](https://docs.kernel.org/filesystems/ext4/journal.html) 참고.
