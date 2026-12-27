# macOS (Apple Silicon)

<!-- doc-languages -->
[简体中文](../../../project/macos.md) · [繁體中文](../../zh-TW/project/macos.md) · [English](../../en/project/macos.md) · [日本語](../../ja/project/macos.md) · [한국어](../../ko/project/macos.md) · [Español](../../es/project/macos.md) · [Français](../../fr/project/macos.md) · **Deutsch**
<!-- /doc-languages -->

Der ARM64-Desktop-Build für macOS verwendet einen nativen .NET-Host und den NativeAOT-Kern, gemeinsam mit React WebUI, SQLite-Libraries und ClearScript V8. Das Anwendungsfenster verwendet Cocoa und WebKit. Der lokale Seitenabruf verwendet eine geprüfte Chromium-Laufzeit.

## Aus dem Quellcode erstellen

Bereite auf einem Apple Silicon Mac macOS 15 oder neuer, Xcode Command Line Tools, .NET SDK 10.0.405, Node.js 26 LTS und Python 3.11+ vor. Führe im Stammverzeichnis des Repositorys Folgendes aus.

```sh
sh eng/build-desktop.sh
./artifacts/desktop/osx-arm64/minirp --user-workspace
```

Gib für einen benutzerdefinierten Arbeitsbereich den physischen absoluten Pfad eines vorhandenen Verzeichnisses an. macOS verwendet `/tmp` und `/var` als System-Aliase; die Link-Prüfung der übergeordneten Verzeichnisse des Arbeitsbereichs lehnt diese Pfade ab. Mit folgendem Befehl erstellst du ein isoliertes Verzeichnis. Setze `TMPDIR` für Tests mit temporären Arbeitsbereichen ebenfalls auf den physischen Pfad.

```sh
workspace=$(cd "$(mktemp -d)" && pwd -P)
./artifacts/desktop/osx-arm64/minirp --web --no-open "$workspace"
```

Die Standardausgabe ist `artifacts/desktop/osx-arm64`. Als erstes Argument des Build-Skripts lässt sich ein anderes Verzeichnis angeben. Um bestimmte Daten zu öffnen, übergib `minirp` einen Arbeitsbereichspfad. Mit `--user-workspace` liegt der Arbeitsbereich unter `~/Library/Application Support/MiniRP`. `--web` öffnet den Systembrowser, `--no-open` startet nur den lokalen WebUI-Dienst. Der Dienst läuft im Vordergrund, gibt einen nur lokal erreichbaren Zugangslink aus und gibt den Arbeitsbereich nach Strg+C oder SIGTERM frei. Das Veröffentlichen des NativeAOT-Kerns erfordert das macOS SDK und den Linker.

Verwende zum Erstellen einer `.app` die offizielle macOS-ARM64-Distribution von Node.js 26 LTS und setze `NODE_RUNTIME_DIR` auf ihr entpacktes Verzeichnis.

```sh
MINIRP_NODE_RUNTIME="$NODE_RUNTIME_DIR" sh eng/package-macos.sh
open artifacts/installers/MiniRP.app
```

Das Skript schreibt die lokal ad-hoc signierte `MiniRP.app` standardmäßig nach `artifacts/installers`. Öffne sie im Finder oder verschiebe sie nach Applications. Gib für weitere Builds ein anderes Ausgabeverzeichnis an. Mit `MINIRP_WEB_PREBUILT` lässt sich ein vorhandenes `wwwroot` wiederverwenden. `MINIRP_BUILD_SCRATCH` wählt ein Laufwerk mit genügend Platz für temporäre Daten.

Unter macOS läuft das Cocoa/WebKit-Fenster im Hauptthread des normalen Desktop-Prozesses, der lokale Dienst läuft im selben Prozess. Das Schließen des Fensters oder ⌘Q beendet den Dienst und gibt den Arbeitsbereich frei. Der Zugangslink wird direkt an das native Fenster übergeben. Beim Öffnen der `.app` im Finder ist `~/Library/Application Support/MiniRP` der Standardarbeitsbereich.

