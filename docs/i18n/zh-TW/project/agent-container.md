<a id="topic-1"></a>

# 智能體容器

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · **繁體中文** · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Android、Windows 和 Linux 共用一份 x86-64 Alpine 映像，各自使用原生無介面 QEMU。ChatAgent、PresetAgent 和 PluginAgent 可啟用 `Workspace`。PresetAgent 和所屬 PluginAgent 共用預設工作目錄與獲授權的 Asset。宣告 `workspace.execute` 的外掛可透過 `api.Storage.getContainer("workspace")` 取得目前 Linux 工作容器的 ContainerURL。宿主 FFmpeg 和 cURL 不需要啟動虛擬機器，通常更快，FFmpeg 也可能使用硬體加速。

- `api.Workspace.shell({command, seconds?, memoryMiB?, async?})` 在 `/workspace` 執行 Bash，返回退出碼和合並輸出。同步呼叫向 Code Mode 回傳最多 1 MiB 的 UTF-8 文字。截斷時回傳 `outputTruncated` 和 `outputBytes`。非同步 Shell 傳回 `dbKey` 和輸出 `assetUrl`。在同一個工作階段中，從 Workspace 服務 Stub 取得 `shellJobs`。用 `stateFlow` 收集工作快照，或用 `current()` 讀取目前狀態，再按 `dbKey` 找到結果。關閉讀取器後工作仍會執行。
- 需要跨回合接收 Shell 結果時，使用 `await api.Hooks.watch(workspace.shellJobs)` 訂閱。Inbox 通知包含工作的 `dbKey`。
  透過 `api.Hooks.watch({key})` 訂閱下一輪模型呼叫前的更新，用 `api.Library.openDB(await api.Storage.getLibrary("memory"))` 讀取 `running`、`failed` 或 `success`。非零退出碼、超時、輸出達到 128 MiB 上限以及執行中斷都會標記為 `failed`，可讀取已捕獲的輸出。

`shell`、`Curl`、`FFmpeg` 和 `FFprobe` 的 `seconds` 參數用於設定可選的執行期限，留空時執行到完成或取消。
- 映像檔內含 Alpine 的 `apk`、BusyBox、Bash、curl、Node.js、npm、Python 3、pip、Git、jq、ripgrep（`rg`）、`sqlite3`、`pdftotext`、`unzip`、`zstd` 和 GNU diffutils。三端提供相同的使用者態網路和工具參數。
- 在會話檔案與 Linux 工作區間複製 (`assets`, `container`).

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
- 智能體可單獨啟用 `Curl` Skill，使用 `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`。`args` 是原始 curl 參數陣列，省略命令名。把命令裡的檔案參數寫成 Asset URL，並在 `readAssets` 或 `writeAssets` 中宣告。`-o` 等顯式目的地只在 curl 成功後提交。標準輸入可來自 `stdinAsset`，標準輸出儲存為 Asset。可用 `assetUrl` 指定已有的可寫檔案。單個 Asset 上限為 128 MiB。宿主內建單獨從 curl 原始碼建置的工具，啟動 Skill 時無需等待 Room 虛擬機器。

<a id="topic-2"></a>

## 宿主媒體技能

