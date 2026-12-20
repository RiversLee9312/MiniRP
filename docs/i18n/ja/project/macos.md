# macOS（Apple Silicon）

<!-- doc-languages -->
[简体中文](../../../project/macos.md) · [繁體中文](../../zh-TW/project/macos.md) · [English](../../en/project/macos.md) · **日本語** · [한국어](../../ko/project/macos.md) · [Español](../../es/project/macos.md) · [Français](../../fr/project/macos.md) · [Deutsch](../../de/project/macos.md)
<!-- /doc-languages -->

macOS ARM64 のデスクトップビルドはネイティブ .NET ホストと NativeAOT コアを使用し、React WebUI、SQLite Library、ClearScript V8 を共有します。アプリウィンドウには macOS の Cocoa と WebKit を使い、BrowserAgent には検証済みの Chromium ランタイムを使用します。

## ソースからビルド

Apple Silicon Mac に macOS 15 以降、Xcode Command Line Tools、.NET SDK 10.0.405、Node.js 26 LTS、Python 3.11+ を用意し、リポジトリのルートで次のコマンドを実行します。

```sh
sh eng/build-desktop.sh
./artifacts/desktop/osx-arm64/minirp --user-workspace
```

任意のワークスペースには、作成済みのディレクトリの物理絶対パスを指定してください。macOS の `/tmp` と `/var` はシステムのエイリアスであり、これらのパスはワークスペースの上位ディレクトリのリンク検証で拒否されます。次の方法で独立したディレクトリを作成できます。一時ワークスペースのテストでも、`TMPDIR` に物理パスを設定してください。

```sh
workspace=$(cd "$(mktemp -d)" && pwd -P)
./artifacts/desktop/osx-arm64/minirp --web --no-open "$workspace"
```

既定の出力先は `artifacts/desktop/osx-arm64` です。ビルドスクリプトの第1引数で変更できます。データを指定して開くには `minirp` にワークスペースのパスを渡します。`--user-workspace` の既定は `~/Library/Application Support/MiniRP`、`--web` はシステムブラウザ、`--no-open` はローカル WebUI サービスのみを起動します。サービスはフォアグラウンドで実行され、ローカル専用のアクセスリンクを表示します。Ctrl+C または SIGTERM で停止すると、ワークスペースが解放されます。 NativeAOT コアの発行には macOS SDK とリンカーが必要です。

`.app` をビルドする場合は macOS ARM64 用の公式 Node.js 26 LTS 配布物を使用し、`NODE_RUNTIME_DIR` に展開先を指定します。

```sh
MINIRP_NODE_RUNTIME="$NODE_RUNTIME_DIR" sh eng/package-macos.sh
open artifacts/installers/MiniRP.app
```

ローカルのアドホック署名済みアプリ `MiniRP.app` は既定で `artifacts/installers` に出力され、Finder で開いたり Applications に移動したりできます。再ビルド時は別の出力先を指定します。`MINIRP_WEB_PREBUILT` で既存の `wwwroot` を再利用し、`MINIRP_BUILD_SCRATCH` で十分な空き容量の一時保存先を選べます。

macOS では、Cocoa/WebKit ウィンドウは通常のデスクトッププロセスのメインスレッドで動作し、ローカルサービスも同じプロセスで実行されます。ウィンドウを閉じるか ⌘Q を押すと、サービスが停止してワークスペースが解放されます。アクセスリンクはネイティブウィンドウへ直接渡されます。Finder から `.app` を開くと、既定で `~/Library/Application Support/MiniRP` を使用します。

標準ビルドはシステムのプロセス起動機能を直接使用します。`exec` が `FD_CLOEXEC` ディスクリプタを保持することを確認したローカル Darwin 互換環境では、独立したビルドに `MINIRP_MACOS_COMPAT_EXEC=1` を明示的に設定できます。このオプションはホスト用の制御されたネイティブツールランチャーをパッケージ化し、署名します。

アプリバンドルの起動入口は `Contents/MacOS/minirp` です。ネイティブライブラリは `Contents/Frameworks`、ツールは `Contents/Helpers`、マネージドランタイムと WebUI は `Contents/Resources/runtime` に配置されます。ターミナルからこの入口に `--web --no-open` とワークスペースのパスを渡すこともできます。 NativeAOT はメイン実行ファイルの隣から SQLite を検索するため、`Contents/MacOS/libe_sqlite3.dylib` は `Frameworks` 内の同一ライブラリへの相対リンクです。

## ブラウザとオプションのツール

