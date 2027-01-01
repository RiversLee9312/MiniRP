<a id="topic-1"></a>

# エージェント用コンテナ

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · **日本語** · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Windows、Linux、macOS はヘッドレス QEMU、Android は単一 APK 内の PRoot を使用する。4 プラットフォームは ARM64 Alpine 3.25 ユーザー空間と LayerFS のファイル版管理を共有する。各作業領域の永続ディレクトリはデスクトップでは VirtIO 9p、Android では PRoot からアクセスする。 ChatAgent、PresetAgent は `Workspace` を有効にできる。PresetAgent はプリセット共有の作業領域と許可済み Asset を使う。`workspace.execute` を宣言したプラグインは `api.Storage.getContainerAssetURL("workspace", {})` で現在の Linux コンテナの ContainerURL を取得できる。ホストの FFmpeg と cURL は仮想マシンを必要とせず、多くの場合高速で、FFmpeg はハードウェア支援を利用できる場合もある。

`Workspace.shell(input)` は現在の実行内で結果を待ち、stdout と stderr を統合してゲストの出力上限まで完全に届けます。上限を超えると明確に失敗します。`Workspace.startShell(input)` は `ValueTask<ShellController,ShellOutput>` を返します。Shell のジョブは起動したセッションの Outbox が管理し、作成した `exec` が終了しても取り消されません。`task.watch()` で `SharedFlow<ShellOutput>` を、`task.readHistory({cursor?,limit?})` で履歴を（引数を省略すると既定の履歴）、`task.controller.cancel()` でキャンセル要求を扱います。`const outbox = await api.Skills.open("Outbox")` の後、`outbox.listTasks()` と `outbox.getTask({id})` で同じタスク参照を取得できます。終態には作成時に決まり完全な出力を書き込む固有の AssetURL があり、リソース権限の対象です。出力値はサイズによって Asset に置き換わりません。旧 `waitShell`、`watchShell`、`cancelShell` は削除され、`startShell` は `StateFlow` を公開しなくなりました。

`shell`、`Curl`、`FFmpeg`、`FFprobe` の `seconds` は任意の制限時間。省略すると完了またはキャンセルまで実行する。
- イメージには Alpine の `apk`、BusyBox、Bash、curl、Node.js、npm、Python 3、pip、Git、jq、ripgrep（`rg`）、`sqlite3`、`pdftotext`、`unzip`、`zstd`、GNU diffutils がある。デスクトップ QEMU は共通のユーザーモードネットワーク、Android PRoot はホストネットワークを使用します。ツール引数は共通です。
- セッションのファイルと Linux ワークスペースの間でコピーする (`Assets`, `container`).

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
- `Curl` は独立して有効化でき、`api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})` を呼び出せる。`args` はコマンド名を除いた curl 本来の引数配列。ファイル引数には Asset URL を使い、`readAssets` または `writeAssets` で宣言する。`-o` などの明示的な出力先は成功時のみ確定する。`stdinAsset` で標準入力を渡せる。標準出力は Asset に保存され、`assetUrl` で既存の書き込み可能なファイルを指定できる。上限は各 Asset 128 MiB。ホストが別途ビルドした curl を同梱するため Room VM を待たずに使える。

## Android の作業コンテナ

Android の Linux ワークスペースはアプリの APK 内にある PRoot を使用します。PRoot は Android カーネル、アプリのシステム上の実行主体、ホストネットワーク（ループバックアドレスを含む）を共有します。実行ごとに独立したルート、作業、一時ディレクトリを使用します。アプリケーションレベルのパスとプロセスの制限は信頼できるコマンドと許可したプラグイン向けです。PRoot に独立したゲストカーネルのセキュリティドメインはありません。

4 プラットフォームは LayerFS Store、Project、Branch、Commit を使用する。チェックポイントはゲストまたは PRoot の追跡プロセスを停止して差分をコミットする。変更がない場合は同じ Commit を再利用し、同じ版の正常な再オープンではファイルを複製しない。通常コマンドの背景処理は継続し、取り消しや期限切れでは該当する子プロセスを止めて保存後に他の処理を再開する。終了時は全後代を停止する。PRoot の `memoryMiB` はプロセス単位のアドレス空間制限。

メタデータを損失なく表現できない場合や権限・I/O エラー時は新しいコミットを拒否し、直前の保存版を保持する。旧ディスクは読み取り専用移行のため保持する。



<a id="workspace-recovery"></a>

## 旧ワークスペースの復元

旧 ext4 チェックポイントへの初回アクセス時は、元のブロックを検証し、読み取り専用移行器からファイルとメタデータをインポートして LayerFS の版を検証後に参照を更新する。元ディスク、履歴分岐、復旧用コピーを保持する。旧 ELF・Python・npm のネイティブ依存は必要に応じ再ビルドする。検証済み旧署名プラグインは所属プリセットの修復まで無効状態を保持し、他のプリセットは利用できる。

