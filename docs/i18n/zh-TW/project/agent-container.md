<a id="topic-1"></a>

# 智能體容器

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · **繁體中文** · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Windows、Linux、macOS 使用原生無介面 QEMU，Android 使用單一 APK 的 PRoot。四端共用 ARM64 Alpine 3.25 使用者空間及 LayerFS 檔案級版本儲存。各工作區持久保存獨立目錄，桌面透過 VirtIO 9p 映射，Android 由 PRoot 存取。 ChatAgent、PresetAgent 可啟用 `Workspace`。PresetAgent 使用預設共用的工作目錄和獲授權的 Asset。宣告 `workspace.execute` 的外掛可透過 `api.Storage.getContainerAssetURL("workspace", {})` 取得目前 Linux 工作容器的 ContainerURL。宿主 FFmpeg 和 cURL 不需要啟動虛擬機器，通常更快，FFmpeg 也可能使用硬體加速。

`Workspace.shell(input)` 在本次執行等待結果，stdout 和 stderr 合併並完整交付到 guest 輸出上限；超限會明確失敗。`Workspace.startShell(input)` 傳回 `ValueTask<ShellController,ShellOutput>`。Shell 工作由發起工作階段的 Outbox 託管，建立它的 `exec` 結束不會取消該工作。用 `task.watch()` 取得 `SharedFlow<ShellOutput>`，用 `task.readHistory({cursor?,limit?})` 讀取歷史（省略參數讀取預設歷史），用 `task.controller.cancel()` 請求取消；以 `const outbox = await api.Skills.open("Outbox")` 開啟後，可用 `outbox.listTasks()` 和 `outbox.getTask({id})` 取得同一工作引用。終態繼續提供建立時確定、寫入完整輸出的固有 AssetURL，受資源授權限制；輸出值不會按大小改為 Asset。舊的 `waitShell`、`watchShell` 和 `cancelShell` 已移除，`startShell` 不再公開 `StateFlow`。

`shell`、`Curl`、`FFmpeg` 和 `FFprobe` 的 `seconds` 參數用於設定可選的執行期限，留空時執行到完成或取消。
- 映像檔內含 Alpine 的 `apk`、BusyBox、Bash、curl、Node.js、npm、Python 3、pip、Git、jq、ripgrep（`rg`）、`sqlite3`、`pdftotext`、`unzip`、`zstd` 和 GNU diffutils。桌面 QEMU 使用相同的使用者態網路，Android PRoot 使用宿主網路，並共用工具參數。
- 在會話檔案與 Linux 工作區間複製 (`Assets`, `container`).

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
- 智能體可單獨啟用 `Curl` Skill，使用 `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`。`args` 是原始 curl 參數陣列，省略命令名。把命令裡的檔案參數寫成 Asset URL，並在 `readAssets` 或 `writeAssets` 中宣告。`-o` 等顯式目的地只在 curl 成功後提交。標準輸入可來自 `stdinAsset`，標準輸出儲存為 Asset。可用 `assetUrl` 指定已有的可寫檔案。單個 Asset 上限為 128 MiB。宿主內建單獨從 curl 原始碼建置的工具，啟動 Skill 時無需等待 Room 虛擬機器。

## Android 工作容器

Android 的 Linux 工作容器使用單一 APK 內的 PRoot，共用 Android 核心、應用程式的系統身分和宿主網路，包括本機迴路位址。每次執行使用獨立根目錄、工作目錄及暫存目錄。應用程式層級的路徑與程序限制適用於信任的指令及已授權的外掛程式，PRoot 不提供獨立客體核心的安全域。

四端共用 LayerFS Store、Project、Branch、Commit 協定。檢查點確認停止客體或受追蹤程序後，從持久目錄增量提交。無變更時沿用 Commit，同版本乾淨重開不需複製。正常背景工作可繼續，逾時或取消會停止本次工作的後代並保存後恢復其他工作，關閉時停止全部後代。PRoot 的 `memoryMiB` 為個別程序的位址空間上限。

無法無損表示中繼資料或權限、I/O 發生錯誤時，拒絕提交並保留最近版本。舊磁碟供唯讀遷移及獨立復原。



<a id="workspace-recovery"></a>

## 舊版工作區復原

首次存取舊 ext4 檢查點時，驗證原始區塊，透過唯讀遷移器匯入檔案及中繼資料，驗證 LayerFS 版本後更新引用。保留原磁碟、歷史分支和回退副本。舊 ELF、Python 或 npm 原生相依按需重建。已驗證舊簽名外掛停用保留，所屬預設修復前不會執行。其他預設可用。

關閉程式並保留原工作區備份。在儲存庫根目錄用目前 SDK 執行下列命令，驗證舊檢查點或建立獨立副本。使用預設與房間的標準 UUID，共用預設工作區則將 `room` 設為 `preset`。新目錄必須不存在且在原目錄外。 `source` 為完整原工作區路徑，`newWorkspace` 為獨立副本路徑。已驗證的原簽章所有者更新舊外掛時，宿主保留舊簽章套件作為回退副本。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

