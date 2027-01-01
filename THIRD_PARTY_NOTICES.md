# Third-party components

The About page provides offline license texts for bundled libraries, fonts, native runtimes and resolved packages. The shared catalog in `src/MiniRP.Core/BasePlugin/licenses.zip` maps project names to the hashes of their license texts in `index.json`. The Alpine Linux entry lists the packages and license identifiers in the distributed guest image.

Agora was consulted for provider configuration behavior, without copying its GPL implementation. opencode was consulted for provider boundaries. The launcher foreground was generated with GPT-image; its source asset and prompt are retained under `assets/branding`.

## .NET

.NET runtime and libraries, Microsoft: [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT).

The plugin SDK uses System.Security.Cryptography.Pkcs 10.0.16 for its macOS ARM64 PKCS#12 certificate packaging. The package is covered by the [.NET MIT license](https://github.com/dotnet/runtime/blob/v10.0.16/LICENSE.TXT).

## MCP C# SDK

MCP C# SDK: [Apache-2.0](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/LICENSE).

## Playwright · Playwright MCP

Playwright MCP and Playwright: [Apache-2.0](https://github.com/microsoft/playwright-mcp/blob/main/LICENSE). The About catalog also includes the third-party notices and bundled component licenses from the distributed `playwright` and `playwright-core` packages.

## SharpZipLib

SharpZipLib 1.4.2: [MIT](https://github.com/icsharpcode/SharpZipLib/blob/v1.4.2/LICENSE.txt). The desktop runtime installer uses its BZip2 decoder and bundles the notice.

## SQLite · SQLitePCLRaw

SQLite native library: [public domain](https://www.sqlite.org/copyright.html); packaged via SQLitePCLRaw.lib.e_sqlite3.

## AndroidX · Jetpack Compose · Material 3

AndroidX, Jetpack Compose and Material 3: [Apache-2.0](https://source.android.com/docs/setup/about/licenses).

The WebUI loading indicator uses morph geometry derived from AndroidX Material 3 1.5.0 and graphics-shapes 1.1.0. Both are part of the AndroidX project and licensed under Apache-2.0.

The Android runtime includes [Kotlin 2.1.21](https://github.com/JetBrains/kotlin/tree/v2.1.21/license) and [2.5.0](https://github.com/JetBrains/kotlin/tree/v2.5.0/license), [kotlinx.coroutines 1.11.0](https://github.com/Kotlin/kotlinx.coroutines/blob/1.11.0/LICENSE.txt), [atomicfu 0.28.0](https://github.com/Kotlin/kotlinx.atomicfu/blob/0.28.0/LICENSE.txt), [kotlinx.collections.immutable 0.5.2](https://github.com/Kotlin/kotlinx.collections.immutable/blob/v0.5.2/LICENSE.txt), [kotlinx.serialization 1.7.3](https://github.com/Kotlin/kotlinx.serialization/blob/v1.7.3/LICENSE.txt), [Compose Multiplatform 1.12.2](https://github.com/JetBrains/compose-multiplatform/blob/v1.12.2/LICENSE.txt), [Guava 33.3.1-android](https://github.com/google/guava/blob/v33.3.1/LICENSE) and [Okio 3.18.1](https://github.com/lysine-dev/okio/blob/parent-3.18.1/LICENSE.txt) under Apache-2.0. The DataStore external protobuf component declares BSD-3-Clause. Transitive runtime licenses, including [Colormath 3.6.1](https://github.com/ajalt/colormath/blob/3.6.1/LICENSE) and Checker Qual under MIT, are listed individually in the bundled About license catalog.

The catalog also includes [Accompanist 0.37.3](https://github.com/google/accompanist/blob/v0.37.3/LICENSE), [Error Prone 2.28.0](https://github.com/google/error-prone/blob/v2.28.0/COPYING), [J2ObjC annotations 3.0.0](https://github.com/google/j2objc/blob/3.0.0/LICENSE), [Poko 0.23.1](https://github.com/drewhamilton/Poko/blob/0.23.1/LICENSE), [JetBrains annotations 23.0.0](https://github.com/JetBrains/java-annotations/blob/23.0.0/LICENSE.txt), [JetBrains Markdown 0.7.17](https://github.com/JetBrains/markdown/blob/86f41cbfad65de76f9b98d5abfdc7baa2ed21fef/LICENSE) and [JSpecify 1.0.0](https://github.com/jspecify/jspecify/blob/v1.0.0/LICENSE). The standalone Guava failureaccess 1.0.2 artifact and the empty listenablefuture compatibility artifact declare Apache-2.0.

FindBugs JSR-305 3.0.2 declares Apache-2.0 and incorporates the Java Concurrency in Practice annotations GuardedBy, Immutable, NotThreadSafe and ThreadSafe. Those annotations are copyright (c) 2005 Brian Goetz and licensed under [Creative Commons Attribution 2.5 Generic](https://creativecommons.org/licenses/by/2.5/legalcode). The About page includes both license texts and attribution.

## react-native-blur

The Android wallpaper material adapts [react-native-blur](https://github.com/nguyenduy1412/react-native-blur/tree/78600442bfac8de63420615cc13fecaf609b1cb0) under MIT. The Android app bundles the notice.

## MaterialKolor

MaterialKolor 5.0.1: [MIT](https://github.com/jordond/MaterialKolor/blob/5.0.1/LICENSE). Its port of Material Color Utilities includes an [Apache-2.0 license](https://github.com/jordond/MaterialKolor/blob/5.0.1/material-color-utilities/src/commonMain/kotlin/com/materialkolor/LICENSE) with the Google copyright notice. The Android app bundles both license texts.

## ClearScript

ClearScript: [MIT](https://github.com/ClearFoundry/ClearScript/blob/master/License.txt).

## Javet

Javet: [Apache-2.0](https://github.com/caoccao/Javet/blob/main/LICENSE).

## Node.js

Node.js 26 LTS: [MIT and bundled dependency notices](https://github.com/nodejs/node/blob/v26.15.0/LICENSE). The desktop distribution bundles Node.js and its license.

## V8

V8: [BSD-3-Clause](https://github.com/v8/v8/blob/main/LICENSE).

## Web Streams polyfill

Web Streams polyfill 4.3.0: [MIT](https://github.com/MattiasBuelens/web-streams-polyfill/blob/master/LICENSE). The published JavaScript and license are bundled in the shared runtime.

## Bouncy Castle

Bouncy Castle C# 2.7.0 and Java 1.87: [license](https://www.bouncycastle.org/licence/). The C# SDK signs detached CMS packages, with verification on desktop and the Android platform host.

## OkHttp

OkHttp 5.5.1: [Apache-2.0](https://github.com/lysine-dev/okhttp/blob/parent-5.5.1/LICENSE.txt).

## Multiplatform Markdown Renderer

Multiplatform Markdown Renderer 0.46.0: [Apache-2.0 and included MIT notice](https://github.com/mikepenz/multiplatform-markdown-renderer/blob/v0.46.0/LICENSE).

## Compose LaTeX

Android chat formulas use [Compose LaTeX 1.8.1](https://github.com/huarangmeng/latex/blob/release-1.8.1/LICENSE) and [KaTeX 0.16.11 fonts](https://github.com/KaTeX/KaTeX/tree/v0.16.11/src/fonts) under MIT. The Android app bundles the renderer license, the applicable [font notices](https://github.com/huarangmeng/latex/blob/release-1.8.1/THIRD_PARTY_NOTICES.md) and the KaTeX and font source project license texts.

## Prism

WebUI code highlighting uses [Prism](https://github.com/PrismJS/prism/tree/v1.30.0) under MIT. The WebUI bundles its license.

## KaTeX · rehype-katex · remark-math-extended

WebUI chat formulas use [KaTeX](https://katex.org/), [rehype-katex](https://github.com/remarkjs/remark-math/tree/main/packages/rehype-katex), and [remark-math-extended](https://github.com/duz52/remark-math-extended) under MIT. OpenUI also uses [remark-math](https://github.com/remarkjs/remark-math/tree/6.0.0). The exact upstream MIT texts for these packages are included in the About catalog, along with the WebUI notices.

## react-zoom-pan-pinch · PDF.js

WebUI attachment previews use [react-zoom-pan-pinch](https://github.com/BetterTyped/react-zoom-pan-pinch) under MIT and [PDF.js](https://mozilla.github.io/pdf.js/) under Apache-2.0. The WebUI bundles their licenses and the included PDF character map and font notices.

## Telephoto · Coil · AndroidX Media3

Android attachment previews use [Telephoto 0.19.0](https://github.com/saket/telephoto/blob/0.19.0/license.txt), [Coil 3.2.0](https://github.com/coil-kt/coil/blob/3.2.0/LICENSE.txt) and [AndroidX Media3 1.11.1](https://github.com/androidx/media/blob/1.11.1/LICENSE), under Apache-2.0.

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

The Android external-open action also uses the [Material Symbols Rounded open_in_new icon](https://fonts.gstatic.com/s/i/short-term/release/materialsymbolsrounded/open_in_new/default/24px.svg) under the same license.

## Google Sans Flex

Desktop WebUI typography uses the Google Fonts subsets of [Google Sans Flex](https://github.com/googlefonts/googlesans-flex), licensed under SIL Open Font License 1.1. The WebUI bundles the Google Sans Flex and Material Symbols Rounded notices in its `licenses` directory.

## Noto Serif Tibetan

Desktop WebUI bundles the Tibetan subset of [Noto Serif Tibetan](https://github.com/notofonts/tibetan) from Google Fonts under the SIL Open Font License 1.1. The notice is distributed as `licenses/Noto-Serif-Tibetan.txt`.

## Turndown

Turndown 7.2.2: [MIT](https://github.com/mixmark-io/turndown/blob/v7.2.2/LICENSE). The original JavaScript and license are included under Android assets and the desktop browser assets.

## Defuddle

Desktop local page capture uses the unmodified browser bundle from [Defuddle 0.19.13](https://github.com/kepano/defuddle) under [MIT](https://github.com/kepano/defuddle/blob/main/LICENSE). The pinned `defuddle.full.js` (SHA-256 `efcd7f6cd3e8f8a7ffd3760e2f60def4f08435bde83c11d44bc2e59c024c26d9`) is taken from the official npm package (`sha512-BMrCxWUmHge6o8ZBKRDTFxXNSfGDiWiV2rzJLh9vVMJnDExzCvLzaSrSH1mwa/sZZtCBa3Z+jccCXNblj3qnCg==`). It bundles Turndown 7.2.5, Temml 0.13.3, mathml-to-latex 1.8.0 and @xmldom/xmldom 0.9.12 under MIT. The original Defuddle and bundled component license texts are included in the desktop browser assets and in the About license catalog.

## UTF.Unknown

UTF.Unknown 2.8.0 detects character encodings in text assets. [MPL 1.1 license](https://github.com/CharsetDetector/UTF-unknown/blob/4654fbf0cdb47705e74a2c74bae20d486eb23fa8/license/MPL-1.1.txt) · [Unmodified source](https://github.com/CharsetDetector/UTF-unknown/tree/4654fbf0cdb47705e74a2c74bae20d486eb23fa8).

## ReverseMarkdown · AngleSharp

ReverseMarkdown 6.3.1 and AngleSharp 1.5.2: [ReverseMarkdown license](https://github.com/mysticmind/reversemarkdown-net/blob/e55a603c6d93dd3eb2bb4824a08a3b5313d1652a/LICENSE), [AngleSharp license](https://github.com/AngleSharp/AngleSharp/blob/devel/LICENSE).

## QEMU · Alpine Linux

QEMU: [GPL terms](https://www.qemu.org/docs/master/about/license.html). The headless Windows x64, Linux x64 and macOS ARM64 runtimes use the [QEMU 11.1.4 source](https://download.qemu.org/qemu-11.1.4.tar.xz) with the ARM64 device configuration under `eng/container`. The optional Darwin ARM64 compatibility build uses the source patches under `eng/container/qemu-macos-arm64-stack.patch` and `eng/container/qemu-macos-arm64-signals.patch`. The desktop guest and Android PRoot userland use [Alpine 3.25 aarch64 packages](https://pkgs.alpinelinux.org/packages?branch=v3.25&arch=aarch64) and their respective licenses.

Desktop QEMU uses the same Alpine ARM64 guest image and ARM virt/TCG configuration. The runtime exposes a persistent, individually selected working directory through virtio-9p. The Windows implementation incorporates the GPL Windows 9p patches from [QCW revision 83ee417adfe182ba374c1aab30f19fd62bf5d73b](https://github.com/arixmkii/qcw/tree/83ee417adfe182ba374c1aab30f19fd62bf5d73b). The QEMU release source attachments include the upstream sources, device configuration, platform patches, corresponding library sources and build and packaging scripts. The runtime uses GLib, PCRE2, libslirp and the QEMU-pinned libfdt source (DTC revision `b6910bec11614980a21e46fbccc35934b671bd81`). Windows also uses gettext, libiconv, zlib and winpthreads. The local macOS QEMU compatibility runtime uses GLib 2.90.2, libslirp 4.9.8, gettext 1.0 and PCRE2 10.49. Linux can link the distribution’s system libraries. See the QEMU entries in the in-app license catalog for the full texts.

The `container-source-all.zip` attachment covers the shared Alpine ARM64 userland and desktop guest, including the desktop guest kernel, BusyBox, GNU tar, ACL libraries, the 9p timestamp patch and module build recipe, the musl rebuild and the Alpine packaging recipes. The application license catalog lists the corresponding versions, including the Alpine 7.3.9-r0 Linux kernel for desktop QEMU and musl 1.2.6-r7.

## LayerFS

MiniRP's native workspace storage adapter uses [LayerFS 2.0.0](https://github.com/Ephemeral-AI-Lab/layerfs/tree/1a8d46c24de70d217fa95e510c85beb2575ecfc6) under the MIT license. The adapter uses LayerFS's canonical content, storage, history and SQLite persistence crates and includes local-platform support for the embedded Store. `eng/container/layerfs` contains the source pin, lock file, compatibility changes and build recipe. The packaged license bundle contains the actual Rust dependencies' license texts, including the Rust standard library, bundled SQLite, BLAKE3 and the zstd codec. The Android native binary also contains the OpenSSL dependency used by LayerFS's PostgreSQL client code, built statically under Apache-2.0. MiniRP opens the local SQLite Store for workspace storage.

## Android PRoot, talloc, Android shmem, e2fsprogs

The Android PRoot runtime uses the [Termux PRoot 5.1.107.105 fork](https://github.com/termux/proot/tree/v5.1.107.105), talloc 2.6.0 (LGPLv3) and libandroid-shmem 0.7 (BSD license). It packages the Alpine userland extracted from the shared image. The source attachment `proot-source-android.zip` contains the corresponding upstream sources, Android build recipes, patches and MiniRP runtime adapters under `eng/container/proot`. The APK and in-app license catalog include the applicable licenses and attribution texts. The [e2fsprogs 1.47.4](https://github.com/tytso/e2fsprogs/tree/v1.47.4) library and offline migration tools read legacy ext4 snapshots on the desktop and Android. Their source and separate NOTICE remain available with the migration component under `eng/container/layerfs/legacy`.

## curl · Mbed TLS · libssh2 · nghttp2 · zlib · OpenLDAP

The native curl runtime bundles [curl](https://curl.se/docs/copyright.html), [Mbed TLS](https://github.com/Mbed-TLS/mbedtls/blob/v3.6.8/LICENSE), [libssh2](https://libssh2.org/license.html), [nghttp2](https://github.com/nghttp2/nghttp2/blob/v1.71.0/COPYING), and [zlib](https://zlib.net/zlib_license.html). The Android build also uses [OpenLDAP](https://www.openldap.org/software/release/license.html). The build scripts and file-access adaptations are in `eng/curl`.

## Code Mode

Agent programs run in [PsychoScript](https://github.com/anomalyco/psychoscript) 0.20.0. The interpreter bundle uses acorn, core-js, headers-polyfill, abort-controller, event-target-shim, @exodus/bytes and character ranges from regenerate-unicode-properties. All are MIT licensed. The About page includes their license texts.

## Plugin compilation

Plugin builds use Sucrase 3.35.1, acorn and @babel/parser under MIT. The compiler includes lines-and-columns and the @jridgewell gen-mapping, resolve-uri, sourcemap-codec and trace-mapping libraries under MIT, and ts-interface-checker under Apache-2.0. The About page includes their license texts.

## FFmpeg · x264

The separate `ffmpeg` and `ffprobe` executables use [FFmpeg 8.1.4](https://ffmpeg.org/releases/ffmpeg-8.1.4.tar.xz) with [x264](https://www.videolan.org/developers/x264.html) (revision `31e19f92f00c7003fa115047ce50978bc98c3a0d`). The combined FFmpeg runtime is built with GPL version 3 support and distributed under the [GPL version 3 or later](https://ffmpeg.org/legal.html). The runtime license file `ffmpeg-license.txt` includes the notices for libwebp, zlib, FreeType, HarfBuzz, FriBidi, libass, quirc, libqrencode, Rubber Band, whisper.cpp, ggml, Tesseract, Leptonica and their linked dependencies. FFmpeg contains work by the Independent JPEG Group.

Open **About** or select the matching version on [GitHub Releases](https://github.com/RiversLee9312/MiniRP/releases) to download the corresponding source free of charge. The `ffmpeg-source.zip` attachment shared by all three platforms contains upstream sources, Asset I/O adaptations, filter dependency sources and build recipes. See `ffmpeg-source.sha256` next to the runtime license for the exact filename and SHA-256 digest. Earlier packages carry `ffmpeg-source.tar.xz` alongside the license.

## musl

The Alpine image rebuilds [musl 1.2.6-r7](https://github.com/alpinelinux/aports/tree/68e3a21a1aa6cc7d2b493f6dcf2e3489d85bccac/main/musl) with an 8 MiB default pthread stack. `eng/container/build-musl.sh` records the source verification and build steps. The x64 cross-build links an AArch64 compiler runtime from [Ubuntu gcc-13-cross 14ubuntu4.5](https://launchpad.net/ubuntu/+source/gcc-13-cross/14ubuntu4.5) under GPL-3.0-or-later with the GCC Runtime Library Exception 3.1.
