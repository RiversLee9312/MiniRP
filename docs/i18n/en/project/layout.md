<a id="topic-1"></a>

# Repository layout

<!-- doc-languages -->
[简体中文](../../../project/layout.md) · [繁體中文](../../zh-TW/project/layout.md) · **English** · [日本語](../../ja/project/layout.md) · [한국어](../../ko/project/layout.md) · [Español](../../es/project/layout.md) · [Français](../../fr/project/layout.md) · [Deutsch](../../de/project/layout.md)
<!-- /doc-languages -->

| Directory | Contents |
| --- | --- |
| `src/MiniRP.Core` | C# NativeAOT HarnessCore. Agents, model protocols, versioned sessions, SQLite memory, manifest validation, Actions, Assets and event queues. |
| `src/MiniRP.Protocol` | Shared protocol and JSON representations. |
| `src/MiniRP.Desktop` | Desktop host for the bundled ASP.NET Core WebUI and platform adapters. ClearScript hosts V8. The platform handles HTTP, browsing, files and tool processes. |
| `apps/desktop-web` | React desktop UI. Shares workspace commands and streaming events. Reads Android language and icon resources at build time. |
| `apps/android` | Android Studio project. Kotlin, Compose, Paging 3, JNI, Javet V8, OkHttp, system pickers and WebView. |
| `tests/MiniRP.Core.Tests` | HarnessCore, model protocol and end-to-end plugin tests. |
| `apps/android/app/src/androidTest` | Compose UI, Paging and JNI integration tests. |
| `sdk/javascript` | TypeScript declarations, URL helpers and manifest schema for plugin authors. |
| `sdk/MiniRP.Plugin.Tool` | Certificate generation, packaging, signing and signature verification. |
| `examples/stream-assets` | Runnable plugin example ready to sign. |
| `eng` | NativeAOT, desktop and Android build entry points. |
| `assets/branding` | Brand images and icon source records. |

Maintain type declarations in `sdk/javascript/declarations/` and assign each type to a Skill in `skill-types.mjs`. After changing a built-in contract, run `npm run generate --prefix sdk/javascript` from the repository root to update `index.d.ts`, the per-Skill records in `skill-types.json` and the C# projections. Run `npm run check --prefix sdk/javascript` and the Core regression tests to verify the contracts.

Agents share HarnessCore’s session and tool runtime. The UI exchanges JSON commands and events over the C ABI. Large resources use a separate raw-byte channel. The core parses plugin declarations. Android and desktop supply V8 and platform I/O.

On Android a ViewModel owns UI state, observed by Compose with lifecycle awareness. Stable message and Markdown block keys anchor the chat list. Paging 3 loads the drawer from SQLite in batches. Navigation Compose uses typed routes. AndroidX and Material 3 handle back gestures.

[.gitignore](../../../../.gitignore) excludes local workspace data, attachments, plugin packages, certificates and build outputs. SDK and example sources, dependency lockfiles and build configuration are versioned.

See [workspace migration](workspace-identifiers.md) for room files, legacy JSON conversion and backups. [Runtime paths](runtime.md) describes how Android and WebUI load earlier messages automatically.