離線復原時先關閉應用，將原始舊檢查點匯出至不存在的新目錄。輸出 `workspace.raw`、`checkpoint.json`、`SHA256SUMS` 與存在的 preARM 副本，供離線遷移和獨立復原。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export-container-original "$source" "$preset" "$room" "$newDirectory"
```

<a id="topic-2"></a>

## 宿主媒體技能

`FFmpeg` 和 `FFprobe` 獨立啟用，參數與 `Curl` 使用同一套 Asset 授權。`args` 使用原版命令參數，省略命令名。輸入用 `readAssets` 宣告，可寫輸出用 `writeAssets` 宣告。使用 `stdinAsset` 和 `pipe:0` 提供標準輸入。使用 `pipe:1` 寫標準輸出，結果包含其 `assetUrl`。命令成功後才提交宣告的輸出檔案。

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url.href], readAssets: [url]})
```

宿主提供 FFmpeg 執行環境時，ChatAgent、EnvAgent、PresetAgent 和 TemporaryAgent 均可啟用這兩個技能。TemporaryAgent 可透過標準輸出在本會話內生成臨時 Asset。

`image2` 輸入透過 `minirp:frame-%d` 按 `readAssets` 的宣告順序讀取圖片，從 0 開始計數。匯出單張 JPEG 時，將 `image2` 輸出指向一個已宣告的可寫 Asset。`lavfi` 可直接生成測試畫面和測試音。

外部濾鏡資源同樣透過 Asset 提供。Whisper 的 `model` 需要 whisper.cpp 模型，`arnndn` 的 `model` 需要降噪模型，OCR 的 `datapath` 接收與 `language` 匹配的單個 traineddata 檔案。`drawtext` 的 `fontfile` 和字幕濾鏡的 `fontsdir` 都接收字型檔案 Asset。

- 探測媒體時可以傳入 `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`。`ffprobe` 同時返回短文字結果和標準輸出 Asset。
- 轉碼時可先建立可寫 Asset，再傳入 `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`。Asset URL 沒有副檔名，使用 `-f` 指定輸出格式。
- 編碼 H.264 MP4 時可用 `-c:v libx264 -pix_fmt yuv420p -f mp4`。可用 `-preset` 和 `-crf` 調整速度和質量。兩遍編碼可用 `-passlogfile <log-asset-url> -x264-params mbtree=0`，在第一遍宣告可寫日誌 Asset，第二遍將同一 URL 宣告為輸入。

宿主在獨立程序執行 FFmpeg CLI。CLI 使用共享庫的 AVIO 回呼讀寫二進位資料流。已宣告的檔案從 Asset 流分塊暫存，供 CLI 和 x264 隨機讀寫。隨程式提供的 FFmpeg 執行環境包含 `libx264`，整體採用 GPL 3.0 或更新版本。可用的格式、編解碼器和濾鏡以 `-formats`、`-encoders`、`-decoders`、`-filters` 為準。使用 `curl` 下載遠端媒體。裝置採集、網路協議和直接讀寫宿主路徑的濾鏡及分段格式不在隨包建置中。

桌面 QEMU 於首次存取工作區時啟動。唯讀 SquashFS 系統與 ARM64 客體透過 VirtIO 9p 存取持久 `/workspace` 目錄。後續沿用核心、程序和暫存；檢查點短暫凍結客體，退出 Room 確認保存並關機。

使用 QEMU 時，每個 Room 的來賓記憶體上限為 2 GiB。QEMU 使用按需分配的記憶體後端。來賓支援 cgroup v2 記憶體控制時，可用 `memoryMiB` 為單條命令及其子程序設定更低的上限。映像檔重建與 Alpine 包對應的 musl，將預設 pthread 棧設為 8 MiB。桌面平台統一使用 ARM virt、GICv3、cortex-a72、VirtIO MMIO 及 TCG，直接載入核心與 initrd。

工作區版本使用 LayerFS 不可變內容樹、去重檔案物件與分支引用。限定作用域的存檔只包含選中的歷史和必要祖先，驗證內容與識別。分支套用目錄差異還原所選版本。打包前核對 `guest.sha256` 與客體腳本及映像。

明確匯入存檔時，在同一卷的私人候選 Store 中完成重播與驗證，再以原子方式發布。預留目標 Store 資料庫與輸入存檔的暫存空間。普通提交、歷史切換及正常重開均不複製整個 Store。

歷史版本保留原始記錄和世界快照，復原時重建全文索引。刪除的會話仍依回收期限處理，持久工作目錄不自動淘汰，保留原磁碟與引用的 LayerFS 歷史。

<a id="topic-3"></a>

## 建置

