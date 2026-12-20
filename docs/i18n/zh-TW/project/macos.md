# macOS（Apple Silicon）

<!-- doc-languages -->
[简体中文](../../../project/macos.md) · **繁體中文** · [English](../../en/project/macos.md) · [日本語](../../ja/project/macos.md) · [한국어](../../ko/project/macos.md) · [Español](../../es/project/macos.md) · [Français](../../fr/project/macos.md) · [Deutsch](../../de/project/macos.md)
<!-- /doc-languages -->

macOS ARM64 桌面版採用原生 .NET 宿主與 NativeAOT 核心，沿用 React WebUI、SQLite Library 及 ClearScript V8。獨立視窗使用系統 Cocoa 和 WebKit，BrowserAgent 使用經過驗證的 Chromium 執行環境。

## 從原始碼建置

在 Apple Silicon Mac 上準備 macOS 15 或更新版本、Xcode Command Line Tools、.NET SDK 10.0.405、Node.js 26 LTS 和 Python 3.11+。從儲存庫根目錄執行以下指令。

```sh
sh eng/build-desktop.sh
./artifacts/desktop/osx-arm64/minirp --user-workspace
```

自訂工作區須使用已建立目錄的實體絕對路徑。macOS 的 `/tmp` 和 `/var` 是系統別名，直接傳入這些路徑會被工作區上層目錄的連結檢查拒絕。可用下列方式建立獨立目錄。執行暫存工作區測試時，也可將 `TMPDIR` 設為相同的實體路徑。

```sh
workspace=$(cd "$(mktemp -d)" && pwd -P)
./artifacts/desktop/osx-arm64/minirp --web --no-open "$workspace"
```

預設產物在 `artifacts/desktop/osx-arm64`，可在建置指令的第一個參數指定輸出目錄。傳入 `minirp` 的工作區路徑可開啟指定資料。使用 `--user-workspace` 時，預設為 `~/Library/Application Support/MiniRP`。使用 `--web` 開啟系統瀏覽器，使用 `--no-open` 僅啟動本機 WebUI 服務。服務會在前景程序中執行、顯示僅供本機存取的登入連結，按 Ctrl+C 或傳送 SIGTERM 即可停止並釋放工作區。發佈 NativeAOT 核心需要 macOS SDK 和連結器。

建置 `.app` 時，請使用官方 macOS ARM64 Node.js 26 LTS 發行套件，並將 `NODE_RUNTIME_DIR` 設為其解壓縮目錄。

```sh
MINIRP_NODE_RUNTIME="$NODE_RUNTIME_DIR" sh eng/package-macos.sh
open artifacts/installers/MiniRP.app
```

本機臨時簽章的 `MiniRP.app` 預設存放在 `artifacts/installers`，可以在 Finder 中開啟或移至 Applications。再次建置請指定其他輸出目錄。使用 `MINIRP_WEB_PREBUILT` 沿用已建置的 `wwwroot`，使用 `MINIRP_BUILD_SCRATCH` 指定有足夠空間的暫存磁碟區。

在 macOS 上，Cocoa/WebKit 視窗在預設桌面程序的主執行緒執行，本機服務在同一程序中執行。關閉視窗或按下 ⌘Q 時，服務結束並釋放工作區。登入連結直接傳入本機視窗。透過 Finder 啟動 `.app` 時，預設工作區為 `~/Library/Application Support/MiniRP`。

標準建置直接使用系統程序啟動。在已驗證 `exec` 會保留 `FD_CLOEXEC` 描述元的本機 Darwin 相容環境，可以為獨立建置明確設定 `MINIRP_MACOS_COMPAT_EXEC=1`。此選項會為宿主封裝並簽署受控的本機工具啟動器。

應用程式套件的入口是 `Contents/MacOS/minirp`。原生程式庫位於 `Contents/Frameworks`，工具位於 `Contents/Helpers`，受控執行階段和 WebUI 位於 `Contents/Resources/runtime`。從終端機向入口傳入引數時，仍可使用 `--web --no-open` 和指定的工作區。 NativeAOT 從主程式所在目錄尋找 SQLite，因此 `Contents/MacOS/libe_sqlite3.dylib` 是指向同一個 `Frameworks` 程式庫的相對連結。

## 瀏覽器與選用工具