Der Standard-Build verwendet den Prozessstart des Systems direkt. Für einen separaten lokalen Darwin-Kompatibilitäts-Build in einer Umgebung, in der `exec` nachweislich `FD_CLOEXEC`-Deskriptoren beibehält, setze ausdrücklich `MINIRP_MACOS_COMPAT_EXEC=1`. Diese Option bündelt und signiert einen kontrollierten Starter für native Werkzeuge des Hosts.

Der Einstiegspunkt des App-Bundles ist `Contents/MacOS/minirp`. Native Bibliotheken liegen in `Contents/Frameworks`, Werkzeuge in `Contents/Helpers` und die verwaltete Laufzeit und WebUI in `Contents/Resources/runtime`. Im Terminal akzeptiert der Einstiegspunkt auch `--web --no-open` und einen Arbeitsbereichspfad. NativeAOT sucht SQLite neben der Hauptanwendung. `Contents/MacOS/libe_sqlite3.dylib` ist daher ein relativer Link zu derselben Bibliothek in `Frameworks`.

## Browser und optionale Werkzeuge

- Das Anwendungsfenster verwendet macOS WebKit. Der lokale Seitenabruf sucht standardmäßig vollständige Installationen von Google Chrome, Microsoft Edge und Chromium zuerst in `/Applications`, dann in `~/Applications`, danach optional gebündeltes Playwright Chromium und den Playwright-Cache. Mit `MINIRP_BROWSER=chrome`, `msedge` oder `chromium` lässt sich die entsprechende Familie bevorzugen. Jeder Kandidat muss die Versionsprüfung (Chromium 135+) und den MCP-Test mit Sandbox bestehen. Die Standard-`.app` enthält keinen Browser eines Drittanbieters. Installiere einen Systembrowser separat, oder setze ausdrücklich `MINIRP_MACOS_BUNDLE_CHROMIUM=1` und überprüfe die ursprünglichen Signaturen sowie das vollständige App-Bundle.
- PDF-Metadaten, die Darstellung von Seiten und Bereichen und die Bild-zu-PDF-Konvertierung verwenden das mit der Anwendung kompilierte native CoreGraphics- und ImageIO-Werkzeug. Eine separate Installation von Poppler oder img2pdf entfällt.
- Linux Workspace nutzt ARM64 QEMU mit TCG, VirtIO 9p mit mapped-xattr und das gemeinsame Alpine-Abbild. Setze `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME` und `MINIRP_LAYERFS_RUNTIME` auf das geprüfte Abbild, QEMU und die signierten LayerFS-Werkzeuge. Siehe [Container](agent-container.md) und [LayerFS](../../../../eng/container/layerfs/README.md).
- Mit Python, Ninja, pkg-config, GLib, Pixman und libslirp kannst du verifizierten QEMU-11.1.4-Quellcode auch mit `sh eng/container/build-qemu.sh macos <Quellverzeichnis> <Buildverzeichnis>` kompilieren. Setze für die lokale Entwicklung `MINIRP_QEMU` auf `<Buildverzeichnis>/macos/qemu-system-aarch64` und führe `node eng/container/verify-macos.mjs "$MINIRP_QEMU"` aus, um QMP, TCG und das Netzwerkgerät zu prüfen. Erfasse und verifiziere für die Weitergabe zusätzlich die verknüpften Abhängigkeiten und deren Lizenzen.
- Für Weitergabe oder App-Bündelung `python3 eng/container/prepare-macos.py "$MINIRP_QEMU" <new-runtime-directory> --licenses <actual-library-license-directory>` ausführen, um unabhängige Kopien zu sammeln, zu verschieben und zu signieren. Nach erfolgreicher QMP-Prüfung `MINIRP_QEMU_RUNTIME` auf die Ausgabe setzen. Beim expliziten Kompatibilitätsbuild kann `--launcher <signed-minirp-exec>` ergänzt werden. Nach App-Layout und Signatur wird QMP erneut geprüft.
- Verwende für einen Darwin-ARM64-Kompatibilitätsbuild bei unvollständiger Signalzustellung an Threads separate Quell- und Buildverzeichnisse für QEMU 11.1.4 und setze beim Aufruf des Buildskripts `MINIRP_QEMU_MACOS_COMPAT=1`. Belasse lokale QEMU-Laufzeiten mit verschachtelten relativen Dylib-Pfaden in ihren externen Verzeichnissen und wähle die ausführbare Datei über `MINIRP_QEMU`. Prüfe vor dem Bündeln die tatsächlichen Ladepfade anhand der nativen Codestruktur der App.
- Der ausdrückliche Kompatibilitätsbuild ist auf den minimalen ARM64-TCG-Systememulator ohne Oberfläche beschränkt. Er nutzt echte POSIX-Signalzustellung und führt `test-coroutine` und `test-darwin-arm64-signals` aus. Auf normalem Apple Silicon bleibt die QEMU-Standardimplementierung aktiv.
- Curl, FFmpeg und FFprobe verwenden die speziellen Asset-I/O-Builds von MiniRP. Bereite die Quellen und Abhängigkeiten in den Versionen der [Container-Build-Anleitung](agent-container.md) vor und führe `eng/curl/build.sh macos`, `eng/ffmpeg/dependencies.sh macos` und `eng/ffmpeg/build.sh macos` auf einem Apple Silicon Mac aus. Die restlichen Argumente entsprechen Linux. Installiere außerdem CMake, Ninja und pkg-config. Die Quellarchive werden mit dem mitgelieferten macOS-tar erzeugt. Lege die Ergebnisse in `artifacts/curl-runtime/macos` und `artifacts/ffmpeg-complete-runtime/macos` ab oder setze `MINIRP_CURL_RUNTIME` und `MINIRP_FFMPEG_RUNTIME`. Verwende für Asset I/O die speziellen Binärdateien. Für die Weitergabe vollständiger Laufzeiten übergib `--macos` an `eng/ffmpeg/package-source.py`, um die entsprechenden Quellen der vier Ziele zusammenzuführen. Für macOS-CMake-Abhängigkeiten mit Unix Makefiles führe `MINIRP_FFMPEG_CMAKE_GENERATOR='Unix Makefiles' sh eng/ffmpeg/dependencies.sh macos <Build-Verzeichnis>` in einem neuen Abhängigkeits-Buildverzeichnis aus. Setze anschließend `MINIRP_FFMPEG_DEPS` auf dessen `installed/arm64-minirp-osx-make`. Der Standardgenerator bleibt verfügbar, Meson-Ports verwenden weiterhin Ninja. Das tatsächlich verwendete Mac-Triplet ist im entsprechenden Quellcode enthalten.
- Verwende ein vorhandenes passendes `ffmpeg-source.zip` mit `python3 eng/ffmpeg/reuse-source.py <Archiv> <Neues-Verzeichnis>`, um FFmpeg, x264 und die Quellarchive der Abhängigkeiten wiederherzustellen und zu prüfen. Setze `VCPKG_DOWNLOADS` auf das wiederhergestellte Verzeichnis `downloads`, um erneute Downloads zu vermeiden.

