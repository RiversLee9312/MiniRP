# Third-party components

The About page provides offline license texts for bundled libraries, fonts, native runtimes and resolved packages. The shared catalog in `src/MiniRP.Core/BasePlugin/licenses.zip` maps project names to the hashes of their license texts in `index.json`. The Alpine Linux entry lists the packages and license identifiers in the distributed guest image.

Agora was consulted for provider configuration behavior, without copying its GPL implementation. opencode was consulted for provider boundaries and terminal interaction patterns. The launcher foreground was generated with GPT-image; its source asset and prompt are retained under `assets/branding`.

## .NET

.NET runtime and libraries, Microsoft: [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT).

## Terminal.Gui · Terminal.Gui.Editor

Terminal.Gui and Terminal.Gui.Editor: [MIT](https://github.com/tui-cs/Terminal.Gui/blob/v2.5.0/LICENSE), [Editor and its upstream notices](https://github.com/tui-cs/Editor/tree/main/third_party).

## MCP C# SDK

MCP C# SDK: [Apache-2.0](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/LICENSE).

## Playwright · Playwright MCP

Playwright MCP and Playwright: [Apache-2.0](https://github.com/microsoft/playwright-mcp/blob/main/LICENSE).

## SharpZipLib

SharpZipLib 1.4.2: [MIT](https://github.com/icsharpcode/SharpZipLib/blob/v1.4.2/LICENSE.txt). The desktop runtime installer uses its BZip2 decoder and bundles the notice.

## SQLite · SQLitePCLRaw

SQLite native library: [public domain](https://www.sqlite.org/copyright.html); packaged via SQLitePCLRaw.lib.e_sqlite3.

## AndroidX · Jetpack Compose · Material 3

AndroidX, Jetpack Compose and Material 3: [Apache-2.0](https://source.android.com/docs/setup/about/licenses).

## react-native-blur

The Android wallpaper material adapts [react-native-blur](https://github.com/nguyenduy1412/react-native-blur/tree/78600442bfac8de63420615cc13fecaf609b1cb0) under MIT. The Android app bundles the notice.

## MaterialKolor

MaterialKolor 5.0.1: [MIT](https://github.com/jordond/MaterialKolor/blob/5.0.1/LICENSE), bundled in the Android app with its license. The color engine ports [Material Color Utilities](https://github.com/material-foundation/material-color-utilities/blob/main/LICENSE) under Apache-2.0.

## ClearScript

ClearScript: [MIT](https://github.com/ClearFoundry/ClearScript/blob/master/License.txt).

## Javet

Javet: [Apache-2.0](https://github.com/caoccao/Javet/blob/main/LICENSE).

## Node.js

Node.js: [MIT and bundled dependency notices](https://github.com/nodejs/node/blob/main/LICENSE). The desktop distribution bundles Node.js and its license.

## V8

V8: [BSD-3-Clause](https://github.com/v8/v8/blob/main/LICENSE).

## Web Streams polyfill

Web Streams polyfill 4.3.0: [MIT](https://github.com/MattiasBuelens/web-streams-polyfill/blob/master/LICENSE). The published JavaScript and license are bundled in the shared runtime.

## Bouncy Castle

Bouncy Castle C# 2.7.0 and Java 1.87: [license](https://www.bouncycastle.org/licence/). The C# SDK signs detached CMS packages, with verification on desktop and the Android platform host.

## OkHttp

OkHttp: [Apache-2.0](https://github.com/square/okhttp/blob/master/LICENSE.txt).

## Multiplatform Markdown Renderer

Multiplatform Markdown Renderer: [Apache-2.0](https://github.com/mikepenz/multiplatform-markdown-renderer/blob/develop/LICENSE).

## Compose LaTeX

Android chat formulas use the [Compose LaTeX renderer and KaTeX fonts](https://github.com/huarangmeng/latex) under MIT. The Android app bundles both notices.

## Prism

WebUI code highlighting uses [Prism](https://github.com/PrismJS/prism/tree/v1.30.0) under MIT. The WebUI bundles its license.

## KaTeX · rehype-katex · remark-math-extended

WebUI chat formulas use [KaTeX](https://katex.org/), [rehype-katex](https://github.com/remarkjs/remark-math/tree/main/packages/rehype-katex), and [remark-math-extended](https://github.com/duz52/remark-math-extended) under MIT. Their notices are bundled with the WebUI.

## react-zoom-pan-pinch · PDF.js

WebUI attachment previews use [react-zoom-pan-pinch](https://github.com/BetterTyped/react-zoom-pan-pinch) under MIT and [PDF.js](https://mozilla.github.io/pdf.js/) under Apache-2.0. The WebUI bundles their licenses and the included PDF character map and font notices.

## Telephoto · Coil · AndroidX Media3

Android attachment previews use [Telephoto](https://saket.github.io/telephoto/), [Coil](https://coil-kt.github.io/coil/), and [AndroidX Media3](https://developer.android.com/media/media3), under Apache-2.0.

## OpenUI · Intelligent UI

OpenUI and Intelligent UI components: [MIT](https://github.com/thesysdev/openui/blob/main/LICENSE). Bundled for Android and desktop WebUI interactive replies.

## React · MapLibre GL JS

React: [MIT](https://github.com/facebook/react/blob/main/LICENSE). MapLibre GL JS: [BSD-3-Clause](https://github.com/maplibre/maplibre-gl-js/blob/main/LICENSE.txt). The interactive map shows map provider attribution.

## Material Color Utilities · react-markdown · remark-gfm · html-to-image

Desktop WebUI: [Material Color Utilities (Apache-2.0)](https://github.com/material-foundation/material-color-utilities/blob/main/LICENSE), [react-markdown (MIT)](https://github.com/remarkjs/react-markdown/blob/main/license), [remark-gfm (MIT)](https://github.com/remarkjs/remark-gfm/blob/main/license), and [html-to-image (MIT)](https://github.com/bubkoo/html-to-image/blob/master/LICENSE).

## jsonc-parser

Desktop tool traces use [Microsoft jsonc-parser](https://github.com/microsoft/node-jsonc-parser) under the MIT license. Its notice is included in the WebUI `licenses` directory.

## Material Symbols Rounded

Material Symbols Rounded: Google Fonts official subset. Source and SHA-256 are in `assets/branding/material-symbols-source.json`; the Apache-2.0 license is bundled with the app.

## Google Sans Flex

Desktop WebUI typography uses the Google Fonts subsets of [Google Sans Flex](https://github.com/googlefonts/googlesans-flex), licensed under SIL Open Font License 1.1. The WebUI bundles the Google Sans Flex and Material Symbols Rounded notices in its `licenses` directory.

## Turndown

Turndown 7.2.2: [MIT](https://github.com/mixmark-io/turndown/blob/v7.2.2/LICENSE). The original JavaScript and license are included under Android assets and the desktop browser assets.

## Scout.Text.Regex

Scout.Text.Regex 0.8.0: [MIT](https://github.com/willibrandon/scout/blob/main/LICENSE). Managed port of the ripgrep search engine.

## ReverseMarkdown · AngleSharp

ReverseMarkdown 6.3.0 and AngleSharp 1.5.2: [ReverseMarkdown license](https://github.com/mysticmind/reversemarkdown-net/blob/6.3.0/LICENSE), [AngleSharp license](https://github.com/AngleSharp/AngleSharp/blob/devel/LICENSE).

## QEMU · Alpine Linux

QEMU: [GPL terms](https://www.qemu.org/docs/master/about/license.html). Android uses [QEMU 11.1.3 source](https://download.qemu.org/qemu-11.1.3.tar.xz), [Termux's Android patches](https://github.com/termux/termux-packages/tree/a477f5ef93d52a6e2f6665aaedfdb16c66251c56/packages/qemu-system-x86-64-headless), and the Bionic patch and device configuration under `eng/container`. Windows uses the [August 26, 2025 Windows distribution](https://qemu.weilnetz.de/w64/2025/) based on [QEMU revision 5fa1466eb8](https://gitlab.com/qemu-project/qemu/-/tree/5fa1466eb8). The guest uses [Alpine Linux packages](https://pkgs.alpinelinux.org/packages?branch=v3.24&arch=x86_64) and their respective licenses.

## curl · Mbed TLS · libssh2 · nghttp2 · zlib · OpenLDAP

The native curl runtime bundles [curl](https://curl.se/docs/copyright.html), [Mbed TLS](https://github.com/Mbed-TLS/mbedtls/blob/v3.6.7/LICENSE), [libssh2](https://libssh2.org/license.html), [nghttp2](https://github.com/nghttp2/nghttp2/blob/v1.71.0/COPYING), and [zlib](https://zlib.net/zlib_license.html). The Android build also uses [OpenLDAP](https://www.openldap.org/software/release/license.html). The build scripts and file-access adaptations are in `eng/curl`.

## FFmpeg · x264

The separate `ffmpeg` and `ffprobe` executables use [FFmpeg 8.1.3](https://ffmpeg.org/releases/ffmpeg-8.1.3.tar.xz) with [x264](https://www.videolan.org/developers/x264.html) (revision `31e19f92f00c7003fa115047ce50978bc98c3a0d`). The combined FFmpeg runtime is built with GPL version 3 support and distributed under the [GPL version 3 or later](https://ffmpeg.org/legal.html). Runtime packages include `ffmpeg-license.txt` and `ffmpeg-source.tar.xz`, containing upstream sources, Asset I/O adaptations, filter dependency sources and build recipes. The runtime license file includes the dependency notices for FreeType, HarfBuzz, FriBidi, libass, quirc, libqrencode, Rubber Band, whisper.cpp, ggml, Tesseract, Leptonica and their linked dependencies. FFmpeg contains work by the Independent JPEG Group.

## musl

The Alpine image rebuilds [musl 1.2.6-r3](https://github.com/alpinelinux/aports/tree/8f79d39391b46d6dbf1800fb68b8212a21d5ee2e/main/musl) with an 8 MiB default pthread stack. `eng/container/build-musl.sh` records the source verification and build steps.