- 獨立視窗使用 macOS WebKit。BrowserAgent 預設依序在 `/Applications`、`~/Applications` 尋找完整的 Google Chrome、Microsoft Edge、Chromium，再檢查選擇性隨應用程式提供的 Playwright Chromium 及 Playwright 快取。`MINIRP_BROWSER=chrome`、`msedge` 或 `chromium` 可優先選用相應類型；每個候選均需通過版本（Chromium 135+）及沙箱 MCP 檢查。預設 `.app` 不捆綁第三方瀏覽器，可獨立安裝系統瀏覽器；如明確設定 `MINIRP_MACOS_BUNDLE_CHROMIUM=1` 捆綁 Playwright Chromium，須核驗原廠簽章及應用程式套件完整性。
- PDF 中繼資料、指定頁面及區域繪製和圖片轉 PDF 使用隨應用程式建置的原生 CoreGraphics 與 ImageIO 工具，無需另外安裝 Poppler 或 img2pdf。
- Linux Workspace Skill 使用 ARM64 QEMU TCG、支援 VirtIO 9p 與 mapped-xattr 的執行環境及共用 Alpine 映像。設定 `MINIRP_CONTAINER_IMAGE`、`MINIRP_QEMU_RUNTIME`、`MINIRP_LAYERFS_RUNTIME` 指向已驗證映像、QEMU 及已簽名 LayerFS 工具。參閱[容器指南](agent-container.md)與[LayerFS 指南](../../../../eng/container/layerfs/README.md)。
- Mac 已準備 Python、Ninja、pkg-config、GLib、Pixman 和 libslirp 時，也可從經驗證的 QEMU 11.1.4 原始碼執行 `sh eng/container/build-qemu.sh macos <原始碼目錄> <建置目錄>`。本機開發設定 `MINIRP_QEMU` 為 `<建置目錄>/macos/qemu-system-aarch64`，執行 `node eng/container/verify-macos.mjs "$MINIRP_QEMU"` 檢查 QMP、TCG 及網路裝置。散佈時需另外收集並驗證連結的依賴與授權。
- 散佈或嵌入應用程式套件時，以 `python3 eng/container/prepare-macos.py "$MINIRP_QEMU" <新執行環境目錄> --licenses <實際依賴庫授權目錄>` 收集、相對重定位並簽署獨立副本，通過 QMP 檢查後將輸出目錄設為 `MINIRP_QEMU_RUNTIME`。相容建置可追加 `--launcher <已簽署 minirp-exec>`。應用程式套件重定位與簽名後會再次驗證 QMP。
- 在需要相容不完整執行緒訊號傳遞的 Darwin ARM64 環境中，使用獨立 QEMU 11.1.4 原始碼與建置目錄，執行上述腳本時明確設定 `MINIRP_QEMU_MACOS_COMPAT=1`。保留使用巢狀相對動態函式庫路徑的本機 QEMU 執行環境目錄，使用 `MINIRP_QEMU` 選擇其中的執行檔。內嵌至應用程式套件前，需確認實際動態函式庫載入路徑與套件原生程式碼配置一致。
- 此明確的相容方式限定最小 ARM64 TCG 無介面系統模擬器，使用真實 POSIX 訊號遞送，並執行 `test-coroutine` 和 `test-darwin-arm64-signals`。正常 Apple Silicon 保留 QEMU 預設的訊號及協程實作。
- 宿主 Curl、FFmpeg 和 FFprobe 使用 MiniRP 專用 Asset I/O 版本。依照 [容器建置指南](agent-container.md) 準備原始碼與依賴，在 Apple Silicon Mac 上執行 `eng/curl/build.sh macos`、`eng/ffmpeg/dependencies.sh macos` 和 `eng/ffmpeg/build.sh macos`。其餘參數與 Linux 相同，另外需要 CMake、Ninja 和 pkg-config，原始碼封存使用 macOS 內建的 tar。產物放入 `artifacts/curl-runtime/macos` 及 `artifacts/ffmpeg-complete-runtime/macos`，或設定 `MINIRP_CURL_RUNTIME`、`MINIRP_FFMPEG_RUNTIME`。Asset I/O 必須使用專用執行檔。散佈完整執行環境時，將 `--macos` 傳給 `eng/ffmpeg/package-source.py`，以合併四個目標的對應原始碼。 若要讓 macOS CMake 依賴連接埠使用 Unix Makefiles，可在新的依賴建置目錄執行 `MINIRP_FFMPEG_CMAKE_GENERATOR='Unix Makefiles' sh eng/ffmpeg/dependencies.sh macos <建置目錄>`，之後將 `MINIRP_FFMPEG_DEPS` 指向該目錄的 `installed/arm64-minirp-osx-make`。預設產生器保留，Meson 連接埠仍使用 Ninja。實際 Mac triplet 會保留於對應原始碼。
- 若已有版本相符的 `ffmpeg-source.zip`，執行 `python3 eng/ffmpeg/reuse-source.py <封存檔> <新目錄>` 還原並驗證 FFmpeg、x264 及依賴原始碼封存檔。將 `VCPKG_DOWNLOADS` 設為還原的 `downloads` 目錄可避免重複下載。

## 驗證

```sh
dotnet run --project tests/MiniRP.Core.Tests
npm ci
node tests/desktop-web-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-backend-process-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-macos-window-smoke.mjs ./artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib
node tests/desktop-macos-app-smoke.mjs ./artifacts/installers/MiniRP.app/Contents/MacOS/minirp
```

WebUI 冒煙測試使用暫存工作區及本機模擬模型。設定 `MINIRP_TEST_BROWSER=chrome` 可選擇已安裝的 Chrome。在目標 Mac 上驗證原生函式庫與工具的首次呼叫，包括 SQLite、V8、瀏覽器擷取、附件、Curl、FFmpeg 和 Linux 工作容器，以及依賴缺少時的路徑。

執行 `node eng/media/macos/verify-browser.mjs <含 node_modules 的實際執行環境目錄> <瀏覽器執行檔絕對路徑>`，用隔離的使用者設定檔驗證沙箱 MCP 的 `about:blank` 導覽、評估及關閉。透過 `dotnet run --project tests/MiniRP.Core.Tests -- --filter FullyQualifiedName~BrowserTests.PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary` 驗證實際 BrowserAgent 的系統瀏覽器探索及本機長頁完整擷取。