MiniRP を終了して元のワークスペースをバックアップし、現在の SDK で検証または独立した復元コピーを作成してください。プリセットとルームの UUID を指定し、共有プリセットコンテナでは `room` に `preset` を指定します。出力先は元のディレクトリ外にある未作成のパスにしてください。 `source` に元のワークスペース全体、`newWorkspace` に独立コピーのパスを指定します。検証済みの元の署名者が旧プラグインを更新した場合、旧署名パッケージも復元用に保持します。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

オフライン復旧にはアプリを終了し、元のチェックポイントを未作成の新しいディレクトリへ出力する。出力は `workspace.raw`、`checkpoint.json`、`SHA256SUMS`、存在する場合は preARM コピー。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export-container-original "$source" "$preset" "$room" "$newDirectory"
```

<a id="topic-2"></a>

## ホストのメディアスキル

`FFmpeg` と `FFprobe` は別々に有効化する。Asset の認可は `Curl` と共通。`args` にはプログラム名を除くネイティブ引数を渡す。入力は `readAssets`、書き込み先は `writeAssets` に宣言し、`stdinAsset` と `pipe:0` で標準入力を渡す。`pipe:1` に書いた標準出力の `assetUrl` が結果に含まれる。出力ファイルのコミットは成功後のみ。

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url.href], readAssets: [url]})
```

ホストに FFmpeg があれば ChatAgent、EnvAgent、PresetAgent、TemporaryAgent が両スキルを利用できる。TemporaryAgent は標準出力からセッション内に一時 Asset を作成できる。

`image2` 入力の `minirp:frame-%d` はゼロから始まり、`readAssets` の宣言順に画像を読む。JPEG 1 枚の書き出しは `image2` の出力に宣言済みの書き込み可能な Asset を指定する。`lavfi` はテスト画像・音声を生成できる。

外部フィルターのリソースも Asset で渡す。Whisper の `model` は whisper.cpp モデル、`arnndn` の `model` はノイズ除去モデル、OCR の `datapath` は `language` に対応する traineddata ファイル 1 個を受け取る。`drawtext` の `fontfile` と字幕フィルターの `fontsdir` にはフォントファイルの Asset を指定する。

- メディアを調べるには `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]` を渡す。`ffprobe` が短い結果テキストと標準出力の Asset を返す。
- 変換では書き込み可能な Asset を作り `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]` を渡す。Asset URL に拡張子はないため `-f` で出力形式を指定する。
- H.264 MP4 は `-c:v libx264 -pix_fmt yuv420p -f mp4` で出力し、`-preset` と `-crf` で速度と品質を調整できる。2 パスでは `-passlogfile <log-asset-url> -x264-params mbtree=0` を使い、1 パス目でログの Asset を書き込み先、2 パス目で同じ URL を入力として宣言する。

ホストは FFmpeg CLI を別プロセスで実行する。共有ライブラリの AVIO コールバックでバイナリを転送し、宣言した Asset を分割して一時保存することで CLI と x264 のランダムアクセスを可能にする。同梱の FFmpeg ランタイムには `libx264` が含まれ、ランタイム全体に GPL 3.0 以降が適用される。対応機能は `-formats`、`-encoders`、`-decoders`、`-filters` で確認する。リモートメディアは `curl` で取得する。デバイスキャプチャ、ネットワークプロトコル、ホストのパスを直接読み書きするフィルターや分割形式は含まれない。

デスクトップ QEMU は作業領域の初回アクセスで起動する。読み取り専用 SquashFS の ARM64 ゲストは VirtIO 9p を通じて永続 `/workspace` を利用する。以後はカーネル、プロセス、一時領域を再利用する。チェックポイントでゲストを停止し、Room を離れる前に保存を確認して終了する。

QEMU モードでは Room ごとのゲストメモリは最大 2 GiB で、必要に応じて割り当てる。ゲストで cgroup v2 のメモリ制御が使えれば、`memoryMiB` でコマンドとその子プロセスの上限をさらに下げられる。Alpine に対応する musl を再ビルドし、pthread の既定スタックを 8 MiB とする。デスクトップ環境で ARM virt、GICv3、cortex-a72、VirtIO MMIO と TCG を使用し、カーネルと initrd を直接起動する。

作業領域の版は不変の LayerFS コンテンツツリー、重複排除したファイルオブジェクト、分岐参照を使用する。限定されたアーカイブは選択した履歴と必要な祖先だけを含み、内容と識別子を検証する。復元は永続ディレクトリに差分を適用する。梱包時は `guest.sha256` でゲストスクリプトとイメージを検証する。

明示的なアーカイブのインポートでは、同じボリューム内の非公開の候補 Store に内容を再現して検証し、その結果をアトミックに公開する。移行先の Store データベースと入力アーカイブ用の一時領域を確保する。通常の Commit、版の切り替え、正常な再オープンで Store 全体をコピーすることはない。

履歴は元の会話記録と世界スナップショットを保存し、復元時に全文索引を再構築する。削除会話の保持期間は引き続き適用される。永続作業ディレクトリを自動退避・削除せず、参照される LayerFS 履歴を保持する。

<a id="topic-3"></a>

## ビルド

