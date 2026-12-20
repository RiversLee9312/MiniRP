<a id="topic-1"></a>

# MiniRP

<!-- doc-languages -->
[简体中文](README.md) · **繁體中文** · [English](README.en.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Español](README.es.md) · [Français](README.fr.md) · [Deutsch](README.de.md)
<!-- /doc-languages -->

MiniRP 是一款角色扮演應用程式。你可以用自己的話描述一個世界，也可以傳入現有的角色卡或設定文件。智能體會和你一起設計角色與開場，還能把你想玩的規則寫成外掛，讓規則在對話中實際運作。

[下載 Android、Windows 或 Linux 版](https://github.com/RiversLee9312/MiniRP/releases) · [預設指南](docs/i18n/zh-TW/presets/workflows.md) · [外掛開發](docs/i18n/zh-TW/plugins/getting-started.md)

<a id="topic-2"></a>

## 試玩《最後一班潮渡》

_這次試玩的智慧體回覆和外掛程式由 DeepSeek V4.1 Flash 1017（Android 上的 OpenCode Go）以簡體中文生成。本頁示例與截圖中的文字均為繁體中文譯本。_

> 我是守燈人，今夜要把一艘迷航的小船引進港。

玩家希望擺渡人阿瀾隔著霧，用無線電跟自己說話。預設智能體據此寫好了角色和開場，也把無線電的限制寫進了設定：阿瀾聽得見守燈人的話，看不見燈屋裡的動作。

玩家又想給這趟夜航加一點難度：

> 每局開始有三格燈油，小船距離港口還有兩段水路。跟阿瀾說“點燈”就花一格油、靠近一段；到了港口才可以“靠岸”，提前靠岸要攔住。

玩家還希望下次能翻到上一趟的記錄。預設智能體把這些要求交給外掛子智能體。它寫出「潮渡燈油」，試了一次提前靠岸：外掛攔住了船，再查仍是三格油、兩段航程。測試過的外掛隨後裝進了這個預設。

<p>
  <img src="docs/screenshots/zh-TW/tide-preset.webp" width="32%" alt="Android 建立預設：智慧體列出已儲存的角色、無線電規則和故事開場。" />
  <img src="docs/screenshots/zh-TW/tide-request.webp" width="32%" alt="玩家在同一段對話裡說明燈油、航程、靠岸和儲存進度的要求。" />
  <img src="docs/screenshots/zh-TW/tide-plugin.webp" width="32%" alt="預設智慧體報告外掛測試：提前靠岸被攔住，回讀燈油、距離和局數均未改變。" />
</p>

進了房間，玩家故意讓阿瀾提前靠岸。無線電裡傳來一句：「……試了。靠不上。」等守燈人第一次點燈，阿瀾才看見右舷的光。此時問她還剩多少油，對話裡就能看到燈塔的狀態：兩格油，離岸一段。

<img src="docs/screenshots/zh-TW/tide-light.webp" width="340" alt="Android 聊天裡的燈油狀態卡顯示剩餘兩格油、距岸一段，阿瀾在卡片下方確認第一次點燈已算數。" />

第二次燈號把阿瀾引進了港。玩家把手機存檔匯入桌面 WebUI，翻開值班簿，第一趟航程還在：兩次點燈，靠岸時剩一格油。

![桌面 WebUI 中的值班簿，記錄了提前靠岸被攔、兩次點燈、成功靠岸和下一局的初始狀態。](docs/screenshots/zh-TW/tide-log.webp)

<a id="topic-3"></a>

## 安裝

- **Android ARM64** 下載 `MiniRP.apk`。首次開啟時依照指引新增模型供應商並選擇預設模型。已安裝舊版時，可直接安裝新版升級。
- **Windows x64** 使用 MSI 安裝。從開始選單開啟「MiniRP」進入獨立視窗，工作區預設在 `%LOCALAPPDATA%\MiniRP`。
- **Linux x86-64** 在 Debian 或 Ubuntu 上執行 `sudo apt install ./minirp_<版本>_amd64.deb`，在 RPM 系發行版上執行 `sudo dnf install ./minirp-<版本>-1.x86_64.rpm`。桌面工作區位於 `$XDG_DATA_HOME/minirp`，預設是 `~/.local/share/minirp`。
- **macOS ARM64** 可從原始碼建置 `MiniRP.app`。預設工作區在 `~/Library/Application Support/MiniRP`。請參閱 [macOS 建置與執行](docs/i18n/zh-TW/project/macos.md)。

桌面版可傳入已有工作區路徑，繼續使用原來的對話、預設和模型配置。舊版 ZIP 和 TAR.GZ 可解壓執行。已有的 `MINICHAT_*` 配置鍵仍可讀取，新配置使用 `MINIRP_*`。

<a id="topic-4"></a>

## 對話與玩法

- **查資料。** 聊天中的角色可以委託搜尋智能體查詢來源。展開工具軌跡，就能看到它搜尋或讀過哪些網頁。
- **改變世界。** 在世界面板告訴智能體「港口停電了，把時間推進到下一班交接時」，它會根據預設規則更新事實和劇情進度。
- **操作介面。** Android 和桌面 WebUI 都支援在回覆中直接顯示 OpenUI 元件，用來查狀態、填表或調整數值。
- **嘗試另一條劇情。** 從有快照的訊息建立分支，可以帶上當時的世界和智能體狀態繼續玩。正在生成的回覆也可以隨時停止。在 Android 和桌面 WebUI 中，點「重試」可從傳送前的狀態產生另一則回覆。用編號兩側的箭頭切換此裝置上的重試分支，切換時不會再次呼叫模型。 明確建立的分支會使用目前對話或預設標題產生在地化名稱，例如「分支·海港」。重試變體在側邊欄合併為一個項目，仍可在原訊息處用重試箭頭切換。

<a id="topic-5"></a>

## 智能體如何分工

- **ChatAgent**：主對話，呼叫 agentic 搜尋和網頁工具；system prompt 可按預設配置，支援 `{date}`。
- **EnvAgent**：根據對話、已確認的事實和預設規則判斷何時推進劇情。它可以編輯事實、世界狀態和劇情日期，完成後提交修改。
- **PresetAgent**：用精確工具編輯預設，也能讀取設定文件和角色卡，整理角色、世界規則和開場。在 Android 或桌面預設對話中，用附件按鈕選取並傳送檔案。未完成的預設開啟時會繼續進入 PresetAgent，直到它呼叫工具完成設定。
- **SearchAgent**：每輪完成一次搜尋或網頁請求，自主決定是否搜尋、搜尋多少輪、抓取哪些頁面，以及召回、編輯和快取哪些材料。最終結果數量不設上限。
- **BrowserAgent**：臨時瀏覽器智能體，操作網頁、採集全文、在 DB 中精修 Markdown，再提交正文和單獨的摘要。
- **PluginAgent**：接手 PresetAgent 委派的外掛開發，編寫、除錯、簽名和部署屬於該預設的外掛。

智能體共用 `AgentSession` 的流式事件、工具迴圈、取消、上下文壓縮和記憶工具。UI 展開/摺疊隻影響展示，不修改模型請求中的思考設定。

ChatAgent、PresetAgent 和 PluginAgent 可啟用 `Workspace` 技能執行 ARM64 Alpine 3.25 命令，並在 Asset 和客體系統中的檔案間傳遞資料。同一預設下的 PresetAgent 和 PluginAgent 共用 Asset URL 和容器工作目錄。Android 和 Windows x64 隨包提供執行環境和映像檔，工作目錄隨分支和存檔遷移。建置前準備同一份 [智能體容器映像檔和各平台執行環境](docs/i18n/zh-TW/project/agent-container.md)。

智能體可分別啟用 `FFprobe` 和 `FFmpeg`，讀取媒體中繼資料或轉碼、裁剪媒體。兩個技能在宿主執行，直接交換會話 Asset。 [宿主媒體技能](docs/i18n/zh-TW/project/agent-container.md#topic-2)

<a id="topic-6"></a>

## 執行桌面版

在 Windows 和 Linux 上，直接執行 `minirp` 會開啟獨立的 WebUI 視窗。`minirp --web` 使用系統預設瀏覽器。加上 `--no-open` 只啟動本機服務並顯示連線網址，適用於沒有桌面環境或透過 WSL 存取。每次啟動會分配本機回送連接埠，同一工作區同時只能由一個桌面後端開啟。用 `Ctrl+C` 停止從命令列啟動的服務。

建置需要 .NET SDK 10.0.405、Node.js 26 LTS、Python 3 和 CMake。Windows 另需 Visual Studio 的 C++ 桌面生成工具。Linux 或 WSL 需要 clang、zlib 開發包和標準 C/C++ 連結工具。建置指令碼使用固定版本的 CEF SDK 編譯輕量宿主程式，安裝包包含宿主程式。透過 API 或快取取得內容時，不必啟動用來擷取網頁的瀏覽器。

<a id="topic-7"></a>

### 建置桌面安裝包

封裝 MSI、DEB、RPM 或正式 APK 前，請依照[容器與媒體建置說明](docs/i18n/zh-TW/project/agent-container.md)準備各平台的執行環境，並將同一份 `ffmpeg-source.zip` 放入各平台的 FFmpeg 目錄。

Windows 用 WiX Toolset 6 建置 MSI。指令碼從目前 Node.js x64 發行包複製執行環境和授權條款，可用 `-NodeRuntime` 指定發行包目錄。

```powershell
dotnet tool install --global wix --version 6.0.2
pwsh -File eng/package-windows.ps1
```

Linux 在目標架構上用 `dpkg-deb` 或 `rpmbuild` 建置，RPM 應在目標發行版上建置。安裝包預設輸出到 `artifacts/installers`。Windows 和 Linux x64 的自包含 Release 建置會裁剪 .NET 宿主。建置 amd64 DEB 還需要 GNU `ar` 和 `xz`，用於無損壓縮 ClearScript V8 等原生程式碼。

```sh
sh eng/package-linux.sh deb
sh eng/package-linux.sh rpm
```

打包指令碼會先檢查暫存目錄、安裝套件輸出與相依套件快取所在磁碟的可用空間，空間不足時會在建置前停止。Windows 和 Android 打包預設使用 `artifacts/.scratch`，Linux 打包預設使用 `TMPDIR` 或 `/tmp`。可以設定 `MINIRP_BUILD_SCRATCH`，把暫存移到空間更多的磁碟。此變數也適用於核心與桌面冒煙測試，這些測試預設使用系統暫存目錄。打包與核心測試結束時會清除本次暫存，下次執行時會清除超過一天且未被使用的暫存。Android 的 PowerShell 打包指令碼與核心測試建置也需要 Python 3。WSL 無法執行 Windows 程式時，可以用 `MINIRP_WSL_HOST_PATH` 指定虛擬磁碟所在的 Windows 掛載點，例如 `/mnt/c`，一併檢查主機的可用空間。

<a id="topic-8"></a>

### 從原始碼直接執行

桌面版的影像和影音轉換使用應用程式隨附的 `ffmpeg`、`ffprobe`，PDF 中繼資料和頁面渲染使用 `pdfinfo`、`pdftoppm`，從圖片生成 PDF 使用 `img2pdf`。文字讀取和 Asset URL 傳遞可以獨立使用。

```powershell
pwsh -File eng/build-desktop.ps1
.\artifacts\desktop\win-x64\minirp.exe .
.\artifacts\desktop\win-x64\minirp.exe --web .
```

在 Linux 或 WSL 中建置和執行：

```sh
sh eng/build-desktop.sh
./artifacts/desktop/linux-x64/minirp .
./artifacts/desktop/linux-x64/minirp --web .
```

Windows 和 Linux 的建置指令碼都可用 `MINIRP_WEB_PREBUILT` 指定已生成的靜態資源目錄。該目錄需包含 WebUI 的 `index.html` 和桌面 OpenUI 的 `openui/index.html`。

Linux ARM64 的輸出目錄是 `linux-arm64`。建置會收錄已準備的 Alpine Room 映像檔和 Linux 獨立 curl。用 `MINIRP_CONTAINER_IMAGE`、`MINIRP_QEMU_RUNTIME` 和 `MINIRP_CURL_RUNTIME` 指定其他位置。Linux 可用系統的 `qemu-system-aarch64`，映像檔與 curl 的準備步驟見[智能體容器](docs/i18n/zh-TW/project/agent-container.md)。

WebUI 視窗與 BrowserAgent 共用經過驗證的瀏覽器二進位檔，每個視窗和每個抓取任務使用各自的瀏覽器配置、Cookie 和快取。Windows 優先使用 WebView2 Evergreen，再嘗試系統 Chrome、Edge。Linux 優先複用完整的 Playwright Chromium，再嘗試系統 Chromium、Chrome 或 Edge，包含可正常啟動的 Snap Chromium。獨立的 headless shell 無法提供應用視窗。用普通 Linux 使用者啟動，以便啟用瀏覽器沙盒。

找不到合適的執行環境時，MiniRP 會先查詢本地相容的 CEF。首次下載會顯示用途和大小，確認後顯示進度，可隨時取消。驗證成功後儲存在使用者目錄中依版本區分的快取，並繼續剛才的操作。選「稍後」可以在下一次需要時再確認。Linux 圖形化安裝提示使用 Zenity。`MINIRP_BROWSER` 可設定首選項，`MINIRP_BROWSER=cef` 直接使用 CEF。便攜環境可用絕對路徑環境變數 `MINIRP_BROWSER_DATA_DIR` 指定快取根目錄。

首次執行時建立或匯入預設。在 WebUI 設定中管理模型和供應商，組態儲存在工作區的 `.minirp-desktop.json`。舊版 `.env` 仍可提供環境供應商的組態，格式見 `.env.example`。API Key 欄位會遮蓋顯示。

用 `npm ci` 安裝倉庫的 Playwright 依賴後，可執行 `node tests/desktop-web-smoke.mjs <minirp 路径>`，在隔離工作區驗證打包後的 WebUI。測試使用本地模擬模型，預設使用 Playwright Chromium，也可透過 `MINIRP_TEST_BROWSER=chrome` 選擇已安裝的 Chrome。

<a id="topic-9"></a>

## Android

目前提供 Android ARM64 建置。需要 Android Studio 或 JDK 25、SDK 37、NDK 30.0.16248370 和 Node.js 26 LTS。透過 `JAVA_HOME` 或 PATH 選擇 JDK，透過 `ANDROID_HOME` 指定 Android SDK。Gradle 根據鎖檔案建置隨 APK 分發的 OpenUI 資源。

```powershell
pwsh -File eng/build-android.ps1 -Install
```

連線多個裝置時，先用 `adb devices` 檢視序列號，再用 `-Device` 選擇目標。加上 `-Optimized` 可生成使用除錯簽名、啟用正式版的程式碼與資源縮減的 APK，便於覆蓋安裝驗證。

輸出 `artifacts/MiniRP.apk`。也可用 Android Studio 開啟 `apps/android`；先執行 `eng/build-native.ps1 -Runtime linux-bionic-arm64` 生成本地庫。

Android 的世界和預設對話使用全屏頁面。對話頁支援流式 Markdown、可摺疊的工具軌跡和附件；搜尋軌跡縮排展示。長按支援分支的使用者訊息可從傳送前的世界與智能體狀態建立新對話。舊訊息沒有歷史快照，不能分支。一般與群像房間的標題由 EnvAgent 透過世界 Library 更新。一般未命名房間完成首輪對話後由 EnvAgent 命名，也可以在世界對話中要求更新標題，或在聊天設定中手動編輯。

預設可以給 ChatAgent 配置一條隱藏的開場系統訊息。有開場的預設在首頁使用「新建對話」按鈕，建立後由 ChatAgent 生成歡迎語。詳見 [為新對話設定開場](docs/i18n/zh-TW/presets/workflows.md#topic-2)。

ChatAgent 可按需啟用 `OpenUI` 技能，在 Markdown 中插入流式互動介面。支援圖表、表格、表單、本地計算、篩選、圖片和地圖。可以試試「做一個可以調整人數和天數的旅行預算計算機」。介面隨對話儲存，單次執行期間的輸入會在捲動和展開時保留。詳見 [Android 生成式 UI](docs/i18n/zh-TW/android/generated-ui.md)。

首次開啟 Android 版時，引導會帶你新增供應商、獲取模型清單並選好預設模型。點「我不懂」可複製模型服務或搜尋與網頁抓取的求助提示詞，請助手查找當地可用的服務、核對訂閱和 API 的費用，再按官方文件說明如何設定連線。

在「供應商」設定名稱、協議、地址和 API 金鑰；在「模型」自動獲取可用模型、儲存常用模型、為智能體指定模型。對話輸入框下也可切換該頁相關的智能體模型。供應商配置存入 DataStore，金鑰用 Android Keystore AES-GCM 加密。檔案選擇器可附加任何類型的一般檔案，智慧體可透過 Asset URL 存取。圖片、音訊、PDF 和影片能否直接作為媒體輸入，視通訊協定及模型而定。對話抽屜使用 Paging 3 按預設分頁，預設開啟聊天列表，收起預設列表。

Android 介面使用字串資源，語言清單由 AGP 自動生成。可以在系統中單獨設定應用程式語言，舊版系統透過 AppCompat 適配。支援 RTL，方向性圖示會左右翻轉。介面圖示使用 Google Fonts Material Symbols 官方子集。`assets/branding` 保存應用程式圖示原稿與各平台匯出使用的資源。

.NET 的 Android/bionic NativeAOT 目前仍是實驗支援。Android 與桌面的網路和瀏覽器請求由各平台適配層執行，智能體編排、協議轉換和儲存由 C# 核心處理。專案已驗證 Windows x64、WSL Linux x64 和 Android ARM64 的產物。Linux 和 macOS 核心使用各自的 NativeAOT 工具鏈。

<a id="topic-10"></a>

## 供應商

原生協議包含 OpenAI Responses、OpenAI Chat Completions、Anthropic Messages、Gemini 和 Ollama。OpenAI 相容配置覆蓋 DeepSeek、OpenRouter、Groq、Mistral、xAI、Together、Fireworks、SiliconFlow、Alibaba Cloud、Moonshot、Z.ai、Cerebras、SambaNova、Perplexity、NVIDIA、GitHub Models、LM Studio，以及自訂地址。

Android 的供應商設定和桌面 WebUI 的供應商設定 都可以選擇 [Coding Plan、Agent Plan 和模型訂閱範本](docs/i18n/zh-TW/project/provider-plans.md)。

在 Android 或桌面 WebUI 的「設定 → 智能體」分別選擇影像描述模型和音訊描述模型。MiniRP 會根據對話模型已知的輸入能力和協定，預設啟用它不支援的媒體類型的描述功能。設定對應的描述模型後，對話模型會收到文字描述和原始附件連結。

音訊描述包含可辨認的語音和相關聲音。音訊描述模型使用 Gemini 或支援音訊輸入的 OpenAI Chat Completions 相容介面。音訊需要轉換時，描述可能只涵蓋開頭最多 30 秒，模型會收到片段範圍。

對話模型的輸入能力未知時，只要設定了對應的描述模型，預設就會產生描述。可在對話模型設定中分別關閉影像或音訊描述。描述請求只包含對應的附件與描述指令。

相容程度取決於服務實際支援的模型、工具呼叫和思考參數。協議迴歸使用本地夾具驗證，沒有逐個使用真實服務金鑰聯調。平台專用的雲端帳號登入和簽名認證不在目前金鑰配置範圍內。

網頁搜尋支援 DeepSeek、Tavily、Exa 和 Brave Search。網頁抓取支援 DeepSeek、Tavily 和 Exa。Android 和 WebUI 可在「設定 → 搜尋和抓取 API → 供應商」分別選擇兩項服務並填寫金鑰。同一服務的金鑰可用於搜尋和抓取。DeepSeek 預設沿用已儲存模型供應商的金鑰。

在桌面 WebUI 的研究設定中選擇服務並填寫金鑰，也可用 `MINIRP_SEARCH_PROVIDER` 與 `MINIRP_FETCH_PROVIDER` 選擇服務。金鑰分別使用 `MINIRP_SEARCH_API_KEY`（DeepSeek）、`MINIRP_TAVILY_API_KEY`、`MINIRP_EXA_API_KEY` 或 `MINIRP_BRAVE_SEARCH_API_KEY`。

搜尋和網頁抓取金鑰可選。`realSearch` 在所選服務未配置、失敗或沒有結果時嘗試 [Mwmbl 的免金鑰搜尋 API](https://developer.mwmbl.org/)。Mwmbl 也沒有可用結果時，BrowserAgent 用現有的本機瀏覽器順序嘗試搜尋網站。中國大陸嘗試百度和 Bing，其他地區嘗試 Google、DuckDuckGo 和 Bing。所有來源沿用相同的搜尋結果格式。預設網頁抓取策略會在 API 不可用時使用本機瀏覽器 Fetch。

<a id="topic-11"></a>

## 網頁工作流

預設的 `agentic_search` 預設開啟。開啟時，ChatAgent 的 `Search` 技能透過 `search` 和 `openUrl` 委託 SearchAgent。EnvAgent、PresetAgent 和 PluginAgent 也只得到這兩個工具，直接使用各自作用域中的搜尋和網頁快取。關閉時，ChatAgent 使用 `SearchFull` 自行處理研究，EnvAgent 可以為目前世界補充搜尋指引。

`realFetch({ url, backend })` 保持同一工具介面：

- `api`：只呼叫所選網頁抓取 API。
- `local`：顯式使用臨時 BrowserAgent；可用於重抓疑似截斷的頁面。
- `api_then_local`：API 出錯、超時或返回空正文時使用本機瀏覽器。
- `auto`：採用配置的預設策略。

API 沒有可靠的完整性欄位時記錄為 `unknown`。本地採集不加正文字元上限：原文完整歸檔，編輯稿存入 `page/markdown`，長內容透過 DB 分頁讀取。摘要儲存在獨立欄位。無法存取的嵌入框架會被標記，避免宣稱已完整採集。

透過 `api.Library.read(await api.Storage.getLibrary("research"))` 開啟目前對話的研究快取，在授權範圍內讀取及編輯候選結果。SearchAgent 使用 `SearchWorkflow` 提交所選結果。分支和存檔會保留快取版本。

BrowserAgent 使用 `Browser` 操作和採集目前網頁。抓取任務透過 `BrowserFetchWorkflow` 提交正文，結果頁任務透過 `BrowserSearchWorkflow` 提交結果。BrowserAgent 也可使用 `SearchFull` 呼叫配置的 API 或查詢快取，本地網頁操作由目前瀏覽器任務完成。

智能體可用 `api.ContainerFS` / `api.Assets` 建立和管理會話檔案，並在回答中提供 Markdown 下載連結。Android 的 OpenUI 卡片也支援 Asset 圖片和下載連結。

瀏覽器工具透過快照中的元素引用定位頁面內容：`browserNavigate`、`browserSnapshot`、`browserClick`、`browserType`、`browserPressKey`、`browserScroll`、`browserWait`，再用 `capturePage` / `finishFetch` 提交。桌面複用官方 Playwright MCP 和 C# MCP SDK；Android 用 WebView 實作相同的平台介面。頁面 JavaScript 僅由固定採集程式碼執行，模型沒有宿主程式碼執行工具。

相關設計來源：[Playwright MCP](https://playwright.dev/mcp/introduction)、[快照和引用](https://playwright.dev/mcp/snapshots)、[agent-browser](https://github.com/vercel-labs/agent-browser)、[browser-use](https://docs.browser-use.com/open-source/tools)、[Microsoft UFO MCP](https://microsoft.github.io/UFO/mcp/overview/)、[OpenAI computer-use 驅動](https://developers.openai.com/api/docs/guides/tools-computer-use-sdk-drivers)。

<a id="topic-12"></a>

## 上下文與儲存

ChatAgent、EnvAgent、SearchAgent 的會話和 SQLite DB 分別儲存在 `conversations/<preset>/<chat>/agents`，彼此獨立。PresetAgent 的會話和 DB 儲存在 `preset_sessions/<preset>`，供該預設的所有聊天共享。臨時 BrowserAgent 的 DB 儲存在該對話的 `fetch` 目錄。

用 `api.Storage.getLibrary("memory")` 取得目前智能體的記憶庫位址，再用 `api.Library.read(url)` 開啟 `notes`。`history` 庫的 `messages` 僅供讀取。優先用 `api.Ripgrep.search` 尋找記錄，用 `api.Ripgrep.replace` 局部修改可寫欄位。交易提交後，即使停止生成或重設程式碼環境，修改也會保留。

所有智能體都會被提示主動記錄值得保留的資訊，並及時更新過期筆記。`api.Library.read(await api.Storage.getLibrary("history"))` 用於在自己的會話中搜尋和分頁讀取原始訊息，無需依賴模型的上下文。壓縮會持續更新工作、事實、參照資料與 DB key 的摘要。套用背景檢查點時，會用摘要取代該檢查點涵蓋的全部歷程，並保留其後新增的訊息。前景壓縮會保留尚未處理的輸入。套用摘要時會封存被取代的歷程及前一個檢查點。世界進度和搜尋快取按聊天隔離，分支時恢復對應版本。

各智能體透過同一會話路徑建置請求、估算輸入和應用壓縮。輸入估算基於協議實際會傳送的指令、訊息、附件和工具定義。供應商返回輸入 token 數時，後續請求沿用仍然匹配的用量基準，只估算新增內容。壓縮、歷史改寫和模型切換會使舊用量基準失效。PresetAgent 用 `api.Storage.getContainer("preset")` → `preset.library` 讀取目前配置，預設快照留在預設儲存中。

非同步壓縮預設開啟。用量到上下文視窗的 70% 時在背景產生檢查點，到 80% 時可套用已完成的檢查點，並接回這期間新增的訊息。檢查點仍在產生時，預設會繼續回覆，直到用量達到 95% 才等待。同步和非同步壓縮都從目前會話分支，用會話所選的模型續跑，並在分支末尾附加生成檢查點的系統訊息。分支保留模型視窗能容納的原始訊息字首，可只讀檢索會話筆記和歸檔，生成的檢查點會提示後續智能體關注相關事實和準確的 DB key。字首能否命中快取取決於模型供應商。

套用檢查點後，MiniRP 會依保留的內容重新估算用量。在 Android 和桌面 WebUI 的已儲存模型設定中，可以調低上下文視窗、調整壓縮門檻及切換非同步壓縮。清空或重設視窗欄位時，會使用模型 API 回報的大小，未回報時使用供應商設定的備用值。系統會為模型輸出保留空間。

舊 Python 格式的對話會自動匯入，並把原檔備份到對話目錄的 `migration/python-v1.json`。舊 `world_state.json` 保留；匯入時遷移該預設的世界進度和快取。Python 執行時已從主線移除，最後可執行的 Python 檢查點為 Git 提交 `24a52c2`。

<a id="topic-13"></a>

### 匯出與匯入

- 從右上角更多選項開啟聊天設定，即可選擇圖片或還原預設頭像。一般聊天及群像房間內的各個群聊都能單獨設定。側邊欄聊天清單顯示名稱等資訊，頭像仍用於訊息等相關畫面。
- 群像房間的聊天氣泡可在 Android 和桌面 WebUI 預覽你在場的其他群聊。關閉 Copilot 後可直接回覆。在 Android 開啟跨應用程式懸浮顯示，並允許 MiniRP 顯示在其他應用程式上層，切換至背景後就能繼續使用同一套懸浮控制項。此時可查看所有在場群聊，啟用 Copilot 時只顯示 Copilot。新訊息通知可單獨開關，開啟時需要通知權限。
- 僅在「專業模式」下，點分支旁的 ⓘ 查看「回覆詳情」，或從右上角開啟「對話詳情」。Token 用量依模型請求累計，快取命中與推理已計入對應的輸入、輸出。上下文視窗顯示最近一次請求的輸入佔用，估算值會另行標示。
- Android 可從普通聊天和群像聊天的「更多選項」匯出 JSONL 轉錄。世界、預設和外掛子智能體轉錄頁的下載按鈕也可匯出。外掛子智能體匯出目前選中的執行。該轉錄中的回覆或工具仍在生成時，等它完成或停止後再匯出。桌面在目前對話或面板的輸入框執行 `/export-transcript 文件名.jsonl`。
- JSONL 使用 UTF-8。首行記錄轉錄型別和來源，之後每行記錄一條訊息、思考過程、工具呼叫與回傳結果、卡片或子智能體狀態。附件只附帶檔名與媒體型別。匯出的內容可能包含私人對話，分享前請檢查。
- 在 Android 聊天列表長按 Room 匯出單個 Room，群像 Room 包含其中所有聊天。
- 在 Android 預設列表長按預設可匯出預設或存檔。預設檔案包含配置和歸屬外掛。存檔還包含該預設的 Room、會話、附件、分支快照和作用域內的外掛資料。
- 在 Android 或桌面 WebUI 開啟預設選擇器，從底部的「匯入…」選擇檔案型別或檢視說明。桌面 WebUI 可直接匯入 `.minirp-room` 聊天封存檔。
- 桌面可在選定預設或 Room 後執行 `/export-room <文件>`、`/export-preset <文件>`、`/export-save <文件>`。恢復使用 `/import-preset <文件>` 或 `/import-save <文件>`。

匯入保留原 UUID 和外掛簽名。標識相同且內容衝突時停止匯入，保留本地資料。分享存檔可能會分享私人聊天和附件。應用的供應商憑據、外掛簽名私鑰和未釋出草稿不隨包匯出。

<a id="topic-14"></a>

## 外掛

Android 和桌面使用同一種簽名 `.plugin` 包，每個外掛複用自己的 V8 isolate。清單宣告 Actions、Assets、Skill、附件和設定。Actions 透過 URL 投遞事件，Assets 以 WHATWG 位元組流讀取，跨套件存取按資源可見性和簽章憑證驗證。內建 `base` 外掛提供應用設定、預設建立引導、開放原始碼授權條款頁和資源檢視、編輯工具。智能體透過 Asset URL 接收附件和工具資源，獲准使用的智能體預設啟用 `Assets`。

[開發、簽名與安裝](docs/i18n/zh-TW/plugins/getting-started.md) · [完整 API 參考](docs/i18n/zh-TW/plugins/README.md) · [外掛 SDK](sdk/javascript/) · [範例外掛](examples/stream-assets/plugin/) · [MIT 授權條款](LICENSE)

<a id="topic-15"></a>

## 程式碼與驗證

MiniRP 的核心使用 .NET 10 和 C#。桌面透過 ASP.NET Core 提供隨附的 React WebUI。WebUI 與 Android 共用翻譯資源和 OpenUI 卡片渲染器。Android 使用 Kotlin 和 Jetpack Compose Material 3 Expressive。宿主透過 UTF-8 C ABI 呼叫同一個 NativeAOT 核心。

[專案結構](docs/i18n/zh-TW/project/README.md)列出 HarnessCore、桌面、Android、測試、SDK 和建置入口。

NativeAOT 核心透過 `LibraryImport` 生成 P/Invoke，JSON 使用 source generator，SSE 使用 .NET 自帶解析器。C ABI 用 `mc_create`、`mc_dispatch`、`mc_poll`、`mc_release`、`mc_destroy` 管理會話和事件，用 `mc_binary_take` 和 `mc_binary_write` 傳輸原始位元組。 支援事件喚醒的宿主可用 `mc_wait_for_events` 在讀取執行緒等待事件，在銷毀核心前以 `mc_stop_waiting_for_events` 結束等待。實作 Run 層級 Code Mode 虛擬機器協議的宿主可透過 `mc_enable_code_mode_run_vm` 註冊該能力。

```powershell
dotnet run --project tests/MiniRP.Core.Tests
.\apps\android\gradlew.bat -p apps/android :app:connectedDebugAndroidTest
```