- アプリウィンドウには macOS の WebKit を使用します。BrowserAgent は既定で `/Applications`、`~/Applications` の順に Google Chrome、Microsoft Edge、Chromium の完全なインストールを探し、次に任意で同梱した Playwright Chromium と Playwright のキャッシュを確認します。`MINIRP_BROWSER=chrome`、`msedge`、`chromium` で対応する種類を優先できます。候補は Chromium 135 以上とサンドボックス付き MCP の動作確認を通過する必要があります。既定の `.app` にはサードパーティ製ブラウザを同梱しません。システムブラウザを別にインストールするか、明示的に `MINIRP_MACOS_BUNDLE_CHROMIUM=1` を設定し、元の署名とアプリ全体の整合性を確認してください。
- PDF のメタデータ、指定ページと領域の描画、画像の PDF 化には、アプリケーションとともにビルドされるネイティブの CoreGraphics と ImageIO ツールを使用します。Poppler や img2pdf の追加インストールは不要です。
- Linux Workspace は ARM64 QEMU TCG、VirtIO 9p と mapped-xattr、共通 Alpine イメージを使用する。`MINIRP_CONTAINER_IMAGE`、`MINIRP_QEMU_RUNTIME`、`MINIRP_LAYERFS_RUNTIME` に検証済みイメージ、QEMU、署名済み LayerFS ツールを設定する。[コンテナ](agent-container.md) と [LayerFS](../../../../eng/container/layerfs/README.md) を参照する。
- Python、Ninja、pkg-config、GLib、Pixman と libslirp を準備済みの場合、検証済み QEMU 11.1.4 ソースを `sh eng/container/build-qemu.sh macos <ソースディレクトリ> <ビルドディレクトリ>` でビルドできます。ローカル開発では `MINIRP_QEMU` を `<ビルドディレクトリ>/macos/qemu-system-aarch64` に設定し、`node eng/container/verify-macos.mjs "$MINIRP_QEMU"` で QMP、TCG、ネットワークデバイスを検証します。配布時はリンクされる依存関係とライセンスも収集・検証します。
- 配布またはアプリへの同梱には `python3 eng/container/prepare-macos.py "$MINIRP_QEMU" <new-runtime-directory> --licenses <actual-library-license-directory>` を実行し、依存ライブラリのコピーを収集、相対再配置、署名する。QMP 検証後、出力を `MINIRP_QEMU_RUNTIME` に指定する。明示的な互換ビルドでは `--launcher <signed-minirp-exec>` を追加できる。アプリの再配置と署名後に QMP を再検証する。
- スレッドへのシグナル配送が不完全な Darwin ARM64 互換環境では、QEMU 11.1.4 の独立したソースおよびビルドディレクトリを用意し、ビルドスクリプト実行時に `MINIRP_QEMU_MACOS_COMPAT=1` を指定します。ネストされた相対 dylib パスを使用するローカル QEMU ランタイムは外部ディレクトリに保持し、`MINIRP_QEMU` で実行ファイルを指定します。アプリに同梱する前に、実際の読み込みパスがアプリのネイティブコード配置に適合することを確認してください。
- 明示的な互換ビルドは最小の ARM64 TCG ヘッドレスシステムエミュレータに限定し、実際の POSIX シグナル配信を使う。`test-coroutine` と `test-darwin-arm64-signals` を実行する。通常の Apple Silicon には QEMU の既定の実装を使用する。
- ホストの Curl、FFmpeg、FFprobe は MiniRP 専用 Asset I/O ビルドを使用します。[コンテナのビルドガイド](agent-container.md) のバージョンに従ってソースと依存関係を用意し、Apple Silicon Mac で `eng/curl/build.sh macos`、`eng/ffmpeg/dependencies.sh macos`、`eng/ffmpeg/build.sh macos` を実行します。残りの引数は Linux と同じです。CMake、Ninja、pkg-config も必要です。ソースのアーカイブには macOS 標準の tar を使用します。生成物を `artifacts/curl-runtime/macos` と `artifacts/ffmpeg-complete-runtime/macos` に置くか、`MINIRP_CURL_RUNTIME` と `MINIRP_FFMPEG_RUNTIME` を設定します。Asset I/O には専用バイナリを使用します。配布時には `eng/ffmpeg/package-source.py` に `--macos` を指定して、4ターゲット分の対応ソースをまとめます。 macOS の CMake 依存ポートに Unix Makefiles を使用する場合は、新しい依存関係ビルドディレクトリで `MINIRP_FFMPEG_CMAKE_GENERATOR='Unix Makefiles' sh eng/ffmpeg/dependencies.sh macos <ビルドディレクトリ>` を実行し、`MINIRP_FFMPEG_DEPS` をその `installed/arm64-minirp-osx-make` に設定します。既定のジェネレータは引き続き使用でき、Meson ポートでは Ninja を使用します。実際の Mac triplet も対応ソースに含まれます。
- 対応するバージョンの `ffmpeg-source.zip` があれば、`python3 eng/ffmpeg/reuse-source.py <アーカイブ> <新規ディレクトリ>` で FFmpeg、x264、依存ソースアーカイブを復元・検証できます。`VCPKG_DOWNLOADS` に復元した `downloads` ディレクトリを設定すると、重複ダウンロードを避けられます。

## 検証

```sh
dotnet run --project tests/MiniRP.Core.Tests
npm ci
node tests/desktop-web-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-backend-process-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-macos-window-smoke.mjs ./artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib
node tests/desktop-macos-app-smoke.mjs ./artifacts/installers/MiniRP.app/Contents/MacOS/minirp
```

WebUI のスモークテストは一時ワークスペースとローカル模擬モデルを使用します。`MINIRP_TEST_BROWSER=chrome` でインストール済みの Chrome を選べます。対象の Mac では SQLite、V8、ブラウザ取得、添付ファイル、Curl、FFmpeg、Linux ワークスペースの初回呼び出しを、依存関係が利用可能な場合と不足する場合の両方で検証します。

`node eng/media/macos/verify-browser.mjs <node_modules を含む実際のランタイムディレクトリ> <ブラウザ実行ファイルの絶対パス>` で、隔離プロファイルとサンドボックス付き MCP による `about:blank` の遷移、評価、終了を確認します。`dotnet run --project tests/MiniRP.Core.Tests -- --filter FullyQualifiedName~BrowserTests.PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary` では、BrowserAgent によるシステムブラウザの検出とローカルの長いページの完全取得を確認できます。
