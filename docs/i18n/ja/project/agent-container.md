<a id="topic-1"></a>

# エージェント用コンテナ

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · **日本語** · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Android、Windows、Linux は同じ x86-64 Alpine イメージと各環境向けのヘッドレス QEMU を使う。ChatAgent、PresetAgent、PluginAgent は `Workspace` を有効にできる。PresetAgent と配下の PluginAgent はプリセットの作業領域と許可済み Asset を共有する。`workspace.execute` を宣言したプラグインは `api.Storage.getContainer("workspace")` で現在の Linux コンテナの ContainerURL を取得できる。ホストの FFmpeg と cURL は仮想マシンを必要とせず、多くの場合高速で、FFmpeg はハードウェア支援を利用できる場合もある。

- `api.Workspace.shell({command, seconds?, memoryMiB?, async?})` は `/workspace` で Bash を実行し、終了コードと統合出力を返す。同期呼び出しでは最大 1 MiB の UTF-8 テキストを Code Mode に返す。出力を切り詰めた場合は `outputTruncated` と `outputBytes` を返す。Shell の非同期呼び出しは `dbKey` と出力の `assetUrl` を返します。同じセッションで Workspace の Stub にある `shellJobs` を読みます。`stateFlow` で状態を受け取るか `current()` で現在の状態を読み、`dbKey` で絞り込みます。収集を終了してもジョブは続きます。
- ターンをまたいで Shell の結果を受け取るには `await api.Hooks.watch(workspace.shellJobs)` で購読します。受信箱にジョブの `dbKey` が届きます。
  `api.Hooks.watch({key})` で次のモデル呼び出し前の更新を購読し、`api.Library.openDB(await api.Storage.getLibrary("memory"))` で `running`、`failed`、`success` を確認する。非ゼロ終了、タイムアウト、出力上限 128 MiB への到達、中断では `failed` になり、それまでの出力は読める。

`shell`、`Curl`、`FFmpeg`、`FFprobe` の `seconds` は任意の制限時間。省略すると完了またはキャンセルまで実行する。
- イメージには Alpine の `apk`、BusyBox、Bash、curl、Node.js、npm、Python 3、pip、Git、jq、ripgrep（`rg`）、`sqlite3`、`pdftotext`、`unzip`、`zstd`、GNU diffutils がある。全環境でユーザーモードネットワークとツール引数は共通。
- セッションのファイルと Linux ワークスペースの間でコピーする (`assets`, `container`).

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
- `Curl` は独立して有効化でき、`api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})` を呼び出せる。`args` はコマンド名を除いた curl 本来の引数配列。ファイル引数には Asset URL を使い、`readAssets` または `writeAssets` で宣言する。`-o` などの明示的な出力先は成功時のみ確定する。`stdinAsset` で標準入力を渡せる。標準出力は Asset に保存され、`assetUrl` で既存の書き込み可能なファイルを指定できる。上限は各 Asset 128 MiB。ホストが別途ビルドした curl を同梱するため Room VM を待たずに使える。

<a id="topic-2"></a>

## ホストのメディアスキル

