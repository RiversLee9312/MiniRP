<a id="topic-1"></a>

# MiniRP

<!-- doc-languages -->
[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · **日本語** · [한국어](README.ko.md) · [Español](README.es.md) · [Français](README.fr.md) · [Deutsch](README.de.md)
<!-- /doc-languages -->

MiniRP は、遊びたい世界を自分の言葉で伝えられるロールプレイアプリです。手持ちのキャラクターカードや設定資料から始めることもできます。エージェントと登場人物や導入を決め、遊びに取り入れたいルールはプラグインにして、会話の中で実際に動かせます。

[Android・Windows・Linux 版のダウンロード](https://github.com/RiversLee9312/MiniRP/releases) · [プリセットガイド](docs/i18n/ja/presets/workflows.md) · [プラグイン開発](docs/i18n/ja/plugins/getting-started.md)

<a id="topic-2"></a>

## プレイ例『最後の渡し船』

_このプレイでのエージェントの応答とプラグインは、Android 版 OpenCode Go の DeepSeek V4.1 Flash 1017 が簡体字中国語で生成しました。この例とスクリーンショット内の文章は日本語訳です。_

> 私は灯台守。今夜は道に迷った小舟を港まで導きたい。

霧の向こうの船頭アランとは無線で話したい、とプレイヤーが伝えます。プリセット担当のエージェントが人物と導入を書き、無線ならではの制約も設定に加えました。アランには灯台守の声が聞こえても、灯台の中の様子は見えません。

プレイヤーは、夜の航海にもう少し手応えがほしくなりました。

> 一局の始まりには灯油が3つ分、舟は港まであと2区間。「灯りをつけて」とアランに言ったら油を1つ分使い、舟が1区間進む。港に着く前に接岸しようとしたら止めてほしい。

前の航海の記録も残したい、という希望を受け、プリセット担当がプラグイン担当に開発を依頼します。灯油の仕組みを書き上げ、試しに早すぎる接岸を指示すると、舟は止まったまま。読み直しても油は3つ分、残りは2区間です。テストしたプラグインがこのプリセットに導入されました。

<p>
  <img src="docs/screenshots/ja/tide-preset.webp" width="32%" alt="Android のプリセット作成画面。保存した人物、無線のルール、導入が一覧になっています。" />
  <img src="docs/screenshots/ja/tide-request.webp" width="32%" alt="プレイヤーが同じ会話で灯油、航路、接岸、進行の保存を指定しています。" />
  <img src="docs/screenshots/ja/tide-plugin.webp" width="32%" alt="プラグインのテスト結果。早すぎる接岸を拒否し、灯油、距離、プレイ回数が変化していません。" />
</p>

部屋に入ったプレイヤーが、わざと早めに接岸を頼みます。無線からは「……やってみた。無理だ」。灯台守が最初の灯りをともすと、アランはようやく右舷に光を見つけます。油の残量を尋ねると、会話に灯台の状態が表示されました。油はあと2つ分、岸まで1区間です。

<img src="docs/screenshots/ja/tide-light.webp" width="340" alt="Android のカードには油が二つ、岸まで一区間と表示され、アランが最初の点灯を確認しています。" />

二度目の合図で舟は港へ。スマートフォンのセーブデータをデスクトップの WebUI に読み込んで当直日誌を開くと、最初の航海が残っていました。灯りは2回、接岸時の油は1つ分です。

![デスクトップ WebUI の当直日誌。早すぎる接岸の拒否、二度の点灯、接岸、次の航海の初期状態が記録されています。](docs/screenshots/ja/tide-log.webp)

<a id="topic-3"></a>

## インストール

- **Android ARM64** は `MiniRP.apk` をダウンロードしてください。初回起動時に案内に従ってプロバイダーを追加し、既定のモデルを選びます。既存の版には上書きインストールできます。
- **Windows x64:** MSI でインストールし、スタートメニューから MiniRP を開きます。既定のワークスペースは `%LOCALAPPDATA%\MiniRP` です。
- **Linux x86-64** は Debian または Ubuntu で `sudo apt install ./minirp_<版本>_amd64.deb`、RPM 系では `sudo dnf install ./minirp-<版本>-1.x86_64.rpm` を実行します。デスクトップのワークスペースは `$XDG_DATA_HOME/minirp` を使い、既定値は `~/.local/share/minirp` です。
- **macOS ARM64** はソースから `MiniRP.app` をビルドできます。既定のワークスペースは `~/Library/Application Support/MiniRP` です。[macOS でのビルドと実行](docs/i18n/ja/project/macos.md)をご覧ください。

デスクトップ版には既存のワークスペースのパスを指定でき、以前の会話、プリセット、モデル設定を引き継げます。旧 ZIP と TAR.GZ は展開して実行できます。従来の `MINICHAT_*` 設定キーも読み取れます。新しい設定では `MINIRP_*` を使います。

<a id="topic-4"></a>

## 会話と遊び方

- **資料を調べる。** 人物は検索エージェントに調査を依頼できます。ツールトレースを展開すると検索先や読んだページが分かります。
- **世界を変える。** 世界パネルで「港が停電した。次の当番まで進めて」と伝えれば、ルールに従って事実と進行が更新されます。
- **画面を操作する。** Android とデスクトップ WebUI では返信内の OpenUI で状態の確認、フォーム入力、数値調整ができます。
- **別の展開を試す。** スナップショットのあるメッセージから分岐し、その時点の世界とエージェント状態を引き継いで遊べます。生成中の返信はいつでも止められます。Android とデスクトップ WebUI では、再試行すると送信直前の状態から別の返信を生成します。番号の左右の矢印で、モデルを再度呼び出さずにこの端末の再試行結果を切り替えられます。 明示的な分岐には現在の会話またはプリセットのタイトルを使った名前が付きます。たとえば「港からの分岐」です。再試行の候補はサイドバーの一つの項目にまとまり、元のメッセージの矢印から引き続き切り替えられます。

<a id="topic-5"></a>

## エージェントの役割

- **ChatAgent** は主な会話を担当し、検索エージェントや Web ツールを使います。システムプロンプトはプリセットごとに設定でき、`{date}` に対応します。
- **EnvAgent** は会話、確定した事実、ルールに基づき、物語を進める時機を決めます。事実、世界の状態、物語上の日付を編集し、完了後に変更を確定します。
- **PresetAgent** は専用ツールでプリセットを編集し、設定資料やキャラクターカードを読んで人物、ルール、導入を整理します。Android とデスクトップでは、プリセットの会話にある添付ボタンからファイルを送ります。未完成のプリセットは設定完了ツールを実行するまで開くたびに PresetAgent に戻ります。
- **SearchAgent** は一ターンに一つの検索または Web リクエストを完了します。検索の要否、ターン数、取得するページ、取り出して編集・キャッシュする資料を自分で決めます。最終結果の数に上限はありません。
- **BrowserAgent** は一時的なブラウザー担当で、ページを操作して全文を取得し、DB で Markdown を整えて本文と独立した要約を提出します。
- **PluginAgent** は PresetAgent から開発を引き継ぎ、そのプリセットに属するプラグインを書き、デバッグ、署名、デプロイします。

各エージェントは `AgentSession` のストリーミングイベント、ツールループ、キャンセル、コンテキスト圧縮、記憶ツールを共用します。UI の展開と折りたたみは表示のみを変え、モデルの思考設定には影響しません。

ChatAgent、PresetAgent、PluginAgent は `Workspace` スキルで ARM64 Alpine 3.25 コマンドを実行し、Asset とゲストファイル間でデータを転送できます。同じプリセットの PresetAgent と PluginAgent は Asset URL とコンテナ作業ディレクトリを共有します。Android と Windows x64 はランタイムとイメージを同梱し、作業ディレクトリは分岐やセーブとともに移行します。ビルド前に共通の[エージェントコンテナイメージと各プラットフォームのランタイム](docs/i18n/ja/project/agent-container.md)を準備してください。

各エージェントは `FFprobe` と `FFmpeg` を個別に有効化し、メディアのメタデータ読み取り、変換、切り抜きができます。両スキルはホストで実行し、セッションの Asset を直接交換します。[ホストのメディアスキル](docs/i18n/ja/project/agent-container.md#topic-2)

<a id="topic-6"></a>

## デスクトップ版を実行する

Windows と Linux では、`minirp` を起動すると WebUI が独立したウィンドウで開きます。`minirp --web` では既定のブラウザーを使います。`--no-open` を付けるとローカルサービスだけを起動し、アクセス用のリンクを表示します。デスクトップ環境のない環境や WSL でも使えます。起動ごとにローカルのループバックポートを使い、同じワークスペースを同時に開けるデスクトップのバックエンドは一つです。シェルから起動したサービスは `Ctrl+C` で停止できます。

ビルドには .NET SDK 10.0.405、Node.js 26 LTS、Python 3、CMake が必要です。Windows は Visual Studio の C++ デスクトップビルドツール、Linux/WSL は clang、zlib 開発パッケージ、標準 C/C++ リンクツールも必要です。ビルドスクリプトは固定版 CEF SDK で薄いホストをコンパイルし、インストーラーに同梱します。API やキャッシュの利用に取得用ブラウザーの起動は不要です。

<a id="topic-7"></a>

### デスクトップのインストールパッケージをビルドする

MSI、DEB、RPM、リリース用 APK を作成する前に、[コンテナとメディアのビルド手順](docs/i18n/ja/project/agent-container.md)に従って各環境を準備し、各プラットフォームの FFmpeg 実行ディレクトリに同じ `ffmpeg-source.zip` を配置してください。

Windows は WiX Toolset 6 で MSI を作成します。現在の Node.js x64 配布物からランタイムとライセンスをコピーします。配布ディレクトリは `-NodeRuntime` で指定できます。

```powershell
dotnet tool install --global wix --version 6.0.2
pwsh -File eng/package-windows.ps1
```

Linux は対象アーキテクチャで `dpkg-deb` または `rpmbuild` を使ってビルドします。RPM は対象ディストリビューションで作成します。出力先の既定は `artifacts/installers` です。Windows x64 と Linux x64 の自己完結型 Release ビルドでは .NET ホストをトリミングします。amd64 DEB の作成には、ClearScript V8 などのネイティブコードを可逆圧縮するために GNU `ar` と `xz` も必要です。

```sh
sh eng/package-linux.sh deb
sh eng/package-linux.sh rpm
```

パッケージ作成の前に、作業領域、インストーラーの出力先、依存関係キャッシュがあるボリュームの空き容量を確認します。Windows と Android のパッケージ作成では、既定で `artifacts/.scratch` を作業領域として使います。Linux では `TMPDIR` または `/tmp` を使います。空き容量の多いボリュームへ移すには `MINIRP_BUILD_SCRATCH` を設定します。この変数はコアテストとデスクトップのスモークテストにも適用されます。これらのテストは既定でシステムの一時ディレクトリを使います。パッケージ作成とコアテストは終了時に今回の作業領域を削除し、次回の実行時には作成から 1 日以上経過し、使用中でない領域も削除します。Android の PowerShell パッケージ作成スクリプトとコアテストのビルドにも Python 3 が必要です。WSL から Windows プログラムを実行できない場合は、仮想ディスクがある Windows ボリュームのマウント先（例: `/mnt/c`）を `MINIRP_WSL_HOST_PATH` に設定すると、ホスト側の空き容量も確認できます。

<a id="topic-8"></a>

### ソースから直接実行する

デスクトップの画像・音声・動画変換には 同梱の `ffmpeg` と `ffprobe`、PDF のメタデータ・ページ描画には `pdfinfo` と `pdftoppm`、画像からの PDF 作成には `img2pdf` を使います。テキスト読み取りと Asset URL の転送は単独で利用できます。

```powershell
pwsh -File eng/build-desktop.ps1
.\artifacts\desktop\win-x64\minirp.exe .
.\artifacts\desktop\win-x64\minirp.exe --web .
```

Linux または WSL でのビルドと実行：

```sh
sh eng/build-desktop.sh
./artifacts/desktop/linux-x64/minirp .
./artifacts/desktop/linux-x64/minirp --web .
```

Windows と Linux のどちらも `MINIRP_WEB_PREBUILT` でビルド済み静的リソースのディレクトリを指定できます。WebUI の `index.html` とデスクトップ OpenUI の `openui/index.html` を含めてください。

Linux ARM64 の出力は `linux-arm64` です。準備済み Alpine Room イメージと Linux 用スタンドアロン curl を収録します。別の場所は `MINIRP_CONTAINER_IMAGE`、`MINIRP_QEMU_RUNTIME`、`MINIRP_CURL_RUNTIME` で指定します。Linux はシステムの `qemu-system-aarch64` も使用できます。イメージと curl の準備は[エージェントコンテナ](docs/i18n/ja/project/agent-container.md)を参照してください。

WebUI ウィンドウと BrowserAgent は検証済みのブラウザーバイナリを共有しますが、各ウィンドウと取得タスクのプロファイル、Cookie、キャッシュは独立します。Windows は WebView2 Evergreen、システムの Chrome、Edge の順、Linux は Playwright Chromium の完全版、システムの Chromium、Chrome、Edge の順に試し、起動可能な Snap Chromium にも対応します。headless shell 単体ではアプリウィンドウを開けません。Linux は一般ユーザーで実行し、ブラウザーのサンドボックスを有効にしてください。

適切なランタイムがないと、まず互換性のあるローカル CEF を探します。初回ダウンロードは目的とサイズを示し、確認後に進捗を表示します。いつでも取消可能です。検証後はユーザーディレクトリのバージョン別キャッシュに保存して元の操作を続けます。「後で」なら次の必要時に確認します。Linux の GUI 案内には Zenity を使います。`MINIRP_BROWSER` で優先設定、`MINIRP_BROWSER=cef` で CEF を直接使用できます。ポータブル環境では絶対パスの環境変数 `MINIRP_BROWSER_DATA_DIR` でキャッシュのルートを指定できます。

初回起動時にプリセットを作成するか、インポートします。モデルとプロバイダーは WebUI の設定で管理し、ワークスペースの `.minirp-desktop.json` に保存します。従来の `.env` も環境プロバイダーの設定に使えます。書式は `.env.example` を参照してください。API キーは伏せ字で表示します。

`npm ci` でリポジトリの Playwright 依存関係をインストール後、`node tests/desktop-web-smoke.mjs <minirp 路径>` で隔離ワークスペースにおけるパッケージ版 WebUI を検証できます。テストはローカルの模擬モデルと既定で Playwright Chromium を使い、`MINIRP_TEST_BROWSER=chrome` でインストール済みの Chrome も指定できます。

<a id="topic-9"></a>

## Android

Android ビルドは現在 ARM64 向けです。Android Studio または JDK 25、SDK 37、NDK 30.0.16248370、Node.js 26 LTS が必要です。`JAVA_HOME` または PATH で JDK、`ANDROID_HOME` で Android SDK を選びます。Gradle がロックファイルに従って同梱の OpenUI リソースをビルドします。

```powershell
pwsh -File eng/build-android.ps1 -Install
```

複数端末が接続されている場合は `adb devices` でシリアル番号を確認し、`-Device` で選択します。`-Optimized` を加えるとデバッグ署名を使い、リリース用のコード・リソース縮小を有効にした APK を生成でき、上書き検証に使えます。

出力は `artifacts/MiniRP.apk` です。Android Studio で `apps/android` を開く場合は、先に `eng/build-native.ps1 -Runtime linux-bionic-arm64` でネイティブライブラリを生成してください。

Android の世界・プリセットの会話は全画面です。会話はストリーミング Markdown、折りたためるトレース、添付を表示し、検索トレースは字下げします。分岐対応のユーザーメッセージを長押しすると送信前の世界とエージェントの状態で新しい会話を作れます。履歴スナップショットのない旧メッセージは分岐できません。通常のルームと群像劇のルームのタイトルは EnvAgent が世界 Library で更新します。タイトルのない通常のルームは最初の会話ターンが完了すると EnvAgent が命名します。世界の会話で EnvAgent にタイトル変更を依頼するか、チャット設定で手動で変更できます。

プリセットは ChatAgent に非表示の導入メッセージを設定できます。その場合ホームに「新しい会話」ボタンが表示され、作成後に ChatAgent が歓迎の言葉を生成します。[新しい会話の導入を設定する](docs/i18n/ja/presets/workflows.md#topic-2)を参照してください。

ChatAgent は必要時に `OpenUI` スキルで Markdown にストリーミング UI を挿入できます。グラフ、表、フォーム、ローカル計算、フィルタ、画像、地図に対応します。「人数と日数で計算し直せる旅行予算の計算機を作って」と試せます。UI は会話に保存され、同じ実行中の入力はスクロールや展開後も保持されます。[Android の生成 UI](docs/i18n/ja/android/generated-ui.md)を参照してください。

Android の初回起動時は案内に従ってプロバイダーを追加し、モデル一覧を取得して既定のモデルを選びます。「よくわからない」を押すとモデルサービスや Web 検索・取得について助手に相談するプロンプトをコピーできます。地域で利用可能なサービス、サブスクリプションと API の料金、公式手順に沿った設定を尋ねられます。

「プロバイダー」で名前、プロトコル、アドレス、API キーを設定します。「モデル」で一覧を取得し、よく使うモデルを保存して各エージェントに割り当てます。会話入力欄の下から該当エージェントのモデルを切り替えられます。設定は DataStore、鍵は Android Keystore の AES-GCM で暗号化して保存します。ファイル選択画面では、種類を問わず通常のファイルを添付できます。エージェントは Asset URL からファイルにアクセスします。画像、音声、PDF、動画をメディアとしてモデルに直接渡せるかどうかは、プロトコルとモデルによります。会話ドロワーは Paging 3 でプリセット別に読み込み、既定でチャット一覧を開き、プリセット一覧を閉じます。

Android は文字列リソースを使い、AGP が言語一覧を自動生成します。システムでアプリごとの言語を設定でき、旧版は AppCompat で対応します。RTL では方向を持つアイコンが反転します。画面のアイコンには Google Fonts Material Symbols の公式サブセットを使います。アプリアイコンの原画とプラットフォーム別の書き出しに使う素材は `assets/branding` にあります。

.NET の Android/bionic NativeAOT は現在も実験的なサポートです。ネットワークとブラウザーは各プラットフォームのアダプターが処理し、エージェントの連携、プロトコル変換、ストレージは C# コアが担当します。Windows x64、WSL Linux x64、Android ARM64 の成果物を検証済みです。Linux と macOS のコアは各 NativeAOT ツールチェーンを使います。

<a id="topic-10"></a>

## プロバイダー

ネイティブ対応するプロトコルは OpenAI Responses、OpenAI Chat Completions、Anthropic Messages、Gemini、Ollama です。OpenAI 互換設定では DeepSeek、OpenRouter、Groq、Mistral、xAI、Together、Fireworks、SiliconFlow、Alibaba Cloud、Moonshot、Z.ai、Cerebras、SambaNova、Perplexity、NVIDIA、GitHub Models、LM Studio、カスタムアドレスを利用できます。

Android のプロバイダー設定とデスクトップ WebUI のプロバイダー設定 で [Coding Plan、Agent Plan、モデルサブスクリプションのテンプレート](docs/i18n/ja/project/provider-plans.md)を選択できます。

Android またはデスクトップ WebUI の「設定 → エージェント」で、画像と音声の説明に使うモデルを選びます。MiniRP は会話モデルの既知の入力形式とプロトコルに基づき、非対応のメディア形式について説明機能を既定で有効にします。対応する説明モデルを選ぶと、会話モデルに説明文と元の添付ファイルへのリンクが届きます。

音声説明には聞き取れる発話と関連する音が含まれます。Gemini または音声入力に対応する OpenAI Chat Completions 互換 API を使います。変換が必要な場合は冒頭の最大 30 秒だけを説明することがあり、対象区間をモデルに知らせます。

会話モデルの入力能力が不明な場合、対応する説明モデルを設定していれば既定で説明が生成されます。会話モデルの設定で画像説明と音声説明を個別に無効にできます。説明リクエストには対象の添付と説明の指示だけが含まれます。

互換性はサービスが実際に対応するモデル、ツール呼び出し、思考パラメーターによります。プロトコルはローカルのフィクスチャで回帰検証しており、各本番キーでの個別の結合試験は行っていません。専用クラウドアカウント認証と署名認証は現在のキー設定の対象外です。

Web 検索は DeepSeek、Tavily、Exa、Brave Search、ページ取得は DeepSeek、Tavily、Exa に対応します。Android と WebUI の「設定 → 検索と取得 API → プロバイダー」でそれぞれを選び、キーを入力します。同じサービスのキーは両方で使えます。DeepSeek は既定で保存済みモデルプロバイダーのキーを使います。

デスクトップ WebUI のリサーチ設定でサービスとキーを指定します。`MINIRP_SEARCH_PROVIDER` と `MINIRP_FETCH_PROVIDER` でもサービスを選べます。キーは `MINIRP_SEARCH_API_KEY`（DeepSeek）、`MINIRP_TAVILY_API_KEY`、`MINIRP_EXA_API_KEY`、`MINIRP_BRAVE_SEARCH_API_KEY` を使います。

検索・取得のキーは任意です。`realSearch` は選択先が未設定、失敗、結果なしなら [Mwmbl のキー不要検索 API](https://developer.mwmbl.org/) を試します。結果がなければ BrowserAgent がローカルブラウザーで、中国本土なら百度、Bing、他地域は Google、DuckDuckGo、Bing の順に試します。各経路とも同じ結果形式を使います。既定のページ取得は API が利用できない場合にローカルブラウザーの Fetch を使います。

<a id="topic-11"></a>

## Web のワークフロー

プリセットの `agentic_search` は既定で有効です。有効な場合 ChatAgent の `Search` スキルは `search` と `openUrl` で SearchAgent に委任します。EnvAgent、PresetAgent、PluginAgent にも二つだけを提供し、各スコープの検索・取得キャッシュを直接使います。無効なら ChatAgent が `SearchFull` で調査し、EnvAgent は世界に関する検索の指示を補えます。

`realFetch({ url, backend })` は共通のツールインターフェースを使います。

- `api` は選択したページ取得 API のみ呼びます。
- `local` は一時 BrowserAgent を明示使用します。途切れた疑いのあるページの再取得にも使えます。
- `api_then_local` は API エラー、タイムアウト、空の本文が返った場合にローカルブラウザーを使います。
- `auto` は設定済みの既定方針を使います。

API に信頼できる完全性フィールドがなければ `unknown` と記録します。ローカル収集には本文文字数の上限を設けず、原文を全量保管し、編集稿を `page/markdown` に保存します。長い内容は DB からページ単位で読みます。要約は別フィールドです。アクセス不能な埋め込みフレームには印を付け、全文取得済みと誤認しないようにします。

セッションの調査キャッシュは `api.Library.read(await api.Storage.getLibrary("research"))` で取得し、候補を読んで編集が許可された項目を更新できます。SearchAgent は `SearchWorkflow` で選択結果を提出します。分岐やセーブにはキャッシュのバージョンが保存されます。

BrowserAgent は `Browser` で現在のページを操作・収集し、取得タスクは `BrowserFetchWorkflow` で本文を、結果ページのタスクは `BrowserSearchWorkflow` で結果を提出します。`SearchFull` で設定済み API やキャッシュにもアクセスできます。ローカルページの操作は現在のブラウザータスクが行います。

エージェントは `api.ContainerFS` / `api.Assets` でセッションのファイルを作成・管理し、Markdown の返信にダウンロードリンクを含められます。Android の OpenUI カードも Asset 画像とダウンロードリンクに対応します。

ブラウザーツールはスナップショットの要素参照で操作対象を特定します。`browserNavigate`、`browserSnapshot`、`browserClick`、`browserType`、`browserPressKey`、`browserScroll`、`browserWait` を使い、`capturePage` / `finishFetch` で提出します。デスクトップは公式 Playwright MCP と C# MCP SDK、Android は WebView で同じインターフェースを実装します。ページの JavaScript は固定された収集コードだけが実行し、モデルはホスト上でコードを実行するツールを持ちません。

設計の参考：[Playwright MCP](https://playwright.dev/mcp/introduction)、[スナップショットと参照](https://playwright.dev/mcp/snapshots)、[agent-browser](https://github.com/vercel-labs/agent-browser)、[browser-use](https://docs.browser-use.com/open-source/tools)、[Microsoft UFO MCP](https://microsoft.github.io/UFO/mcp/overview/)、[OpenAI computer-use ドライバー](https://developers.openai.com/api/docs/guides/tools-computer-use-sdk-drivers)。

<a id="topic-12"></a>

## コンテキストとストレージ

ChatAgent、EnvAgent、SearchAgent のセッションと SQLite DB は `conversations/<preset>/<chat>/agents` に個別に保存します。PresetAgent のセッションと DB は `preset_sessions/<preset>` にあり、同じプリセットの全チャットで共有します。一時 BrowserAgent の DB は対象会話の `fetch` ディレクトリに置きます。

現在のエージェントの記憶庫の URL を `api.Storage.getLibrary("memory")` で取得し、`api.Library.read(url)` で開いて `notes` にアクセスします。`history` の `messages` は読み取り専用です。レコードは `api.Ripgrep.search` で検索し、書き込み可能なフィールドを `api.Ripgrep.replace` で部分編集します。コミット後の変更は生成を停止しても Code Mode をリセットしても残ります。

すべてのエージェントに、有用な情報を自ら記録し、古いノートを適時更新するよう指示します。`api.Library.read(await api.Storage.getLibrary("history"))` で自分の会話の元メッセージを検索し、モデルコンテキストの外からも順に読めます。圧縮では、タスク、事実、参照先、DB キーの要約を更新します。バックグラウンドで作成したチェックポイントを適用すると、対象の履歴全体を要約に置き換え、その後に追加されたメッセージを残します。フォアグラウンドでの圧縮では、未処理の入力を残します。要約を適用する際は、置き換えた履歴と前のチェックポイントをアーカイブします。世界の進捗と検索キャッシュは会話ごとに分離し、分岐で該当版を復元します。

すべてのエージェントが同じセッション経路でリクエストを構築し、入力を見積もり、圧縮を適用します。見積もりには実際に送信する指示、メッセージ、添付、ツール定義を含めます。プロバイダーが入力トークン数を返したら、次の要求では有効な基準を再利用し追加分だけを見積もります。圧縮、履歴の書き換え、モデル切り替えで古い基準は無効になります。PresetAgent は `api.Storage.getContainer("preset")` → `preset.library` で現在の設定を読み、スナップショットはプリセットストレージに保持します。

非同期圧縮は既定で有効です。使用量がコンテキストウィンドウの 70% に達すると、バックグラウンドでチェックポイントの作成を始めます。80% 以降は、完了したチェックポイントを適用し、その間に増えたメッセージをつなぐことができます。作成中は、既定では使用量が 95% に達するまで応答を続けます。同期・非同期とも現在の会話から分岐し、同じモデルで続行して末尾にチェックポイント生成のシステムメッセージを加えます。モデルウィンドウに入る元のメッセージ接頭部を保持し、ノートとアーカイブを読み取り専用で検索できます。生成したチェックポイントは後続のエージェントに関連する事実と正確な DB キーを示します。接頭部をキャッシュできるかはプロバイダーによります。

チェックポイントの適用後、MiniRP は残った内容から使用量を再推定します。Android とデスクトップ WebUI では、保存済みモデルの設定でコンテキストウィンドウを縮小し、圧縮しきい値や非同期圧縮の有効・無効を変更できます。入力欄を空にするかリセットすると、モデル API が報告したサイズを使用します。報告がない場合は、プロバイダーの設定値を使用します。モデルの出力用に余裕を確保します。

旧 Python 形式の会話は自動インポートし、元ファイルを会話ディレクトリの `migration/python-v1.json` にバックアップします。旧 `world_state.json` を保持し、そのプリセットの世界進捗とキャッシュも移行します。Python ランタイムはメインラインから削除済みで、最後に動作したチェックポイントは Git コミット `24a52c2` です。

<a id="topic-13"></a>

### エクスポートとインポート

- 右上のその他メニューからチャット設定を開くと、画像の選択や既定画像への復元ができます。通常のチャットと群像劇の各グループチャットで個別に画像を設定できます。サイドバーの一覧にはタイトルなどを表示し、画像はメッセージなどの必要な画面で引き続き使われます。
- Android とデスクトップ WebUI の群像劇ルームでは、参加中のほかのグループチャットをバブルで確認できます。Copilot がオフなら直接返信できます。Android ではフローティング表示をオンにして、MiniRP に他のアプリの上に表示する権限を与えると、バックグラウンドでも同じ操作パネルを使えます。参加中の全グループチャットが表示され、Copilot がオンの場合は Copilot のみが表示されます。新着メッセージの通知は別に設定でき、利用には通知の許可が必要です。
- プロモードでは、分岐の横の ⓘ で「返信の詳細」、右上から「会話の詳細」を開けます。トークン使用量はモデルへのリクエストの合計です。キャッシュ分は入力、推論分は出力に含まれます。コンテキストウィンドウには直近のリクエストの入力使用量が表示され、推定値にはその旨が示されます。
- Android では通常・群像劇チャットの「その他」から JSONL のトランスクリプトをエクスポートできます。世界、プリセット、プラグインのサブエージェント画面のダウンロードボタンも利用できます。プラグインのサブエージェントは選択中の実行を出力します。生成中の返信やツールがあれば、完了か停止後に行います。デスクトップでは対象会話またはパネルの入力欄で `/export-transcript 文件名.jsonl` を実行します。
- JSONL は UTF-8 です。先頭行に種類と出所、その後の各行にメッセージ、思考、ツール呼び出しと結果、カード、サブエージェント状態のいずれかを記録します。添付はファイル名とメディア型のみです。個人的な会話を含み得るため、共有前に内容を確認してください。
- Android のチャット一覧で Room を長押しすると、その Room をエクスポートできます。群像劇の Room には全チャットが含まれます。
- Android のプリセット一覧で長押しするとプリセットまたはセーブをエクスポートできます。プリセットには設定と所有プラグインが、セーブにはさらにそのプリセットの Room、会話、添付、分岐のスナップショット、スコープ内のプラグインデータが含まれます。
- Android またはデスクトップ WebUI のプリセット選択画面で、下部の「インポート…」からファイル形式を選ぶか説明を確認します。デスクトップ WebUI では、チャットアーカイブ `.minirp-room` を直接インポートできます。
- デスクトップはプリセットか Room を選択後 `/export-room <文件>`、`/export-preset <文件>`、`/export-save <文件>` を実行できます。復元は `/import-preset <文件>` または `/import-save <文件>` です。

インポートは元の UUID とプラグイン署名を保持します。同じ ID で内容が競合したら停止してローカルデータを残します。セーブには非公開の会話や添付が含まれることがあります。プロバイダーの認証情報、署名秘密鍵、未公開の草稿はエクスポートに含めません。

<a id="topic-14"></a>

## プラグイン

Android とデスクトップは共通の署名済み `.plugin` パッケージを使い、プラグインごとの V8 isolate を再利用します。マニフェストは Actions、Assets、Skill、添付、設定を宣言します。Actions は URL でイベントを配信し、Assets は WHATWG バイトストリームで読み、他のパッケージからのアクセスは可視性と証明書で検証します。組み込みの `base` はアプリ設定、プリセット作成の案内、オープンソースライセンス、リソースの閲覧・編集ツールを提供します。エージェントは添付とツールのリソースを Asset URL で受け取り、権限を持つエージェントでは `Assets` が既定で有効です。

[開発、署名、インストール](docs/i18n/ja/plugins/getting-started.md) · [API リファレンス](docs/i18n/ja/plugins/README.md) · [プラグイン SDK](sdk/javascript/) · [サンプルプラグイン](examples/stream-assets/plugin/) · [MIT ライセンス](LICENSE)

<a id="topic-15"></a>

## コードと検証

コアは .NET 10 と C# です。デスクトップでは同梱の React WebUI を ASP.NET Core で提供します。WebUI と Android は翻訳リソースおよび OpenUI カードのレンダラーを共有します。Android は Kotlin と Jetpack Compose Material 3 Expressive を使います。各ホストが UTF-8 の C ABI で同じ NativeAOT コアを呼び出します。

[プロジェクト構成](docs/i18n/ja/project/README.md)に HarnessCore、デスクトップ、Android、テスト、SDK、ビルドの入口を掲載しています。

NativeAOT コアは `LibraryImport` で P/Invoke を生成し、JSON はソースジェネレーター、SSE は .NET 標準のパーサーを使用します。C ABI は `mc_create`、`mc_dispatch`、`mc_poll`、`mc_release`、`mc_destroy` でセッションとイベントを管理し、`mc_binary_take` と `mc_binary_write` で生バイトを転送します。 イベント通知に対応するホストは、読み取りスレッドで `mc_wait_for_events` によりイベントを待ち、コアを破棄する前に `mc_stop_waiting_for_events` で待機を終了できます。Run 単位の Code Mode VM プロトコルを実装するホストは `mc_enable_code_mode_run_vm` でその機能を登録できます。

```powershell
dotnet run --project tests/MiniRP.Core.Tests
.\apps\android\gradlew.bat -p apps/android :app:connectedDebugAndroidTest
```
