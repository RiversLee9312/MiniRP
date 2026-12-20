<a id="topic-1"></a>

# MiniRP

<!-- doc-languages -->
[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · **한국어** · [Español](README.es.md) · [Français](README.fr.md) · [Deutsch](README.de.md)
<!-- /doc-languages -->

MiniRP는 원하는 세계를 말로 설명하며 시작하는 롤플레잉 앱입니다. 기존 캐릭터 카드나 설정 문서를 가져와도 됩니다. 에이전트와 함께 인물과 첫 장면을 정하고, 원하는 규칙은 플러그인으로 만들어 실제 대화에서 적용할 수 있습니다.

[Android, Windows, Linux용 다운로드](https://github.com/RiversLee9312/MiniRP/releases) · [프리셋 가이드](docs/i18n/ko/presets/workflows.md) · [플러그인 개발](docs/i18n/ko/plugins/getting-started.md)

<a id="topic-2"></a>

## 플레이 예시: 마지막 나룻배

_이 플레이에서 에이전트의 답변과 플러그인은 Android의 OpenCode Go를 통해 DeepSeek V4.1 Flash 1017이 중국어 간체로 생성했습니다. 이 예시와 스크린샷 속 글은 한국어 번역입니다._

> 나는 등대지기다. 오늘 밤 길을 잃은 작은 배 한 척을 항구로 안내해야 한다.

플레이어는 안개 너머의 뱃사공 아란과 무전으로만 대화하고 싶다고 말합니다. 프리셋 에이전트는 인물과 도입부를 만들면서 무전의 한계까지 설정에 반영합니다. 아란은 등대지기의 목소리는 들을 수 있지만 등대 안에서 무엇을 하는지는 볼 수 없습니다.

플레이어가 야간 항해에 규칙을 하나 더합니다.

> 시작할 때 기름은 세 칸, 항구까지는 두 구간이야. 아란에게 불을 켜라고 하면 기름 한 칸을 쓰고 한 구간 가까워져. 항구에 도착해야 접안할 수 있고, 일찍 접안하려 하면 막아 줘.

지난 항해 기록도 남겨 달라는 요청을 받은 프리셋 에이전트가 플러그인 에이전트에게 작업을 맡깁니다. 플러그인 에이전트는 등유 규칙을 구현한 뒤 조기 접안을 시험합니다. 배는 움직이지 않았고 다시 조회해도 기름 세 칸, 남은 거리 두 구간입니다. 검증한 플러그인을 이 프리셋에 설치합니다.

<p>
  <img src="docs/screenshots/ko/tide-preset.webp" width="32%" alt="Android 프리셋 생성 화면에 저장한 인물, 무전 규칙, 도입부가 나열되어 있습니다." />
  <img src="docs/screenshots/ko/tide-request.webp" width="32%" alt="같은 대화에서 플레이어가 기름, 항로, 접안, 진행 저장 조건을 설명합니다." />
  <img src="docs/screenshots/ko/tide-plugin.webp" width="32%" alt="플러그인 테스트 결과입니다. 이른 접안이 거부되었으며 다시 읽은 기름, 거리, 판수가 그대로입니다." />
</p>

방에 들어간 플레이어가 일부러 일찍 접안해 달라고 합니다. 무전기에서 “……해 봤어. 못 대겠어.”라는 답이 돌아옵니다. 등대지기가 처음 불을 켜자 그제야 아란이 우현의 불빛을 봅니다. 기름이 얼마나 남았느냐고 물으면 등대 상태가 대화에 나타납니다. 기름 두 칸, 해안까지 한 구간입니다.

<img src="docs/screenshots/ko/tide-light.webp" width="340" alt="Android 채팅 카드에 남은 기름 두 칸과 해안까지 한 구간이 표시되고 아란이 첫 점등이 반영되었음을 확인합니다." />

두 번째 신호로 배가 항구에 들어옵니다. 휴대폰의 저장 파일을 데스크톱 WebUI로 가져와 당직 일지를 열면 첫 항해가 그대로 남아 있습니다. 신호 두 번, 접안 당시 남은 기름 한 칸입니다.

![데스크톱 WebUI의 당직 일지에 이른 접안 거부, 두 차례 점등, 접안 성공, 다음 판의 초기 상태가 기록되어 있습니다.](docs/screenshots/ko/tide-log.webp)

<a id="topic-3"></a>

## 설치

- **Android ARM64**에서는 `MiniRP.apk`를 다운로드하세요. 최초 실행 안내에 따라 모델 제공자를 추가하고 기본 모델을 선택합니다. 기존 버전에 덮어 설치해 업데이트할 수 있습니다.
- **Windows x64:** MSI를 설치한 뒤 시작 메뉴에서 MiniRP를 엽니다. 기본 작업공간은 `%LOCALAPPDATA%\MiniRP`입니다.
- **Linux x86-64**에서는 Debian/Ubuntu에서 `sudo apt install ./minirp_<版本>_amd64.deb`를, RPM 계열에서는 `sudo dnf install ./minirp-<版本>-1.x86_64.rpm`를 실행합니다. 데스크톱 작업공간은 `$XDG_DATA_HOME/minirp`를 사용하며 기본값은 `~/.local/share/minirp`입니다.
- **macOS ARM64**에서는 소스에서 `MiniRP.app`을 빌드할 수 있습니다. 기본 작업공간은 `~/Library/Application Support/MiniRP`입니다. [macOS에서 빌드 및 실행](docs/i18n/ko/project/macos.md)을 참조하세요.

데스크톱 버전에 기존 워크스페이스 경로를 전달하면 대화, 프리셋, 모델 설정을 이어서 사용할 수 있습니다. 기존 ZIP과 TAR.GZ는 압축을 풀어 실행합니다. 예전 `MINICHAT_*` 설정 키도 읽으며 새 설정에는 `MINIRP_*`를 사용합니다.

<a id="topic-4"></a>

## 대화와 플레이

- **자료 조사.** 대화 속 인물은 검색 에이전트에게 출처 조사를 맡길 수 있습니다. 도구 추적을 펼치면 검색하거나 읽은 페이지를 확인할 수 있습니다.
- **세계 바꾸기.** 세계 패널에서 “항구가 정전됐어. 다음 교대까지 진행해”라고 하면 프리셋 규칙에 따라 사실과 이야기 진행도를 갱신합니다.
- **화면 조작.** Android와 데스크톱 WebUI에서는 답변 안에 OpenUI 컴포넌트를 표시해 상태를 확인하거나 폼을 채우거나 수치를 조정할 수 있습니다.
- **다른 전개 시도.** 스냅샷이 있는 메시지에서 분기해 당시 세계와 에이전트 상태로 플레이를 이어 갈 수 있습니다. 생성 중인 답변은 언제든 멈출 수 있습니다. Android와 데스크톱 WebUI에서 다시 시도하면 메시지를 보내기 직전 상태에서 새 답변을 생성합니다. 번호 양쪽의 화살표로 모델을 다시 호출하지 않고 이 기기에 저장된 재시도 결과를 전환할 수 있습니다. 직접 만든 분기에는 현재 대화나 프리셋 제목에 따라 “항구에서 분기”와 같이 현지화된 이름이 붙습니다. 다시 시도한 변형은 사이드바의 한 항목으로 합쳐지며 원래 메시지의 화살표로 계속 전환할 수 있습니다.

<a id="topic-5"></a>

## 에이전트 역할

- **ChatAgent**는 주 대화를 담당하고 에이전트 검색과 웹 도구를 사용합니다. 시스템 프롬프트는 프리셋별로 설정할 수 있으며 `{date}`를 지원합니다.
- **EnvAgent**는 대화, 확정된 사실, 프리셋 규칙을 바탕으로 이야기 진행 시점을 판단합니다. 사실과 세계 상태, 이야기 날짜를 편집하고 변경을 확정합니다.
- **PresetAgent**는 전용 도구로 프리셋을 편집하고 설정 문서와 캐릭터 카드를 읽어 인물, 규칙, 도입을 정리합니다. Android와 데스크톱의 프리셋 대화에서는 첨부 버튼으로 파일을 선택해 보냅니다. 미완성 프리셋을 열면 설정 완료 도구를 호출할 때까지 PresetAgent로 이어집니다.
- **SearchAgent**는 턴마다 검색 또는 웹 요청 하나를 완료합니다. 검색 여부와 횟수, 가져올 페이지, 불러오고 편집하며 캐시할 자료를 스스로 정합니다. 최종 결과 개수에는 상한이 없습니다.
- **BrowserAgent**는 임시 브라우저 에이전트로 페이지 조작과 전문 수집을 수행하고 DB에서 Markdown을 다듬어 본문과 별도 요약을 제출합니다.
- **PluginAgent**는 PresetAgent가 위임한 개발을 맡아 해당 프리셋의 플러그인을 작성하고 디버깅, 서명, 배포합니다.

에이전트는 `AgentSession`의 스트리밍 이벤트, 도구 루프, 취소, 컨텍스트 압축, 기억 도구를 공유합니다. UI 펼치기·접기는 표시만 바꾸며 모델 요청의 사고 설정은 유지합니다.

ChatAgent, PresetAgent, PluginAgent는 `Workspace` 스킬로 ARM64 Alpine 3.25 명령을 실행하고 Asset과 게스트 파일 사이에 데이터를 전송합니다. 같은 프리셋의 PresetAgent와 PluginAgent는 Asset URL과 컨테이너 작업 디렉터리를 공유합니다. Android와 Windows x64에는 런타임과 이미지가 포함되며 작업 디렉터리는 분기 및 저장 파일과 함께 이동합니다. 빌드 전 공통 [에이전트 컨테이너 이미지와 플랫폼별 런타임](docs/i18n/ko/project/agent-container.md)을 준비하세요.

에이전트는 `FFprobe`와 `FFmpeg`를 각각 활성화해 미디어 메타데이터를 읽거나 변환 및 자르기를 수행합니다. 두 스킬은 호스트에서 실행되며 세션 Asset을 직접 교환합니다. [호스트 미디어 스킬](docs/i18n/ko/project/agent-container.md#topic-2)

<a id="topic-6"></a>

## 데스크톱 버전 실행

Windows와 Linux에서 minirp를 실행하면 독립된 WebUI 창이 열립니다. `minirp --web`은 기본 브라우저를 사용합니다. `--no-open`을 추가하면 로컬 서비스만 실행하고 접속 링크를 출력하므로 데스크톱 환경이 없거나 WSL에서 사용할 수 있습니다. 실행할 때마다 루프백 포트를 사용하며 각 작업공간은 하나의 데스크톱 백엔드에서 열 수 있습니다. 셸에서 시작한 서비스는 `Ctrl+C`로 종료합니다.

빌드에는 .NET SDK 10.0.405, Node.js 26 LTS, Python 3, CMake가 필요합니다. Windows는 Visual Studio C++ 데스크톱 빌드 도구, Linux/WSL은 clang, zlib 개발 패키지와 표준 C/C++ 링커 도구가 필요합니다. 빌드 스크립트가 고정 버전 CEF SDK로 경량 호스트를 빌드해 설치 패키지에 포함합니다. API나 캐시 사용 시 수집 브라우저는 시작하지 않아도 됩니다.

<a id="topic-7"></a>

### 데스크톱 설치 패키지 빌드

MSI, DEB, RPM 또는 출시용 APK를 만들기 전에 [컨테이너 및 미디어 빌드 안내](docs/i18n/ko/project/agent-container.md)에 따라 실행 환경을 준비하세요. 각 플랫폼의 FFmpeg 런타임 디렉터리에 동일한 `ffmpeg-source.zip` 파일을 넣으세요.

Windows는 WiX Toolset 6으로 MSI를 만듭니다. 스크립트가 현재 Node.js x64 배포본에서 런타임과 라이선스를 복사하며 `-NodeRuntime`로 해당 디렉터리를 지정할 수 있습니다.

```powershell
dotnet tool install --global wix --version 6.0.2
pwsh -File eng/package-windows.ps1
```

Linux는 대상 아키텍처에서 `dpkg-deb` 또는 `rpmbuild`로 빌드합니다. RPM은 대상 배포판에서 빌드하세요. 기본 출력은 `artifacts/installers`입니다. Windows x64 및 Linux x64의 자체 포함 Release 빌드에서는 .NET 호스트를 트리밍합니다. amd64 DEB를 빌드할 때는 ClearScript V8 등 네이티브 코드를 무손실 압축하기 위해 GNU `ar`과 `xz`도 필요합니다.

```sh
sh eng/package-linux.sh deb
sh eng/package-linux.sh rpm
```

패키징을 시작하기 전에 임시 작업 디렉터리, 설치 파일 출력 경로, 종속성 캐시가 있는 볼륨의 여유 공간을 확인합니다. Windows와 Android 패키징은 기본적으로 `artifacts/.scratch`에서 작업합니다. Linux 패키징은 `TMPDIR` 또는 `/tmp`를 사용합니다. 여유 공간이 더 많은 볼륨을 사용하려면 `MINIRP_BUILD_SCRATCH`를 설정하세요. 이 변수는 기본적으로 시스템 임시 디렉터리를 사용하는 코어 테스트와 데스크톱 스모크 테스트에도 적용됩니다. 패키징과 코어 테스트는 종료 시 이번 작업 디렉터리를 제거하고, 다음 실행에서 하루 이상 지난 사용 중이 아닌 디렉터리도 정리합니다. Android PowerShell 패키징 스크립트와 코어 테스트 빌드에도 Python 3이 필요합니다. WSL에서 Windows 프로그램을 실행할 수 없다면 `MINIRP_WSL_HOST_PATH`에 가상 디스크가 있는 Windows 볼륨의 마운트 지점(예: `/mnt/c`)을 지정해 호스트의 여유 공간도 확인할 수 있습니다.

<a id="topic-8"></a>

### 소스에서 직접 실행

데스크톱의 이미지·오디오·동영상 변환에는 앱에 포함된 `ffmpeg` 및 `ffprobe`, PDF 메타데이터와 페이지 렌더링에는 `pdfinfo` 및 `pdftoppm`, 이미지로 PDF를 만들 때는 `img2pdf`를 사용합니다. 텍스트 읽기와 Asset URL 전달은 독립적으로 사용할 수 있습니다.

```powershell
pwsh -File eng/build-desktop.ps1
.\artifacts\desktop\win-x64\minirp.exe .
.\artifacts\desktop\win-x64\minirp.exe --web .
```

Linux 또는 WSL에서 빌드하고 실행하는 방법입니다.

```sh
sh eng/build-desktop.sh
./artifacts/desktop/linux-x64/minirp .
./artifacts/desktop/linux-x64/minirp --web .
```

Windows와 Linux 빌드 스크립트 모두 `MINIRP_WEB_PREBUILT`로 이미 빌드한 정적 리소스 디렉터리를 지정할 수 있습니다. WebUI의 `index.html`와 데스크톱 OpenUI의 `openui/index.html`가 포함되어야 합니다.

Linux ARM64 출력 디렉터리는 `linux-arm64`입니다. 준비한 Alpine Room 이미지와 Linux 독립 실행형 curl을 포함합니다. 다른 위치는 `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME`, `MINIRP_CURL_RUNTIME`로 지정합니다. Linux는 시스템의 `qemu-system-aarch64`를 사용할 수 있으며 이미지와 curl 준비는 [에이전트 컨테이너](docs/i18n/ko/project/agent-container.md)를 참고하세요.

WebUI 창과 BrowserAgent는 검증된 브라우저 바이너리를 공유하며 각 창과 수집 작업은 별도 프로필, 쿠키, 캐시를 사용합니다. Windows는 WebView2 Evergreen을 우선하고 시스템 Chrome과 Edge를 시도합니다. Linux는 전체 Playwright Chromium을 우선하고 시스템 Chromium, Chrome, Edge를 시도하며 실행 가능한 Snap Chromium도 지원합니다. 단독 headless shell은 앱 창을 제공하지 못합니다. 브라우저 샌드박스를 사용하도록 Linux 일반 사용자로 실행하세요.

적합한 런타임이 없으면 먼저 호환되는 로컬 CEF를 찾습니다. 최초 다운로드는 용도와 크기를 알리고 확인 후 진행도를 표시하며 언제든 취소할 수 있습니다. 검증 후 사용자 디렉터리의 버전별 캐시에 저장해 하던 작업을 계속합니다. ‘나중에’를 선택하면 다음에 필요할 때 다시 확인합니다. Linux 그래픽 안내는 Zenity를 사용합니다. `MINIRP_BROWSER`로 우선순위를 설정하고 `MINIRP_BROWSER=cef`로 CEF를 직접 사용합니다. 포터블 환경은 절대 경로 환경 변수 `MINIRP_BROWSER_DATA_DIR`로 캐시 루트를 지정합니다.

처음 실행하면 프리셋을 만들거나 가져옵니다. WebUI 설정에서 모델과 제공자를 관리하며 구성은 작업공간의 `.minirp-desktop.json`에 저장됩니다. 기존 `.env` 파일로 환경 제공자를 설정할 수 있습니다. 형식은 `.env.example`을 참고하세요. API 키는 가려서 표시합니다.

`npm ci`로 저장소의 Playwright 의존성을 설치한 뒤 `node tests/desktop-web-smoke.mjs <minirp 路径>`로 격리 워크스페이스에서 패키징된 WebUI를 검증합니다. 로컬 모의 모델과 기본적으로 Playwright Chromium을 사용하며 `MINIRP_TEST_BROWSER=chrome`로 설치된 Chrome을 선택할 수도 있습니다.

<a id="topic-9"></a>

## Android

현재 Android ARM64 빌드를 제공합니다. Android Studio 또는 JDK 25, SDK 37, NDK 30.0.16248370, Node.js 26 LTS가 필요합니다. `JAVA_HOME` 또는 PATH로 JDK를 선택하고 `ANDROID_HOME`로 Android SDK를 지정합니다. Gradle은 잠금 파일에 따라 APK에 포함될 OpenUI 리소스를 빌드합니다.

```powershell
pwsh -File eng/build-android.ps1 -Install
```

여러 기기가 연결되어 있다면 `adb devices`로 일련번호를 확인하고 `-Device`로 대상을 선택합니다. `-Optimized`를 추가하면 디버그 서명에 릴리스 코드·리소스 축소를 적용한 APK가 생성되어 덮어 설치로 검증할 수 있습니다.

출력은 `artifacts/MiniRP.apk`입니다. Android Studio에서 `apps/android`를 열 수도 있습니다. 먼저 `eng/build-native.ps1 -Runtime linux-bionic-arm64`로 네이티브 라이브러리를 생성하세요.

Android의 세계 및 프리셋 대화는 전체 화면입니다. 대화는 스트리밍 Markdown, 접을 수 있는 도구 추적, 첨부를 지원하며 검색 추적은 들여씁니다. 분기가 가능한 사용자 메시지를 길게 누르면 전송 전 세계 및 에이전트 상태에서 새 대화를 만들 수 있습니다. 스냅샷이 없는 이전 메시지는 분기할 수 없습니다. 일반 방과 군상극 방의 제목은 EnvAgent가 세계 Library로 갱신합니다. 이름이 없는 일반 방의 첫 대화 턴이 완료되면 EnvAgent가 제목을 정합니다. 세계 대화에서 EnvAgent에게 제목 변경을 요청하거나 채팅 설정에서 직접 이름을 바꿀 수 있습니다.

프리셋은 ChatAgent에 숨겨진 도입 시스템 메시지를 설정할 수 있습니다. 도입이 있으면 홈의 ‘새 대화’ 버튼을 사용하며 생성 후 ChatAgent가 환영 인사를 만듭니다. [새 대화의 도입 설정](docs/i18n/ko/presets/workflows.md#topic-2)을 참고하세요.

ChatAgent는 필요할 때 `OpenUI` 스킬을 활성화해 Markdown에 스트리밍 인터랙티브 UI를 삽입합니다. 차트, 표, 폼, 로컬 계산, 필터, 이미지, 지도를 지원합니다. “인원과 일수를 바꿀 수 있는 여행 예산 계산기를 만들어 줘”라고 요청해 보세요. UI는 대화에 저장되며 앱 실행 중 입력한 값은 스크롤하거나 펼쳐도 유지됩니다. [Android 생성형 UI](docs/i18n/ko/android/generated-ui.md)를 참고하세요.

Android 최초 실행 안내에 따라 제공자를 추가하고 모델 목록을 가져와 기본 모델을 선택합니다. ‘잘 모르겠어요’를 누르면 모델 서비스나 검색·수집 설정에 관한 도움 요청 프롬프트를 복사할 수 있습니다. 현지에서 가능한 서비스, 구독과 API 요금을 확인하고 공식 문서에 따라 연결하도록 도우미에게 요청할 수 있습니다.

‘제공자’에서 이름, 프로토콜, 주소, API 키를 설정합니다. ‘모델’에서 목록을 가져와 자주 쓰는 모델을 저장하고 에이전트에 지정합니다. 대화 입력란 아래에서도 해당 에이전트 모델을 바꿀 수 있습니다. 설정은 DataStore에 저장하며 키는 Android Keystore AES-GCM으로 암호화합니다. 파일 선택기에서는 종류에 관계없이 일반 파일을 첨부할 수 있습니다. 에이전트는 Asset URL로 파일에 접근합니다. 이미지, 오디오, PDF, 동영상을 미디어 입력으로 모델에 직접 전달할 수 있는지는 프로토콜과 모델에 따라 달라집니다. 대화 서랍은 Paging 3으로 프리셋별 페이지를 읽고 기본적으로 채팅 목록을 펼치고 프리셋 목록을 접습니다.

Android는 문자열 리소스를 사용하고 AGP가 언어 목록을 자동 생성합니다. 시스템에서 앱별 언어를 설정할 수 있으며 이전 버전은 AppCompat로 지원합니다. RTL에서 방향 아이콘은 반전됩니다. 인터페이스 아이콘에는 Google Fonts Material Symbols 공식 서브셋을 사용합니다. 앱 아이콘 원본과 플랫폼별 내보내기에 쓰는 리소스는 `assets/branding`에 있습니다.

.NET의 Android/bionic NativeAOT는 현재 실험적 지원입니다. 네트워크와 브라우저 요청은 각 플랫폼 어댑터가 처리하고 에이전트 조율, 프로토콜 변환, 저장은 C# 코어가 담당합니다. Windows x64, WSL Linux x64, Android ARM64 산출물을 검증했습니다. Linux와 macOS 코어는 각 플랫폼의 NativeAOT 도구 체인을 사용합니다.

<a id="topic-10"></a>

## 제공자

기본 프로토콜은 OpenAI Responses, OpenAI Chat Completions, Anthropic Messages, Gemini, Ollama입니다. OpenAI 호환 설정은 DeepSeek, OpenRouter, Groq, Mistral, xAI, Together, Fireworks, SiliconFlow, Alibaba Cloud, Moonshot, Z.ai, Cerebras, SambaNova, Perplexity, NVIDIA, GitHub Models, LM Studio 및 사용자 지정 주소를 지원합니다.

Android 제공자 설정 및 데스크톱 WebUI의 제공자 설정에서 [Coding Plan, Agent Plan 및 모델 구독 템플릿](docs/i18n/ko/project/provider-plans.md)을 선택할 수 있습니다.

Android 또는 데스크톱 WebUI에서 설정 → 에이전트로 이동해 이미지와 오디오 설명 모델을 각각 선택합니다. MiniRP는 대화 모델의 알려진 입력 기능과 프로토콜에 따라 지원하지 않는 미디어 유형의 설명을 기본으로 켭니다. 해당 설명 모델을 선택하면 대화 모델에 설명문과 원본 첨부 링크가 전달됩니다.

오디오 설명에는 알아들을 수 있는 말과 관련 소리가 포함됩니다. Gemini 또는 오디오 입력을 지원하는 OpenAI Chat Completions 호환 API를 사용합니다. 변환이 필요하면 처음 최대 30초만 설명할 수 있으며 모델에는 해당 구간을 알려 줍니다.

대화 모델의 입력 기능을 알 수 없을 때는 해당 설명 모델을 설정하면 기본적으로 설명을 생성합니다. 대화 모델 설정에서 이미지와 오디오 설명을 각각 끌 수 있습니다. 설명 요청에는 해당 첨부와 설명 지침만 포함됩니다.

호환성은 서비스가 실제로 지원하는 모델, 도구 호출, 사고 매개변수에 따라 달라집니다. 프로토콜 회귀 검증은 로컬 픽스처를 사용했으며 모든 서비스의 실제 키로 개별 통합 테스트를 수행하지는 않았습니다. 플랫폼 전용 클라우드 계정 로그인과 서명 인증은 현재 키 설정 범위 밖입니다.

웹 검색은 DeepSeek, Tavily, Exa, Brave Search를, 페이지 수집은 DeepSeek, Tavily, Exa를 지원합니다. Android와 WebUI의 ‘설정 → 검색 및 수집 API → 제공자’에서 각각 서비스를 선택하고 키를 입력합니다. 같은 서비스 키를 검색과 수집에 함께 쓸 수 있고 DeepSeek는 기본적으로 저장된 모델 제공자 키를 사용합니다.

데스크톱 WebUI의 검색 설정에서 서비스와 키를 지정하거나 `MINIRP_SEARCH_PROVIDER` 및 `MINIRP_FETCH_PROVIDER`로 서비스를 선택합니다. 키는 각각 `MINIRP_SEARCH_API_KEY` (DeepSeek), `MINIRP_TAVILY_API_KEY`, `MINIRP_EXA_API_KEY` 또는 `MINIRP_BRAVE_SEARCH_API_KEY`를 사용합니다.

검색 및 수집 키는 선택 사항입니다. `realSearch`는 선택한 서비스가 미설정이거나 실패하거나 결과가 없으면 [Mwmbl의 키 없는 검색 API](https://developer.mwmbl.org/)를 시도합니다. 그래도 결과가 없으면 BrowserAgent가 로컬 브라우저에서 중국 본토는 바이두와 Bing, 다른 지역은 Google, DuckDuckGo, Bing을 순서대로 시도합니다. 모든 출처의 결과 형식은 같습니다. 기본 페이지 수집 정책은 API를 사용할 수 없을 때 로컬 브라우저 Fetch를 사용합니다.

<a id="topic-11"></a>

## 웹 작업 흐름

프리셋의 `agentic_search`는 기본적으로 켜져 있습니다. 켜면 ChatAgent의 `Search` 스킬이 `search` 및 `openUrl`로 SearchAgent에 위임합니다. EnvAgent, PresetAgent, PluginAgent도 이 두 도구만 받아 각 범위의 검색·수집 캐시를 직접 사용합니다. 끄면 ChatAgent가 `SearchFull`로 직접 조사하고 EnvAgent가 현재 세계에 대한 검색 지침을 보충할 수 있습니다.

`realFetch({ url, backend })`는 동일한 도구 인터페이스를 유지합니다.

- `api`는 선택한 페이지 수집 API만 호출합니다.
- `local`는 임시 BrowserAgent를 명시적으로 사용합니다. 일부가 잘렸다고 의심되는 페이지를 다시 가져올 때도 쓸 수 있습니다.
- `api_then_local`는 API 오류, 시간 초과, 빈 본문 발생 시 로컬 브라우저를 사용합니다.
- `auto`는 설정된 기본 정책을 사용합니다.

API에 신뢰할 만한 완전성 필드가 없으면 `unknown`로 기록합니다. 로컬 수집은 본문 문자 수 제한 없이 원문을 보관하고 편집본을 `page/markdown`에 저장합니다. 긴 내용은 DB에서 나누어 읽습니다. 요약은 별도 필드에 저장합니다. 접근 불가 임베디드 프레임을 표시해 전체를 수집했다는 오해를 방지합니다.

`api.Library.read(await api.Storage.getLibrary("research"))`로 현재 세션의 조사 캐시를 찾고 결과를 읽거나 허용된 항목을 편집합니다. SearchAgent는 `SearchWorkflow`로 선택한 결과를 제출합니다. 분기와 저장 파일에는 캐시 버전이 유지됩니다.

BrowserAgent는 `Browser`로 현재 페이지를 조작·수집하고 수집 작업은 `BrowserFetchWorkflow`로 본문을, 결과 페이지 작업은 `BrowserSearchWorkflow`로 결과를 제출합니다. `SearchFull`로 설정된 API를 호출하거나 캐시를 조회할 수 있으며 로컬 페이지 조작은 현재 브라우저 작업이 수행합니다.

에이전트는 `api.ContainerFS` / `api.Assets`로 세션 파일을 만들고 관리하며 Markdown 답변에 다운로드 링크를 넣을 수 있습니다. Android OpenUI 카드도 Asset 이미지와 다운로드 링크를 지원합니다.

브라우저 도구는 스냅샷의 요소 참조로 페이지 내용을 찾습니다. `browserNavigate`, `browserSnapshot`, `browserClick`, `browserType`, `browserPressKey`, `browserScroll`, `browserWait`를 사용하고 `capturePage` / `finishFetch`로 제출합니다. 데스크톱은 공식 Playwright MCP와 C# MCP SDK를, Android는 WebView로 같은 플랫폼 인터페이스를 구현합니다. 페이지 JavaScript는 고정 수집 코드만 실행하며 모델에 호스트 코드 실행 도구는 제공하지 않습니다.

설계 참고 자료: [Playwright MCP](https://playwright.dev/mcp/introduction), [스냅샷과 참조](https://playwright.dev/mcp/snapshots), [agent-browser](https://github.com/vercel-labs/agent-browser), [browser-use](https://docs.browser-use.com/open-source/tools), [Microsoft UFO MCP](https://microsoft.github.io/UFO/mcp/overview/), [OpenAI computer-use 드라이버](https://developers.openai.com/api/docs/guides/tools-computer-use-sdk-drivers).

<a id="topic-12"></a>

## 컨텍스트 및 저장소

ChatAgent, EnvAgent, SearchAgent의 세션과 SQLite DB는 `conversations/<preset>/<chat>/agents`에 독립적으로 저장합니다. PresetAgent 세션과 DB는 `preset_sessions/<preset>`에 저장해 같은 프리셋의 모든 채팅에서 공유합니다. 임시 BrowserAgent의 DB는 해당 대화의 `fetch` 디렉터리에 둡니다.

`api.Storage.getLibrary("memory")`로 현재 에이전트의 메모리 URL을 얻은 후 `api.Library.read(url)`로 열어 `notes`에 접근합니다. `history`의 `messages`는 읽기 전용입니다. `api.Ripgrep.search`로 레코드를 찾고 `api.Ripgrep.replace`로 쓰기 가능한 필드를 부분 수정합니다. 커밋한 변경 사항은 생성을 중지하거나 Code Mode를 초기화해도 유지됩니다.

모든 에이전트는 보존할 만한 정보를 스스로 기록하고 오래된 메모를 갱신하도록 안내받습니다. `api.Library.read(await api.Storage.getLibrary("history"))`로 모델 컨텍스트에 의존하지 않고 자신의 원본 메시지를 검색하고 나누어 읽습니다. 압축은 작업, 사실, 참조, DB 키의 요약을 갱신합니다. 백그라운드에서 만든 체크포인트를 적용하면 해당 체크포인트에 포함된 기록 전체를 요약으로 대체하고 이후에 추가된 메시지는 남깁니다. 포그라운드 압축에서는 아직 처리하지 않은 입력을 보존합니다. 요약을 적용할 때 대체된 기록과 이전 체크포인트를 보관합니다. 세계 진행도와 검색 캐시는 채팅별로 격리되며 분기 시 해당 버전을 복원합니다.

모든 에이전트는 같은 세션 경로로 요청 구성, 입력 추정, 압축 적용을 수행합니다. 입력 추정에는 실제 프로토콜이 보낼 지침, 메시지, 첨부, 도구 정의를 포함합니다. 제공자가 입력 토큰 수를 반환하면 후속 요청에서 여전히 일치하는 기준을 재사용해 추가분만 추정합니다. 압축, 기록 재작성, 모델 변경 시 이전 기준은 무효화됩니다. PresetAgent는 `api.Storage.getContainer("preset")` → `preset.library`로 현재 설정을 읽고 스냅샷은 프리셋 저장소에 유지합니다.

비동기 압축은 기본적으로 켜져 있습니다. 사용량이 컨텍스트 창의 70%에 도달하면 백그라운드에서 체크포인트를 만들기 시작합니다. 80%부터 완료된 체크포인트를 적용하고 그동안 추가된 메시지를 다시 잇습니다. 체크포인트를 만드는 동안에는 기본적으로 사용량이 95%에 도달할 때까지 응답을 계속합니다. 동기·비동기 압축 모두 현재 세션에서 분기해 선택된 모델을 이어 쓰고 끝에 체크포인트 생성을 요청하는 시스템 메시지를 추가합니다. 모델 창에 들어가는 원본 메시지 접두부를 유지하고 세션 메모와 보관 기록을 읽기 전용으로 검색합니다. 생성한 체크포인트는 후속 에이전트에 관련 사실과 정확한 DB 키를 알려 줍니다. 접두부 캐시 적중 여부는 제공자에 달려 있습니다.

체크포인트 적용 후 MiniRP는 남은 내용으로 사용량을 다시 추정합니다. Android와 데스크톱 WebUI에서 저장된 모델의 설정을 열어 컨텍스트 창을 줄이고 압축 임계값과 비동기 압축 사용 여부를 변경할 수 있습니다. 입력란을 비우거나 초기화하면 모델 API가 보고한 크기를 사용하며, 보고된 값이 없으면 제공자의 대체 값을 사용합니다. 모델 출력에 필요한 공간을 확보합니다.

이전 Python 형식 대화는 자동으로 가져오고 원본은 대화 디렉터리의 `migration/python-v1.json`에 백업합니다. 기존 `world_state.json`를 유지하고 해당 프리셋의 세계 진행도와 캐시도 이전합니다. Python 런타임은 주 개발선에서 제거했으며 마지막 실행 가능한 Python 체크포인트는 Git 커밋 `24a52c2`입니다.

<a id="topic-13"></a>

### 내보내기 및 가져오기

- 오른쪽 위 더보기 메뉴에서 채팅 설정을 열어 이미지를 선택하거나 기본값으로 돌릴 수 있습니다. 일반 채팅과 군상극 방의 각 그룹 채팅은 별도 사진을 설정할 수 있습니다. 사이드바 목록은 제목 등 정보를 표시하며 사진은 메시지와 관련 화면에서 계속 사용됩니다.
- Android와 데스크톱 WebUI의 군상극 방에서는 버블로 현재 참여 중인 다른 그룹 채팅을 확인할 수 있습니다. Copilot을 끄면 바로 답장할 수 있습니다. Android에서 플로팅 창을 켜고 MiniRP가 다른 앱 위에 표시되도록 허용하면 백그라운드에서도 같은 플로팅 메뉴를 사용할 수 있습니다. 참여 중인 모든 그룹 채팅이 표시되며 Copilot을 켜면 Copilot만 표시됩니다. 새 메시지 알림은 별도로 켤 수 있으며 알림 권한이 필요합니다.
- 전문가 모드에서 분기 버튼 옆의 ⓘ를 누르면 답변 세부 정보를, 오른쪽 위에서는 대화 세부 정보를 볼 수 있습니다. 토큰 사용량은 모델 요청별 사용량을 합산합니다. 캐시 적중분은 입력에, 추론 토큰은 출력에 포함됩니다. 컨텍스트 창에는 최근 요청의 입력 사용량이 표시되며 추정치에는 별도 표시가 붙습니다.
- Android는 일반 및 군상극 채팅의 ‘더보기’에서 JSONL 대화 기록을 내보냅니다. 세계, 프리셋, 플러그인 하위 에이전트 기록 화면의 다운로드 버튼도 사용할 수 있습니다. 플러그인 하위 에이전트는 현재 선택한 실행을 내보냅니다. 답변이나 도구가 생성 중이면 완료 또는 중지 후 내보내세요. 데스크톱은 현재 대화나 패널 입력란에서 `/export-transcript 文件名.jsonl`를 실행합니다.
- JSONL은 UTF-8입니다. 첫 줄에는 기록 유형과 출처, 이후 각 줄에는 메시지, 사고 과정, 도구 호출 및 응답, 카드 또는 하위 에이전트 상태를 기록합니다. 첨부는 파일명과 미디어 타입만 포함합니다. 사적인 대화가 들어갈 수 있으니 공유 전 확인하세요.
- Android 채팅 목록에서 Room을 길게 눌러 해당 Room을 내보냅니다. 군상극 Room에는 그 안의 모든 채팅이 포함됩니다.
- Android 프리셋 목록에서 길게 눌러 프리셋이나 저장 파일을 내보냅니다. 프리셋에는 설정과 소유 플러그인이, 저장 파일에는 추가로 Room, 세션, 첨부, 분기 스냅샷, 범위 안의 플러그인 데이터가 포함됩니다.
- Android 또는 데스크톱 WebUI의 프리셋 선택기에서 하단 ‘가져오기…’를 열어 파일 유형을 선택하거나 안내를 확인합니다. 데스크톱 WebUI는 `.minirp-room` 채팅 보관 파일을 바로 가져올 수 있습니다.
- 데스크톱은 프리셋이나 Room을 선택한 뒤 `/export-room <文件>`, `/export-preset <文件>`, `/export-save <文件>`를 실행합니다. 복원에는 `/import-preset <文件>` 또는 `/import-save <文件>`를 사용합니다.

가져오기는 원래 UUID와 플러그인 서명을 유지합니다. 같은 ID의 내용이 충돌하면 가져오기를 중지하고 로컬 데이터를 보존합니다. 저장 파일 공유 시 비공개 채팅과 첨부도 공유될 수 있습니다. 제공자 자격 증명, 플러그인 서명 개인 키, 미배포 초안은 내보내지 않습니다.

<a id="topic-14"></a>

## 플러그인

Android와 데스크톱은 같은 서명 `.plugin` 패키지를 사용하고 플러그인마다 자체 V8 isolate를 재사용합니다. 매니페스트는 Actions, Assets, Skill, 첨부, 설정을 선언합니다. Actions는 URL로 이벤트를 전달하고 Assets는 WHATWG 바이트 스트림으로 읽으며 패키지 간 접근은 가시성과 인증서로 검증합니다. 내장 `base`는 앱 설정, 프리셋 생성 안내, 오픈소스 라이선스 페이지와 리소스 보기·편집 도구를 제공합니다. 에이전트는 첨부와 도구 리소스를 Asset URL로 받고 권한이 있는 에이전트에서는 `Assets`가 기본 활성화됩니다.

[개발, 서명 및 설치](docs/i18n/ko/plugins/getting-started.md) · [전체 API 레퍼런스](docs/i18n/ko/plugins/README.md) · [플러그인 SDK](sdk/javascript/) · [예제 플러그인](examples/stream-assets/plugin/) · [MIT 라이선스](LICENSE)

<a id="topic-15"></a>

## 코드 및 검증

코어는 .NET 10과 C#을 사용합니다. 데스크톱은 ASP.NET Core로 번들 React WebUI를 제공합니다. WebUI와 Android는 번역 리소스와 OpenUI 카드 렌더러를 공유합니다. Android는 Kotlin과 Jetpack Compose Material 3 Expressive를 사용하며 두 호스트는 UTF-8 C ABI로 같은 NativeAOT 코어를 호출합니다.

[프로젝트 구조](docs/i18n/ko/project/README.md)에 HarnessCore, 데스크톱, Android, 테스트, SDK 및 빌드 진입점이 정리되어 있습니다.

NativeAOT 코어는 `LibraryImport`로 P/Invoke를 생성하고 JSON에는 소스 생성기, SSE에는 .NET 기본 파서를 사용합니다. C ABI는 `mc_create`, `mc_dispatch`, `mc_poll`, `mc_release`, `mc_destroy`로 세션과 이벤트를 관리하고 `mc_binary_take` 및 `mc_binary_write`로 원시 바이트를 전송합니다. 이벤트 알림을 지원하는 호스트는 읽기 스레드에서 `mc_wait_for_events`로 이벤트를 기다리고 코어를 해제하기 전에 `mc_stop_waiting_for_events`로 대기를 끝낼 수 있습니다. Run 단위 Code Mode VM 프로토콜을 구현한 호스트는 `mc_enable_code_mode_run_vm`으로 해당 기능을 등록할 수 있습니다.

```powershell
dotnet run --project tests/MiniRP.Core.Tests
.\apps\android\gradlew.bat -p apps/android :app:connectedDebugAndroidTest
```