`FFmpeg` と `FFprobe` は別々に有効化する。Asset の認可は `Curl` と共通。`args` にはプログラム名を除くネイティブ引数を渡す。入力は `readAssets`、書き込み先は `writeAssets` に宣言し、`stdinAsset` と `pipe:0` で標準入力を渡す。`pipe:1` に書いた標準出力の `assetUrl` が結果に含まれる。出力ファイルのコミットは成功後のみ。

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url], readAssets: [url]})
```

ホストに FFmpeg があれば ChatAgent、EnvAgent、PresetAgent、SearchAgent、BrowserAgent、PluginAgent、およびプラグインが作成した TemporaryAgent が両スキルを利用できる。TemporaryAgent は標準出力からセッション内に一時 Asset を作成できる。

`image2` 入力の `minirp:frame-%d` はゼロから始まり、`readAssets` の宣言順に画像を読む。JPEG 1 枚の書き出しは `image2` の出力に宣言済みの書き込み可能な Asset を指定する。`lavfi` はテスト画像・音声を生成できる。

外部フィルターのリソースも Asset で渡す。Whisper の `model` は whisper.cpp モデル、`arnndn` の `model` はノイズ除去モデル、OCR の `datapath` は `language` に対応する traineddata ファイル 1 個を受け取る。`drawtext` の `fontfile` と字幕フィルターの `fontsdir` にはフォントファイルの Asset を指定する。

- メディアを調べるには `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]` を渡す。`ffprobe` が短い結果テキストと標準出力の Asset を返す。
- 変換では書き込み可能な Asset を作り `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]` を渡す。Asset URL に拡張子はないため `-f` で出力形式を指定する。
- H.264 MP4 は `-c:v libx264 -pix_fmt yuv420p -f mp4` で出力し、`-preset` と `-crf` で速度と品質を調整できる。2 パスでは `-passlogfile <log-asset-url> -x264-params mbtree=0` を使い、1 パス目でログの Asset を書き込み先、2 パス目で同じ URL を入力として宣言する。

ホストは FFmpeg CLI を別プロセスで実行する。共有ライブラリの AVIO コールバックでバイナリを転送し、宣言した Asset を分割して一時保存することで CLI と x264 のランダムアクセスを可能にする。同梱の FFmpeg ランタイムには `libx264` が含まれ、ランタイム全体に GPL 3.0 以降が適用される。対応機能は `-formats`、`-encoders`、`-decoders`、`-filters` で確認する。リモートメディアは `curl` で取得する。デバイスキャプチャ、ネットワークプロトコル、ホストのパスを直接読み書きするフィルターや分割形式は含まれない。

作業領域を初めて使うときに仮想マシンを起動する。Room を開くだけではディスクを作らない。システムは読み取り専用の XZ 圧縮 SquashFS、ホーム `/workspace` は独立したスパース ext4 ディスク。カーネル、プロセス、一時ディレクトリは再利用する。バックグラウンド出力は作業領域に保存できる。チェックポイント作成時には ext4 を短時間凍結し、Room を離れるとディスクを保存して終了する。

Room ごとのゲストメモリは最大 2 GiB で、QEMU が必要に応じて割り当てる。ゲストで cgroup v2 のメモリ制御が使えれば、`memoryMiB` でコマンドとその子プロセスの上限をさらに下げられる。Alpine に対応する musl を再ビルドし、pthread の既定スタックを 8 MiB とする。Android ARM64 は microVM と TCG、Windows x64 は利用可能なら WHPX を優先し TCG にも対応する。

Linux user-mode の `-R` はゲスト仮想アドレスを予約する。x86-64 の高位 vsyscall ページが `-R 4G` の範囲外にあり、Android ARM64 用 PRoot 試作版は起動に失敗する。[QEMU のオプション](https://www.qemu.org/docs/master/user/main.html) · [x86-64 ローダーのソース](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.4/linux-user/x86_64/elfload.c)

チェックポイントには ext4 のメタデータを含む作業ディスクの非ゼロページだけを保存する。256 KiB ごとに内容のハッシュで重複を除き Brotli で圧縮する。完全なアーカイブにはプリセットのセッション、チャット、分岐が参照するページを含める。取り込み時にサイズと SHA-256 を検証し、分岐時は選択したメッセージの状態を復元する。パッケージ作成時に `eng/container/guest.py` を `guest.sha256` と照合するため、変更後は共通イメージを再構築する。

履歴はセッションの原記録と世界のスナップショットを保持し、復元時に全文索引を再構築する。現行索引にはノートと想起対象のメッセージが入り、アーカイブ接頭辞で原文を検索できる。履歴のローカル圧縮はエクスポート形式に影響しない。削除セッションは圧縮して 30 日間保持する。自動整理は参照中の版を残し、期限切れの中断 VM 作業領域と Android の入出力用一時ファイルを削除する。

<a id="topic-3"></a>

## ビルド

1. x86-64 の Linux または WSL で root として `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` を実行する。curl、cpio、kmod、squashfs-tools, xz-utils、Python 3、C コンパイラ、make、binutils、patch が必要。Android、Windows、Linux で同じビルドのイメージ、チェックサム一覧、`ROOM_VM` マーカーを使う。読み取り専用イメージには Python のソースと起動時やよく使うインポート用のバイトコードを残す。それ以外のキャッシュは対応するソースがある場合だけ省く。
2. Android では署名検証済みの Termux aarch64 パッケージからヘッドレス QEMU と依存物を展開するか、`eng/container/build-qemu.sh android` で軽量版をビルドする。同じ QEMU 版に Termux のパッチと `eng/container/qemu-android-bionic.patch` を適用し、NDK コンパイラと依存先を設定する。readelf と patchelf を用意して `python3 eng/container/prepare-android.py <termux-prefix> artifacts/container-runtime/android` を実行し、独自ビルドは `--executable` で選ぶ。`eng/build-android.ps1` でビルドする。古いイメージによる空隙を防ぐため配布 APK はクリーンな Gradle 出力から作る。SquashFS は APK から直接読み取り専用で開き、カーネルと initrd は再利用可能なキャッシュに置く。
3. Windows では QEMU 公式が案内する Windows 配布元からインストールまたは展開し、`eng/container/prepare-windows.ps1 -Qemu <qemu-dir> -Destination artifacts/container-runtime/windows`、`eng/build-desktop.ps1` の順に実行する。x86-64 ターゲット、依存物、イメージがデスクトップ版に含まれる。新しいディレクトリに展開して起動し、PATH 上の QEMU に依存しないことを確認する。 軽量版は Linux で MinGW-w64（WHPX の VMX 定義を含む）、GLib、zlib、ターゲット用の pkg-config を用意し、`sh eng/container/build-qemu.sh windows <source> <build>` で QEMU 11.1.4 をビルドする。Windows で `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination artifacts/qemu-headless` を実行し、パッケージ作成時に `-QemuRuntime artifacts/qemu-headless` を指定する。従来の配布版も利用できる。
4. `eng/curl/build.sh` でホスト用 curl をビルドする。curl 8.23.0、Mbed TLS 3.6.8、libssh2 1.11.1、nghttp2 1.71.0、zlib 1.4 と Mozilla CA バンドルを用意する。Android は OpenLDAP 2.6.16 と Linux ホスト用 NDK も必要。Linux はシステムの OpenLDAP 開発ライブラリを使い、`eng/curl/build.sh linux` でビルドできる。対象に合わせ `artifacts/curl-runtime/android`、`artifacts/curl-runtime/windows`、`artifacts/curl-runtime/linux` に出力する。プロトコルと機能は `--version` で確認する。
5. Linux ホストはディストリビューションの `qemu-system-x86_64` または `MINIRP_QEMU_RUNTIME` で同梱した互換 QEMU を利用できる。`eng/build-desktop.sh` で Linux のデスクトップ WebUI をビルドする。Alpine イメージは同じものを使う。
6. [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) を検証・展開し、[x264](https://www.videolan.org/developers/x264.html) のリビジョン `31e19f92f00c7003fa115047ce50978bc98c3a0d` を用意する。vcpkg は `ed403b337098c6dab8fbdf4dfdba9ec89612eb27` に固定する。`VCPKG_ROOT` を設定して `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` を実行し、生成されたターゲット接頭辞を `MINIRP_FFMPEG_DEPS` に設定する。Python 3.11 以降、CMake、Ninja、Autotools（autoconf-archive を含む）、pkg-config と対象の C/C++ ツールチェーンを用意し、`sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>` を実行する。Linux は zlib、libva、libdrm の開発パッケージを使う。Windows は MinGW-w64 を使用し、ライセンス文書は `MINIRP_MINGW_LICENSE` で指定できる。Android は `ANDROID_NDK_ROOT` の Linux ホスト用 NDK を使う。既定の配布元は `artifacts/ffmpeg-complete-runtime/<platform>`。Windows と Android では `-FfmpegRuntime`、Linux では `MINIRP_FFMPEG_RUNTIME` で変更できる。配布パッケージには GPL 本文と `ffmpeg-source.sha256` が含まれる。3 つのランタイムをビルドした後、アプリをパッケージ化する前に `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime` を実行する。共通の `ffmpeg-source.zip` を同じ GitHub リリースに添付し、各パッケージのチェックサムを照合する。対応するソースは「アプリについて」からダウンロードできる。

[QEMU の起動引数](https://www.qemu.org/docs/master/system/invocation.html)、[WHPX アクセラレーション](https://www.qemu.org/docs/master/system/whpx.html)、[Termux のヘッドレス QEMU](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless)、[ext4 ジャーナル](https://docs.kernel.org/filesystems/ext4/journal.html)を参照。