## Überprüfung

```sh
dotnet run --project tests/MiniRP.Core.Tests
npm ci
node tests/desktop-web-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-backend-process-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-macos-window-smoke.mjs ./artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib
node tests/desktop-macos-app-smoke.mjs ./artifacts/installers/MiniRP.app/Contents/MacOS/minirp
```

Der WebUI-Smoke-Test verwendet einen temporären Arbeitsbereich und ein lokales Modell-Fixture. Mit `MINIRP_TEST_BROWSER=chrome` lässt sich installiertes Chrome auswählen. Überprüfe die ersten Aufrufe der nativen Bibliotheken und Werkzeuge auf dem Ziel-Mac, einschließlich SQLite, V8, Browser-Abruf, Anhängen, Curl, FFmpeg und Linux-Arbeitscontainer mit vorhandenen und fehlenden Abhängigkeiten.

Prüfe den ersten Browseraufruf mit `node eng/media/macos/verify-browser.mjs <Laufzeitverzeichnis mit node_modules> <absoluter Browserprogrammpfad>`. Der Test verwendet ein isoliertes Profil und kontrolliert MCP-Navigation, Auswertung und Schließen auf `about:blank` mit Sandbox. Mit `dotnet run --project tests/MiniRP.Core.Tests -- --filter FullyQualifiedName~BrowserTests.PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary` prüfst du die tatsächliche Systembrowser-Erkennung und vollständige Erfassung einer langen lokalen Seite.