1. 在 x86-64 Linux 或 WSL 中以 root 執行 `sh eng/container/build-image.sh <repo-root>/artifacts/container-image`。需要 curl、cpio、kmod、squashfs-tools, xz-utils、Python 3、C 編譯器、make、binutils 和 patch。Windows、Linux、macOS 使用此次產生的映像、校驗清單和 `ROOM_VM`, `ARM64_VIRT`, `HOST_FFMPEG`, `LAYERFS_WORKSPACE` 標記。Android PRoot 由同一根映像產生使用者空間資源。保留 Python 原始碼和啟動、常用匯入所需的位元組碼快取，其他有對應原始碼的快取不寫入唯讀映像檔。 x64 建置機還需在獨立建置命名空間內註冊 qemu-aarch64-static，使 AArch64 程式能直接在 chroot 中執行，並準備 AArch64 C 交叉編譯器與目標編譯器執行庫。
2. Android 依 [PRoot 建置指南](../../../../eng/container/proot/README.md) 與 [LayerFS 建置指南](../../../../eng/container/layerfs/README.md) 建置 Android bridge 及唯讀遷移器，使用 `eng/build-android.ps1 -ProotRuntime <目錄> -LayerfsRuntime <目錄>`。APK 不含 QEMU。
3. Windows x64 使用固定 QCW 與 MiniRP VirtFS 修補的 QEMU 11.1.4。在 Linux/WSL 準備 MinGW-w64、GLib、zlib、Ninja 與交叉 pkg-config，執行 `sh eng/container/build-qemu.sh windows <已驗證原始碼> <建置目錄>`。Windows 執行 `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination <執行環境目錄>` 收集 DLL。用 `eng/build-desktop.ps1 -QemuRuntime <目錄> -LayerfsRuntime <目錄>` 建置，驗證隨附工具獨立於系統 PATH。
4. 用 `eng/curl/build.sh` 建置宿主 curl。準備 curl 8.23.0、Mbed TLS 3.6.8、libssh2 1.11.1、nghttp2 1.71.0、zlib 1.4 和 Mozilla CA bundle。Android 還使用 OpenLDAP 2.6.16 和 Linux 主機版 NDK。Linux 目標使用系統 OpenLDAP 開發庫，可選 `eng/curl/build.sh linux`。建置輸出放入對應的 `artifacts/curl-runtime/android`、`artifacts/curl-runtime/windows` 或 `artifacts/curl-runtime/linux`。協議和可選特性可透過對應產物的 `--version` 檢視。
5. Linux x64 與 Apple Silicon Mac 使用支援 VirtIO 9p 及 mapped-xattr 的 QEMU，設定 `MINIRP_QEMU_RUNTIME` 與 `MINIRP_LAYERFS_RUNTIME`，參閱 [LayerFS 建置指南](../../../../eng/container/layerfs/README.md) 及 [macOS 指南](macos.md)，驗證實際客體與宿主。
6. 驗證並解包 [FFmpeg 8.1.4 原始碼](https://ffmpeg.org/download.html#releases)，準備 [x264 原始碼](https://www.videolan.org/developers/x264.html)的修訂 `31e19f92f00c7003fa115047ce50978bc98c3a0d`。濾鏡依賴使用固定的 vcpkg 修訂 `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`。設定 `VCPKG_ROOT`，執行 `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>`，將輸出的目標字首設為 `MINIRP_FFMPEG_DEPS`。建置環境需要 Python 3.11+、CMake、Ninja、Autotools（含 autoconf-archive）、pkg-config 和對應的 C/C++ 工具鏈。執行 `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`。Linux 建置使用 zlib、libva 和 libdrm 開發包。Windows 使用 MinGW-w64，可透過 `MINIRP_MINGW_LICENSE` 指定工具鏈的執行時許可文字。Android 用 Linux 主機版 NDK，路徑透過 `ANDROID_NDK_ROOT` 指定。三端預設從 `artifacts/ffmpeg-complete-runtime/<platform>` 打包，可透過 Windows 和 Android 的 `-FfmpegRuntime` 參數或 Linux 的 `MINIRP_FFMPEG_RUNTIME` 指定位置。安裝套件保留 GPL 授權條款和 `ffmpeg-source.sha256`。三個平台建置完成後、封裝應用程式前，執行 `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`。將共用的 `ffmpeg-source.zip` 附加至同一個 GitHub Release，並核對安裝套件中的校驗值。可從「關於」下載原始碼。

散佈時提供桌面 QEMU 與所附函式庫的 `qemu-source-desktop.zip`、共用 Alpine 映像的 `container-source-all.zip`、Android PRoot 的 `proot-source-android.zip` 及舊磁碟唯讀遷移器的 `legacy-source-all.zip`。原始碼收集工具為 `eng/container/package-source.py`、`eng/container/package-image-source.py`、`eng/container/proot/collect-source.py` 與 `eng/container/layerfs/legacy/package-source.py`。macOS 所附函式庫另提供實際對應原始碼。



相關實現見 [QEMU 啟動參數](https://www.qemu.org/docs/master/system/invocation.html)、[ARM virt](https://www.qemu.org/docs/master/system/arm/virt.html)、[Termux PRoot](https://github.com/termux/proot/tree/v5.1.107.105)和 [ext4 日誌](https://docs.kernel.org/filesystems/ext4/journal.html)。
