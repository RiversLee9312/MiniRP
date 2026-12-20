<a id="topic-1"></a>

# MiniRP

<!-- doc-languages -->
[简体中文](README.md) · [繁體中文](README.zh-TW.md) · **English** · [日本語](README.ja.md) · [한국어](README.ko.md) · [Español](README.es.md) · [Français](README.fr.md) · [Deutsch](README.de.md)
<!-- /doc-languages -->

MiniRP is a role-playing app. Describe a world in your own words, or bring a character card or setting document. The agents work with you to create the characters and opening scene. They can also write plugins that put your rules into effect during play.

[Download for Android, Windows or Linux](https://github.com/RiversLee9312/MiniRP/releases) · [Preset guide](docs/i18n/en/presets/workflows.md) · [Plugin development](docs/i18n/en/plugins/getting-started.md)

<a id="topic-2"></a>

## Playing *The Last Ferry*

_DeepSeek V4.1 Flash 1017 generated the agent replies and plugin in Simplified Chinese during this playthrough on Android using OpenCode Go. The example and the text in its screenshots are translated into English._

> I'm the lighthouse keeper. Tonight I have to guide a lost boat into port.

The player wants Lan, the ferry pilot, to speak over the radio through the fog. The preset agent writes the character and the opening scene, including one consequence of using the radio: Lan can hear the keeper but cannot see what happens inside the lighthouse.

The player asks for a harder crossing.

> Start each round with three measures of lamp oil and the boat two stretches from port. When I tell Lan to light the lamp, spend one measure and move one stretch closer. Only let the boat dock when it reaches port.

The player also wants a record of the previous crossing. The preset agent delegates the rules to the plugin agent, which writes a lamp-oil plugin and tests an early docking attempt. The boat stays put. A second read still shows three measures of oil and two stretches to go. The tested plugin is then installed for this preset.

<p>
<img src="docs/screenshots/en/tide-preset.webp" width="32%" alt="Creating a preset on Android: the agent lists the saved character, radio restriction and opening." />
<img src="docs/screenshots/en/tide-request.webp" width="32%" alt="The player describes lamp oil, distance, docking and saved progress in the same conversation." />
<img src="docs/screenshots/en/tide-plugin.webp" width="32%" alt="The preset agent reports that premature docking was blocked and that oil, distance and round count stayed unchanged." />
</p>

In the room, the player deliberately asks Lan to dock early. “Tried it. Can't make it,” comes the reply over the radio. Only after the keeper lights the lamp does Lan see a light to starboard. When asked how much oil is left, the chat shows the lighthouse state: two measures of oil, one stretch from shore.

<img src="docs/screenshots/en/tide-light.webp" width="340" alt="The Android chat card shows two measures of oil left and one stretch to shore. Lan confirms below that the first signal was counted." />

The second signal guides Lan into port. The player imports the phone save into the desktop WebUI and opens the watch log. The first crossing is still there: two signals, one measure of oil left on arrival.

![The desktop WebUI watch log records premature docking being blocked, two signals, successful docking and the next round’s initial state.](docs/screenshots/en/tide-log.webp)

<a id="topic-3"></a>

## Installation

- **Android ARM64:** Download `MiniRP.apk`. On first launch, follow the prompts to add a model provider and choose a default model. Install over an existing version to update it.
- **Windows x64:** Install the MSI and open MiniRP from Start. The default workspace is `%LOCALAPPDATA%\MiniRP`.
- **Linux x86-64:** On Debian or Ubuntu run `sudo apt install ./minirp_<版本>_amd64.deb`. On RPM distributions run `sudo dnf install ./minirp-<版本>-1.x86_64.rpm`. The desktop workspace is `$XDG_DATA_HOME/minirp`, which defaults to `~/.local/share/minirp`.
- **macOS ARM64:** Build `MiniRP.app` from source. The default workspace is `~/Library/Application Support/MiniRP`. See [build and run on macOS](docs/i18n/en/project/macos.md).

On the desktop you can pass an existing workspace path to keep using its conversations, presets and model settings. Older ZIP and TAR.GZ releases can be extracted and run directly. Existing `MINICHAT_*` configuration keys are still recognized. New settings use `MINIRP_*`.

<a id="topic-4"></a>

## Conversations and gameplay

- **Research.** Characters can ask a search agent to find sources. Expand the tool trace to see which pages it searched or read.
- **Change the world.** Tell the agent in the world panel, “The port has lost power. Advance to the next shift.” It updates facts and story progress according to the preset rules.
- **Use interactive interfaces.** Android and desktop WebUI can display OpenUI components directly inside a reply to check state, fill out forms or adjust values.
- **Try another storyline.** Branch from a message with a snapshot to continue with the world and agent state as they were then. You can stop a reply at any point during generation. On Android and the desktop WebUI, Retry generates another reply from the state before you sent the message. Use the arrows beside the counter to switch between local retries without calling the model again. An explicit branch gets a localized name based on the current conversation or preset title, such as “Branch of Harbor.” Retry variants share one sidebar entry, and you can still switch between them using the arrows at the original message.

<a id="topic-5"></a>

## How the agents share the work

- **ChatAgent** carries the main conversation and calls agentic search and web tools. Its system prompt is configurable per preset and supports `{date}`.
- **EnvAgent** decides when to advance the story based on dialogue, established facts and preset rules. It can edit facts, world state and the story date, then commit the changes.
- **PresetAgent** edits presets with precise tools and reads setting documents and character cards to organize characters, world rules and openings. Use the attachment picker in the preset conversation on Android or desktop. Opening an unfinished preset returns you to PresetAgent until it completes setup through its tool.
- **SearchAgent** handles one search or page request per turn. It chooses whether and how many rounds to search, which pages to retrieve, and what to recall, edit or cache. There is no fixed limit on final result count.
- **BrowserAgent** is a temporary browser agent. It operates pages, collects full text, refines Markdown in the DB and submits the body and a separate summary.
- **PluginAgent** handles plugin development delegated by PresetAgent. It writes, debugs, signs and deploys plugins belonging to the preset.

Agents share `AgentSession` streaming events, tool loops, cancellation, context compaction and memory tools. Expanding or collapsing a trace affects only what is displayed. It does not change reasoning settings in the model request.

ChatAgent, PresetAgent and PluginAgent can activate `Workspace` to run ARM64 Alpine 3.25 commands and transfer data between Assets and guest files. PresetAgent and PluginAgent within a preset share Asset URLs and a container working directory. Android and Windows x64 bundle the runtime and image. The working directory follows branches and saves. Prepare the common [agent container image and platform runtimes](docs/i18n/en/project/agent-container.md) before building.

Agents can separately activate `FFprobe` and `FFmpeg` to read media metadata or transcode and trim media. Both Skills run on the host and exchange session Assets directly. [Host media skills](docs/i18n/en/project/agent-container.md#topic-2)

<a id="topic-6"></a>

## Run the desktop app

On Windows and Linux, running `minirp` opens the WebUI in a standalone window. `minirp --web` uses the default browser. Add `--no-open` to start the local service and print its access link, including on headless systems and WSL. Each launch uses a loopback port, and each workspace allows one desktop backend at a time. Press `Ctrl+C` to stop a service launched from a shell.

Builds require .NET SDK 10.0.405, Node.js 26 LTS, Python 3 and CMake. Windows also requires Visual Studio desktop C++ build tools. Linux and WSL need clang, zlib development headers and standard C/C++ linker tools. Build scripts compile a thin host with a pinned CEF SDK. Installers include the host program. Fetching through an API or cache does not launch the retrieval browser.

<a id="topic-7"></a>

### Build desktop installers

Before packaging an MSI, DEB, RPM or release APK, follow the [container and media build instructions](docs/i18n/en/project/agent-container.md). Place the same `ffmpeg-source.zip` in each platform’s FFmpeg runtime directory.

On Windows use WiX Toolset 6 to build an MSI. The script copies the runtime and license from the current Node.js x64 distribution. Use `-NodeRuntime` to specify its directory.

```powershell
dotnet tool install --global wix --version 6.0.2
pwsh -File eng/package-windows.ps1
```

On Linux build on the target architecture using `dpkg-deb` or `rpmbuild`. Build RPMs on the target distribution. Installers are written to `artifacts/installers` by default. Self-contained Release builds for Windows x64 and Linux x64 trim the .NET host. Building amd64 DEBs also requires GNU `ar` and `xz` for lossless compression of native code such as ClearScript V8.

```sh
sh eng/package-linux.sh deb
sh eng/package-linux.sh rpm
```

Packaging checks the volumes used for staging, installer output, and dependency caches before starting. Windows and Android packaging stage under `artifacts/.scratch` by default. Linux packaging uses `TMPDIR` or `/tmp`. Set `MINIRP_BUILD_SCRATCH` to put staging on a volume with more room. The core and desktop smoke tests also accept this variable and default to the system temp directory. Packaging and core tests remove each run’s staging on exit and reclaim unlocked staging older than one day on the next run. The Android PowerShell packaging script and the core test build also require Python 3. If WSL cannot run Windows programs, set `MINIRP_WSL_HOST_PATH` to the mounted Windows volume that holds its virtual disk, such as `/mnt/c`, to check free space on the host as well.

<a id="topic-8"></a>

### Run from source

Desktop image and audiovisual conversion uses the bundled `ffmpeg` and `ffprobe` executables. PDF metadata and page rendering use `pdfinfo` and `pdftoppm`. Image-to-PDF conversion uses `img2pdf`. Text reading and Asset URL handoff work independently.

```powershell
pwsh -File eng/build-desktop.ps1
.\artifacts\desktop\win-x64\minirp.exe .
.\artifacts\desktop\win-x64\minirp.exe --web .
```

Build and run on Linux or WSL:

```sh
sh eng/build-desktop.sh
./artifacts/desktop/linux-x64/minirp .
./artifacts/desktop/linux-x64/minirp --web .
```

Both Windows and Linux build scripts accept `MINIRP_WEB_PREBUILT` for a prebuilt static assets directory. It must contain the WebUI’s `index.html` and desktop OpenUI’s `openui/index.html`.

Linux ARM64 output is under `linux-arm64`. The build includes prepared Alpine Room images and standalone curl for Linux. Override their locations with `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME` and `MINIRP_CURL_RUNTIME`. Linux can use system `qemu-system-aarch64`. See [agent container](docs/i18n/en/project/agent-container.md) for image and curl preparation.

WebUI windows and BrowserAgent share a verified browser binary. Each window and retrieval task has its own browser profile, cookies and cache. Windows prefers WebView2 Evergreen, then system Chrome or Edge. Linux prefers full Playwright Chromium, then system Chromium, Chrome or Edge, including a working Snap Chromium installation. A standalone headless shell cannot provide an app window. Launch as an ordinary Linux user for browser sandboxing.

If no suitable runtime is available, MiniRP first looks for compatible local CEF. Before its first download it explains the purpose and size. After confirmation it displays progress and allows cancellation at any time. Successful verification stores the runtime in a versioned user cache and resumes the interrupted operation. Choose Later to reconsider next time. Linux uses Zenity for graphical installation prompts. `MINIRP_BROWSER` sets a preference. `MINIRP_BROWSER=cef` selects CEF directly. Portable setups can set the cache root with the absolute-path environment variable `MINIRP_BROWSER_DATA_DIR`.

Create or import a preset on first run. Manage models and providers in WebUI settings, stored in the workspace’s `.minirp-desktop.json`. Legacy `.env` files can still configure the environment provider. See `.env.example` for the format. API key fields are masked.

After installing the repository’s Playwright dependencies with `npm ci`, run `node tests/desktop-web-smoke.mjs <minirp 路径>` to verify the packaged WebUI in an isolated workspace. Tests use a local mock model and Playwright Chromium by default. Set `MINIRP_TEST_BROWSER=chrome` to use an installed Chrome instead.

<a id="topic-9"></a>

## Android

Android ARM64 builds are available. They require Android Studio or JDK 25, SDK 37, NDK 30.0.16248370 and Node.js 26 LTS. Select the JDK through `JAVA_HOME` or PATH and the Android SDK through `ANDROID_HOME`. Gradle builds the APK’s OpenUI assets from the lockfile.

```powershell
pwsh -File eng/build-android.ps1 -Install
```

For multiple connected devices, list serials with `adb devices` and select the target with `-Device`. Add `-Optimized` to produce a debug-signed APK with release code and resource shrinking for in-place upgrade testing.

Output: `artifacts/MiniRP.apk`. You can also open `apps/android` in Android Studio. Run `eng/build-native.ps1 -Runtime linux-bionic-arm64` first to generate the native library.

Android world and preset conversations open full screen. Conversations support streaming Markdown, collapsible tool traces and attachments, with indented search traces. Long-press a branchable user message to start a conversation from the world and agent state immediately before it was sent. Older messages without snapshots cannot branch. EnvAgent updates ordinary and ensemble room titles through the world Library. EnvAgent names an unnamed ordinary room after its first completed conversation turn. Ask EnvAgent to update the title in the World conversation, or rename it manually in Chat settings.

Presets can configure a hidden opening system message for ChatAgent. With an opening configured, the home page shows “New conversation” and ChatAgent generates a welcome after creation. See [set an opening for new conversations](docs/i18n/en/presets/workflows.md#topic-2).

ChatAgent can activate `OpenUI` to insert streaming interactive interfaces into Markdown. Components include charts, tables, forms, local calculations, filters, images and maps. Try “Make a travel budget calculator with adjustable headcount and days.” The interface is saved with the conversation. Input survives scrolling and expansion during the same app run. See [Android generative UI](docs/i18n/en/android/generated-ui.md).

On first launch, Android guides you through adding a provider, retrieving its model list and choosing a default. Choose “I don’t understand” to copy a help prompt about model services or search and retrieval. Ask an assistant to find services available in your region, verify subscription and API prices and guide setup using official documentation.

In Providers, set the name, protocol, address and API key. In Models, fetch available models, save favorites and assign models to agents. The composer also lets you switch the relevant agent models. Provider configuration uses DataStore and keys are encrypted with Android Keystore AES-GCM. Use the file picker to attach ordinary files of any type. Agents access them through Asset URLs. Whether images, audio, PDFs or video can also be passed directly to the model as media depends on the protocol and model. The conversation drawer uses Paging 3 per preset. Initially it opens the chat list with the preset list collapsed.

Android uses string resources and AGP generates the language list. Select an app language in system settings. AppCompat handles older systems. RTL is supported, including mirrored directional icons. Interface icons use an official Google Fonts Material Symbols subset. The app icon artwork and assets used for platform exports are in `assets/branding`.

.NET NativeAOT support for Android/bionic remains experimental. Platform adapters handle Android and desktop network and browser requests. The C# core handles agent orchestration, protocol translation and storage. Artifacts have been validated on Windows x64, WSL Linux x64 and Android ARM64. Linux and macOS cores use their respective NativeAOT toolchains.

<a id="topic-10"></a>

## Providers

Native protocols include OpenAI Responses, OpenAI Chat Completions, Anthropic Messages, Gemini and Ollama. OpenAI-compatible configurations cover DeepSeek, OpenRouter, Groq, Mistral, xAI, Together, Fireworks, SiliconFlow, Alibaba Cloud, Moonshot, Z.ai, Cerebras, SambaNova, Perplexity, NVIDIA, GitHub Models, LM Studio and custom endpoints.

Android provider settings and desktop provider settings offer [Coding Plan, Agent Plan and model subscription templates](docs/i18n/en/project/provider-plans.md).

In Android or the desktop WebUI, go to Settings → Agents to choose separate image and audio description models. MiniRP enables descriptions by default for media types the chat model is known to lack, based on its input capabilities and protocol. Once you select the corresponding description model, the chat model receives a text description and a link to the original attachment.

Audio descriptions cover intelligible speech and relevant sounds. Use Gemini or an OpenAI Chat Completions-compatible endpoint supporting audio input. When conversion is needed, the description may cover only the first 30 seconds. The model receives the segment range.

When the chat model’s input capabilities are unknown, descriptions run by default if the corresponding description model is configured. You can turn image and audio descriptions off separately in the chat model’s settings. Each description request contains only the relevant attachment and the instructions for describing it.

Compatibility depends on actual model, tool-call and reasoning-parameter support. Protocol regression tests use local fixtures. The project has not tested every service with a live key. Platform-specific cloud sign-in and signed authentication are outside the current key configuration.

Web search supports DeepSeek, Tavily, Exa and Brave Search. Page retrieval supports DeepSeek, Tavily and Exa. In Android and WebUI Settings → Search and retrieval APIs → Providers, choose services and enter keys separately. One service’s key works for both search and retrieval. DeepSeek defaults to the key of the saved model provider.

Choose services and enter keys in the desktop research settings, or select services with `MINIRP_SEARCH_PROVIDER` and `MINIRP_FETCH_PROVIDER`. Key variables are `MINIRP_SEARCH_API_KEY` (DeepSeek), `MINIRP_TAVILY_API_KEY`, `MINIRP_EXA_API_KEY` and `MINIRP_BRAVE_SEARCH_API_KEY` respectively.

Search and retrieval keys are optional. When the selected service is unconfigured, fails or returns no results, `realSearch` tries [Mwmbl’s keyless search API](https://developer.mwmbl.org/). If Mwmbl also has no usable results, BrowserAgent tries search sites in order using the existing local browser. In mainland China it tries Baidu and Bing. Elsewhere it tries Google, DuckDuckGo and Bing. All sources use the same result format. The default page retrieval strategy uses local browser Fetch when an API is unavailable.

<a id="topic-11"></a>

## Web search and retrieval

The preset’s `agentic_search` defaults to on. When enabled, ChatAgent’s `Search` Skill delegates through `search` and `openUrl` to SearchAgent. EnvAgent, PresetAgent and PluginAgent also receive only these two tools, using search and web cache in their respective scopes. With it disabled, ChatAgent uses `SearchFull` to research independently. EnvAgent can supply additional search guidance for the current world.

`realFetch({ url, backend })` uses the same tool interface across strategies:

- `api` calls only the selected retrieval API.
- `local` explicitly uses a temporary BrowserAgent, for example to refetch a possibly truncated page.
- `api_then_local` uses the local browser on API error, timeout or empty body.
- `auto` uses the configured default strategy.

If the API lacks a reliable completeness field, record `unknown`. Local capture has no body character cap. The original is archived in full and the editable version stored in `page/markdown`. Read long content through DB pagination. Summaries have a separate field. Inaccessible embedded frames are marked so a capture is not incorrectly labeled complete.

Use `api.Library.read(await api.Storage.getLibrary("research"))` to locate the current session’s research cache. Read candidates and edit permitted records. SearchAgent submits selected results through `SearchWorkflow`. Branches and archives retain the cache version.

BrowserAgent uses `Browser` to operate and capture the current page. Fetch tasks submit bodies through `BrowserFetchWorkflow`, and results-page tasks submit results through `BrowserSearchWorkflow`. BrowserAgent can also call configured APIs or check caches through `SearchFull`. The current browser task handles local page operations.

Agents can create and manage session files with `api.ContainerFS` / `api.Assets` and provide Markdown download links in replies. Android OpenUI cards also support Asset images and download links.

Browser tools locate page content using element references in snapshots: `browserNavigate`, `browserSnapshot`, `browserClick`, `browserType`, `browserPressKey`, `browserScroll` and `browserWait`, followed by `capturePage` / `finishFetch` to submit. Desktop reuses official Playwright MCP and the C# MCP SDK. Android implements the same platform interface with WebView. Only fixed capture code executes page JavaScript. Models have no tool for executing host code.

Design references: [Playwright MCP](https://playwright.dev/mcp/introduction), [snapshots and references](https://playwright.dev/mcp/snapshots), [agent-browser](https://github.com/vercel-labs/agent-browser), [browser-use](https://docs.browser-use.com/open-source/tools), [Microsoft UFO MCP](https://microsoft.github.io/UFO/mcp/overview/) and [OpenAI computer-use drivers](https://developers.openai.com/api/docs/guides/tools-computer-use-sdk-drivers).

<a id="topic-12"></a>

## Context and storage

ChatAgent, EnvAgent and SearchAgent have separate sessions and SQLite DBs under `conversations/<preset>/<chat>/agents`. PresetAgent’s session and DB under `preset_sessions/<preset>` are shared by conversations in that preset. A temporary BrowserAgent stores its DB in the conversation’s `fetch` directory.

Get the current agent’s memory URL with `api.Storage.getLibrary("memory")`. Open it with `api.Library.read(url)` to access `notes`. The `messages` store in `history` is read-only. Prefer `api.Ripgrep.search` to locate records and `api.Ripgrep.replace` to edit writable fields. Committed changes survive cancellation and Code Mode resets.

All agents are prompted to save useful information proactively and update stale notes. Use `api.Library.read(await api.Storage.getLibrary("history"))` to search and page through original messages in the agent’s session independently of the model context. Compaction updates a rolling summary of tasks, facts, references and DB keys. An applied background checkpoint replaces all history it covered and keeps messages added afterward. Foreground compaction keeps pending input. Applying a summary archives the replaced history and the previous checkpoint. World progress and search caches are isolated by chat and restored to the corresponding versions when branching.

All agents construct requests, estimate input and apply compaction through the same session path. Estimates use the instructions, messages, attachments and tool definitions the protocol will actually send. When a provider reports input token usage, later requests reuse the matching baseline and estimate only new content. Compaction, history rewrites and model changes invalidate the old baseline. PresetAgent reads current configuration using `api.Storage.getContainer("preset")` → `preset.library`. Preset snapshots remain in preset storage.

Asynchronous compaction is enabled by default. At 70% of the context window it starts a checkpoint in the background. From 80%, it can apply a completed checkpoint and reattach intervening messages. While the checkpoint is still running, replies continue until usage reaches 95% by default. Both sync and async compaction branch the current session, continue with its selected model and append a system message requesting a checkpoint. The branch retains as much of the original message prefix as fits and can search notes and archives read-only. Its checkpoint directs subsequent agents to relevant facts and exact DB keys. Prefix cache hits depend on the provider.

After applying a checkpoint, MiniRP estimates usage from the retained content. In the saved model’s settings on Android or desktop WebUI, you can reduce the context window, change the compaction thresholds and toggle asynchronous compaction. Clear or reset the window field to use the model API’s reported size, or the provider’s fallback if the API omits it. Scheduling reserves room for model output.

Conversations in the old Python format are imported automatically. Originals are backed up in `migration/python-v1.json` under the conversation directory. The old `world_state.json` is retained, and the preset’s world progress and cache migrate on import. Python runtime support has left the main branch. The last runnable Python checkpoint is Git commit `24a52c2`.

<a id="topic-13"></a>

### Export and import

- Open Chat settings in the upper-right More options menu to choose a picture or restore the default. Each regular chat and each group chat in an ensemble room has its own picture. The sidebar chat list displays the title and other list information. Pictures remain available in messages and other relevant views.
- In ensemble rooms on Android and desktop WebUI, use bubbles to preview other group chats where you are present. Turn off Copilot to reply directly. On Android, turn on the overlay and allow MiniRP to display over other apps to keep using the same floating controls in the background. You’ll see all group chats where you’re present, or just Copilot when it’s enabled. New message notifications have a separate switch and require notification permission.
- In Professional mode, select ⓘ next to Branch for Reply details or open Conversation details at the top right. Token usage adds up across model requests. Cached input and reasoning are already included in input and output respectively. The context window shows the most recent request’s input, with estimates marked.
- In an ordinary or ensemble Android chat, use More options to export a JSONL transcript. The download button on world, preset and plugin subagent transcript pages also exports. Plugin subagent export uses the selected run. If a reply or tool in the transcript is still running, wait for it or stop it before exporting. On desktop run `/export-transcript 文件名.jsonl` in the current conversation or panel.
- JSONL uses UTF-8. The first line records the transcript type and source. Each following line records one message, reasoning trace, tool call or receipt, card or subagent status. Attachments include only filename and media type. Check transcripts before sharing as they may contain private conversations.
- Long-press a Room in the Android chat list to export it. Ensemble exports include every chat in the Room.
- Long-press a preset in Android’s preset list to export the preset or a save. A preset file includes configuration and its owned plugins. A save also includes Rooms, sessions, attachments, branch snapshots and scoped plugin data.
- In Android or desktop WebUI, open the preset selector and choose Import… at the bottom to select a file type or view instructions. Desktop WebUI can import `.minirp-room` chat archives directly.
- On desktop, select a preset or Room and run `/export-room <文件>`, `/export-preset <文件>` or `/export-save <文件>`. Restore with `/import-preset <文件>` or `/import-save <文件>`.

Import preserves original UUIDs and plugin signatures. Conflicting contents with the same identifier stop the import and leave local data intact. Sharing a save can share private chats and attachments. App provider credentials, plugin signing keys and unpublished drafts are excluded.

<a id="topic-14"></a>

## Plugins

Android and desktop use the same signed `.plugin` package format. Each plugin reuses its own V8 isolate. Manifests declare Actions, Assets, Skills, attachments and settings. Actions deliver events via URLs. Assets are read as WHATWG byte streams. Cross-package access checks visibility and signing certificates. The built-in `base` plugin provides app settings, preset creation guidance, open-source licenses and resource viewing and editing tools. Agents receive attachments and tool resources as Asset URLs. `Assets` is active by default for eligible agents.

[Develop, sign and install](docs/i18n/en/plugins/getting-started.md) · [Full API reference](docs/i18n/en/plugins/README.md) · [Plugin SDK](sdk/javascript/) · [Example plugins](examples/stream-assets/plugin/) · [MIT license](LICENSE)

<a id="topic-15"></a>

## Code and verification

MiniRP’s core uses .NET 10 and C#. Desktop serves the bundled React WebUI through ASP.NET Core. WebUI and Android share translation resources and the OpenUI card renderer. Android uses Kotlin and Jetpack Compose Material 3 Expressive. Both hosts call the same NativeAOT core through a UTF-8 C ABI.

[Project layout](docs/i18n/en/project/README.md) lists HarnessCore, desktop, Android, tests, SDK and build entry points.

The NativeAOT core generates P/Invoke with `LibraryImport`, JSON with a source generator and uses .NET’s built-in SSE parser. The C ABI manages sessions and events with `mc_create`, `mc_dispatch`, `mc_poll`, `mc_release` and `mc_destroy` and transfers raw bytes with `mc_binary_take` and `mc_binary_write`. Hosts that support event wakeups can wait on their reader thread with `mc_wait_for_events` and end that wait with `mc_stop_waiting_for_events` before destroying the core. Hosts that implement the Run-scoped Code Mode VM protocol can register that capability with `mc_enable_code_mode_run_vm`.

```powershell
dotnet run --project tests/MiniRP.Core.Tests
.\apps\android\gradlew.bat -p apps/android :app:connectedDebugAndroidTest
```