1. x86-64 の Linux または WSL で root として `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` を実行する。curl、cpio、kmod、squashfs-tools, xz-utils、Python 3、C コンパイラ、make、binutils、patch が必要。Windows、Linux、macOS はこのビルドのイメージ、チェックサム、`ROOM_VM`, `ARM64_VIRT`, `HOST_FFMPEG`, `LAYERFS_WORKSPACE` マーカーを使用する。Android PRoot は同じルートイメージからユーザー空間の資産を生成する。読み取り専用イメージには Python のソースと起動時やよく使うインポート用のバイトコードを残す。それ以外のキャッシュは対応するソースがある場合だけ省く。 x64 ビルドホストでは専用のビルド名前空間に qemu-aarch64-static を登録して chroot 内で AArch64 プログラムを直接実行できるようにし、AArch64 C クロスコンパイラとターゲット用ランタイムも準備する。
2. Android は [PRoot ビルドガイド](../../../../eng/container/proot/README.md) と [LayerFS ビルドガイド](../../../../eng/container/layerfs/README.md) に従い bridge と読み取り専用移行器を作成し、`eng/build-android.ps1 -ProotRuntime <ディレクトリ> -LayerfsRuntime <ディレクトリ>` を実行する。APK に QEMU は入らない。
3. Windows x64 は固定 QCW と MiniRP VirtFS パッチを適用した QEMU 11.1.4 を必要とする。Linux/WSL で MinGW-w64、GLib、zlib、Ninja、クロス pkg-config を準備し、`sh eng/container/build-qemu.sh windows <検証済みソース> <ビルドディレクトリ>`。Windows で `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination <ランタイムディレクトリ>` により DLL を収集する。`eng/build-desktop.ps1 -QemuRuntime <ディレクトリ> -LayerfsRuntime <ディレクトリ>` でビルドし、システム PATH なしで同梱ツールを検証する。
4. `eng/curl/build.sh` でホスト用 curl をビルドする。curl 8.23.0、Mbed TLS 3.6.8、libssh2 1.11.1、nghttp2 1.71.0、zlib 1.4 と Mozilla CA バンドルを用意する。Android は OpenLDAP 2.6.16 と Linux ホスト用 NDK も必要。Linux はシステムの OpenLDAP 開発ライブラリを使い、`eng/curl/build.sh linux` でビルドできる。対象に合わせ `artifacts/curl-runtime/android`、`artifacts/curl-runtime/windows`、`artifacts/curl-runtime/linux` に出力する。プロトコルと機能は `--version` で確認する。
5. Linux x64 と Apple Silicon Mac は VirtIO 9p と mapped-xattr 対応 QEMU を使用し、`MINIRP_QEMU_RUNTIME` と `MINIRP_LAYERFS_RUNTIME` を設定する。[LayerFS ビルドガイド](../../../../eng/container/layerfs/README.md) と [macOS ガイド](macos.md) を参照し、実際のゲストとホストを検証する。
6. [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) を検証・展開し、[x264](https://www.videolan.org/developers/x264.html) のリビジョン `31e19f92f00c7003fa115047ce50978bc98c3a0d` を用意する。vcpkg は `ed403b337098c6dab8fbdf4dfdba9ec89612eb27` に固定する。`VCPKG_ROOT` を設定して `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` を実行し、生成されたターゲット接頭辞を `MINIRP_FFMPEG_DEPS` に設定する。Python 3.11 以降、CMake、Ninja、Autotools（autoconf-archive を含む）、pkg-config と対象の C/C++ ツールチェーンを用意し、`sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>` を実行する。Linux は zlib、libva、libdrm の開発パッケージを使う。Windows は MinGW-w64 を使用し、ライセンス文書は `MINIRP_MINGW_LICENSE` で指定できる。Android は `ANDROID_NDK_ROOT` の Linux ホスト用 NDK を使う。既定の配布元は `artifacts/ffmpeg-complete-runtime/<platform>`。Windows と Android では `-FfmpegRuntime`、Linux では `MINIRP_FFMPEG_RUNTIME` で変更できる。配布パッケージには GPL 本文と `ffmpeg-source.sha256` が含まれる。3 つのランタイムをビルドした後、アプリをパッケージ化する前に `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime` を実行する。共通の `ffmpeg-source.zip` を同じ GitHub リリースに添付し、各パッケージのチェックサムを照合する。対応するソースは「アプリについて」からダウンロードできる。

配布にはデスクトップ QEMU と同梱ライブラリの `qemu-source-desktop.zip`、共通 Alpine の `container-source-all.zip`、Android PRoot の `proot-source-android.zip`、読み取り専用移行器の `legacy-source-all.zip` を添付する。収集スクリプトは `eng/container/package-source.py`、`eng/container/package-image-source.py`、`eng/container/proot/collect-source.py`、`eng/container/layerfs/legacy/package-source.py`。macOS で実際に同梱したライブラリのソースを含める。



[QEMU の起動引数](https://www.qemu.org/docs/master/system/invocation.html)、[ARM virt](https://www.qemu.org/docs/master/system/arm/virt.html)、[Termux PRoot](https://github.com/termux/proot/tree/v5.1.107.105)、[ext4 ジャーナル](https://docs.kernel.org/filesystems/ext4/journal.html)を参照。