`FFmpeg` 和 `FFprobe` 獨立啟用，參數與 `Curl` 使用同一套 Asset 授權。`args` 使用原版命令參數，省略命令名。輸入用 `readAssets` 宣告，可寫輸出用 `writeAssets` 宣告。使用 `stdinAsset` 和 `pipe:0` 提供標準輸入。使用 `pipe:1` 寫標準輸出，結果包含其 `assetUrl`。命令成功後才提交宣告的輸出檔案。

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url], readAssets: [url]})
```

宿主提供 FFmpeg 執行環境時，ChatAgent、EnvAgent、PresetAgent、SearchAgent、BrowserAgent、PluginAgent 和外掛建立的 TemporaryAgent 均可啟用這兩個技能。TemporaryAgent 可透過標準輸出在本會話內生成臨時 Asset。

`image2` 輸入透過 `minirp:frame-%d` 按 `readAssets` 的宣告順序讀取圖片，從 0 開始計數。匯出單張 JPEG 時，將 `image2` 輸出指向一個已宣告的可寫 Asset。`lavfi` 可直接生成測試畫面和測試音。

外部濾鏡資源同樣透過 Asset 提供。Whisper 的 `model` 需要 whisper.cpp 模型，`arnndn` 的 `model` 需要降噪模型，OCR 的 `datapath` 接收與 `language` 匹配的單個 traineddata 檔案。`drawtext` 的 `fontfile` 和字幕濾鏡的 `fontsdir` 都接收字型檔案 Asset。

- 探測媒體時可以傳入 `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`。`ffprobe` 同時返回短文字結果和標準輸出 Asset。
- 轉碼時可先建立可寫 Asset，再傳入 `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`。Asset URL 沒有副檔名，使用 `-f` 指定輸出格式。
- 編碼 H.264 MP4 時可用 `-c:v libx264 -pix_fmt yuv420p -f mp4`。可用 `-preset` 和 `-crf` 調整速度和質量。兩遍編碼可用 `-passlogfile <log-asset-url> -x264-params mbtree=0`，在第一遍宣告可寫日誌 Asset，第二遍將同一 URL 宣告為輸入。

宿主在獨立程序執行 FFmpeg CLI。CLI 使用共享庫的 AVIO 回呼讀寫二進位資料流。已宣告的檔案從 Asset 流分塊暫存，供 CLI 和 x264 隨機讀寫。隨程式提供的 FFmpeg 執行環境包含 `libx264`，整體採用 GPL 3.0 或更新版本。可用的格式、編解碼器和濾鏡以 `-formats`、`-encoders`、`-decoders`、`-filters` 為準。使用 `curl` 下載遠端媒體。裝置採集、網路協議和直接讀寫宿主路徑的濾鏡及分段格式不在隨包建置中。

首次存取工作區才會啟動虛擬機器，開啟 Room 不會建立工作磁碟。系統使用唯讀 XZ SquashFS。家目錄 `/workspace` 是獨立的稀疏 ext4 磁碟。後續呼叫沿用核心、程序和暫存目錄。可將背景輸出重新導向工作目錄。儲存檢查點時短暫凍結 ext4。離開 Room 時儲存磁碟並關機。

每個 Room 的來賓記憶體上限為 2 GiB。QEMU 使用按需分配的記憶體後端。來賓支援 cgroup v2 記憶體控制時，可用 `memoryMiB` 為單條命令及其子程序設定更低的上限。映像檔重建與 Alpine 包對應的 musl，將預設 pthread 棧設為 8 MiB。Android ARM64 使用 microVM 和 TCG。Windows x64 優先使用可用的 WHPX，並可使用 TCG。

Linux user-mode 的 `-R` 參數預留來賓虛擬地址區間。x86-64 的高地址 vsyscall 頁超出 `-R 4G` 的範圍，Android ARM64 上的 PRoot 原型會因此在啟動階段失敗。 [QEMU user-mode 參數](https://www.qemu.org/docs/master/user/main.html) · [x86-64 裝載器原始碼](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.4/linux-user/x86_64/elfload.c)

檢查點只儲存工作磁碟的非零頁，包含 ext4 中繼資料。每頁 256 KiB，依內容雜湊去重並以 Brotli 壓縮。完整存檔包含預設工作階段、聊天和分支引用的頁面。匯入時驗證大小和 SHA-256。分支會還原所選訊息的檢查點。打包前用 `guest.sha256` 核對 `eng/container/guest.py`，變更後須重建共用映像。

歷史版本只儲存會話原始記錄和世界快照，恢復時從原始記錄重建全文索引。目前會話索引普通筆記和可召回訊息，指定歸檔字首時直接查原文。版本在本地壓縮，匯出仍使用原有的歸檔佈局。已刪除的會話進入壓縮回收目錄，保留 30 天。自動清理會保留仍被活動對話或回收記錄引用的版本，並回收超期的中斷 VM 工作目錄和 Android 匯入、匯出臨時檔案。

<a id="topic-3"></a>

## 建置

1. 在 x86-64 Linux 或 WSL 中以 root 執行 `sh eng/container/build-image.sh <repo-root>/artifacts/container-image`。需要 curl、cpio、kmod、squashfs-tools, xz-utils、Python 3、C 編譯器、make、binutils 和 patch。Android、Windows 和 Linux 共用同一次建置的映像檔、驗證清單和 `ROOM_VM` 標記。保留 Python 原始碼和啟動、常用匯入所需的位元組碼快取，其他有對應原始碼的快取不寫入唯讀映像檔。
2. Android 從經 Termux 軟體源簽名驗證的 aarch64 軟體包中解包無圖形介面 QEMU 和依賴，也可用 `eng/container/build-qemu.sh android` 建置精簡執行時。在相同版本的 QEMU 原始碼上應用 Termux 補丁與 `eng/container/qemu-android-bionic.patch`，設定 Android NDK 編譯器與 Termux 依賴路徑。執行 `python3 eng/container/prepare-android.py <termux-prefix> artifacts/container-runtime/android`，用 `--executable` 選擇自編譯產物，需要 readelf 和 patchelf。用 `eng/build-android.ps1` 建置。分發前從乾淨的 Gradle 輸出建置 APK，以免增量打包留下舊映像檔的空洞。APK 中的 SquashFS 直接作為只讀磁碟開啟，核心和 initrd 放入可回收快取。
3. Windows 從 QEMU 專案列出的 Windows 分發源安裝或解包 QEMU。執行 `eng/container/prepare-windows.ps1 -Qemu <qemu-dir> -Destination artifacts/container-runtime/windows`，再執行 `eng/build-desktop.ps1`。建置把 QEMU 的 x86-64 目標、依賴和映像檔複製到桌面產物。檢查軟體包時用新目錄解壓啟動，確認無需系統 PATH 中的 QEMU。 精簡版採用 QEMU 11.1.4。在 Linux 上設定 MinGW-w64（含 WHPX VMX 定義）、GLib、zlib 和交叉編譯用的 pkg-config，執行 `sh eng/container/build-qemu.sh windows <source> <build>`。在 Windows 上執行 `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination artifacts/qemu-headless`。封裝時以 `-QemuRuntime artifacts/qemu-headless` 指定這個新目錄。仍可使用現有的發行版執行環境。
4. 用 `eng/curl/build.sh` 建置宿主 curl。準備 curl 8.23.0、Mbed TLS 3.6.8、libssh2 1.11.1、nghttp2 1.71.0、zlib 1.4 和 Mozilla CA bundle。Android 還使用 OpenLDAP 2.6.16 和 Linux 主機版 NDK。Linux 目標使用系統 OpenLDAP 開發庫，可選 `eng/curl/build.sh linux`。建置輸出放入對應的 `artifacts/curl-runtime/android`、`artifacts/curl-runtime/windows` 或 `artifacts/curl-runtime/linux`。協議和可選特性可透過對應產物的 `--version` 檢視。
5. Linux 宿主可使用發行版的 `qemu-system-x86_64`，或透過 `MINIRP_QEMU_RUNTIME` 隨包放入相容的 QEMU。用 `eng/build-desktop.sh` 和相同的 Alpine 映像檔建置帶 WebUI 的 Linux 產物。
6. 驗證並解包 [FFmpeg 8.1.4 原始碼](https://ffmpeg.org/download.html#releases)，準備 [x264 原始碼](https://www.videolan.org/developers/x264.html)的修訂 `31e19f92f00c7003fa115047ce50978bc98c3a0d`。濾鏡依賴使用固定的 vcpkg 修訂 `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`。設定 `VCPKG_ROOT`，執行 `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>`，將輸出的目標字首設為 `MINIRP_FFMPEG_DEPS`。建置環境需要 Python 3.11+、CMake、Ninja、Autotools（含 autoconf-archive）、pkg-config 和對應的 C/C++ 工具鏈。執行 `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`。Linux 建置使用 zlib、libva 和 libdrm 開發包。Windows 使用 MinGW-w64，可透過 `MINIRP_MINGW_LICENSE` 指定工具鏈的執行時許可文字。Android 用 Linux 主機版 NDK，路徑透過 `ANDROID_NDK_ROOT` 指定。三端預設從 `artifacts/ffmpeg-complete-runtime/<platform>` 打包，可透過 Windows 和 Android 的 `-FfmpegRuntime` 參數或 Linux 的 `MINIRP_FFMPEG_RUNTIME` 指定位置。安裝套件保留 GPL 授權條款和 `ffmpeg-source.sha256`。三個平台建置完成後、封裝應用程式前，執行 `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`。將共用的 `ffmpeg-source.zip` 附加至同一個 GitHub Release，並核對安裝套件中的校驗值。可從「關於」下載原始碼。

相關實現見 [QEMU 啟動參數](https://www.qemu.org/docs/master/system/invocation.html)、[WHPX 加速](https://www.qemu.org/docs/master/system/whpx.html)、[Termux 無圖形介面 QEMU](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless)和 [ext4 日誌](https://docs.kernel.org/filesystems/ext4/journal.html)。
