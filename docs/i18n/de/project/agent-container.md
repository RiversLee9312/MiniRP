<a id="topic-1"></a>

# Container für Agenten

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · **Deutsch**
<!-- /doc-languages -->

Android, Windows und Linux verwenden dasselbe x86-64-Alpine-Abbild und je eine plattformspezifische QEMU-Version ohne Oberfläche. ChatAgent, PresetAgent und PluginAgent können `Workspace` aktivieren. PresetAgent und sein PluginAgent teilen sich den Arbeitsbereich des Presets und freigegebene Assets. Plugins mit `workspace.execute` erhalten die ContainerURL des aktuellen Linux-Containers über `api.Storage.getContainer("workspace")`. FFmpeg und cURL auf dem Host laufen ohne VM und sind oft schneller. FFmpeg kann dort auch Hardwarebeschleunigung nutzen.

- `api.Workspace.shell({command, seconds?, memoryMiB?, async?})` führt Bash in `/workspace` aus und liefert Exitcode und zusammengeführte Ausgabe. Ein synchroner Aufruf liefert bis zu 1 MiB UTF-8-Text an Code Mode. Beim Kürzen enthält das Ergebnis `outputTruncated` und `outputBytes`. Ein asynchroner Shell-Aufruf liefert `dbKey` und `assetUrl`. Lies in derselben Sitzung das Feld `shellJobs` des Workspace-Service-Stubs. Sammle Zustände mit `stateFlow` oder lies den aktuellen Stand mit `current()`. Wähle den Auftrag nach `dbKey` aus. Der Auftrag läuft nach dem Schließen des Kollektors weiter.
- Abonniere `await api.Hooks.watch(workspace.shellJobs)`, um Shell-Ergebnisse über mehrere Gesprächsrunden hinweg zu erhalten. Die Inbox-Nachricht enthält den `dbKey` des Auftrags.
  Nach Abschluss steht das Ergebnis unter derselben URL. `api.Hooks.watch({key})` abonniert Aktualisierungen vor dem nächsten Modellaufruf, `api.Library.openDB(await api.Storage.getLibrary("memory"))` liest `running`, `failed` oder `success`. Ein Exitcode ungleich null, ein Timeout, das Erreichen von 128 MiB Ausgabe oder ein Abbruch setzen `failed`. Die bisherige Ausgabe bleibt lesbar.

Bei `shell`, `Curl`, `FFmpeg` und `FFprobe` gibt `seconds` optional ein Zeitlimit an. Ohne Angabe läuft der Befehl bis zum Abschluss oder Abbruch.
- Das Abbild enthält Alpines `apk`, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` und GNU diffutils. Alle drei Plattformen bieten dasselbe User-Mode-Netzwerk und dieselben Werkzeugparameter.
- Zwischen Sitzungsdateien und dem Linux-Arbeitsbereich kopieren (`assets`, `container`).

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
- `Curl` lässt sich separat aktivieren und über `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})` aufrufen. `args` enthält die ursprünglichen curl-Argumente ohne Programmnamen. Dateien als Asset-URLs angeben und in `readAssets` oder `writeAssets` deklarieren. Explizite Ziele wie `-o` werden nur bei Erfolg übernommen. `stdinAsset` kann stdin liefern. Stdout wird als Asset gespeichert; `assetUrl` wählt eine vorhandene beschreibbare Datei. Pro Asset gelten 128 MiB. Der Host enthält ein separat gebautes curl und muss nicht auf die Room-VM warten.

<a id="topic-2"></a>

## Medien-Skills des Hosts

`FFmpeg` und `FFprobe` werden separat aktiviert. Die Asset-Autorisierung entspricht `Curl`. `args` enthält native Argumente ohne Programmnamen. Eingaben in `readAssets`, beschreibbare Ausgaben in `writeAssets` deklarieren. Stdin mit `stdinAsset` und `pipe:0` zuführen. In `pipe:1` geschriebenes stdout liefert seine `assetUrl`. Ausgabedateien werden nur nach Erfolg übernommen.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url], readAssets: [url]})
```

Stellt der Host FFmpeg bereit, können ChatAgent, EnvAgent, PresetAgent, SearchAgent, BrowserAgent, PluginAgent und von Plugins erzeugte TemporaryAgents beide Skills aktivieren. Ein TemporaryAgent kann über stdout ein temporäres Asset in seiner Sitzung erzeugen.

Die Eingabe `image2` liest `minirp:frame-%d` ab Index null in der Reihenfolge von `readAssets`. Für ein einzelnes JPEG die Ausgabe von `image2` an ein deklariertes beschreibbares Asset leiten. `lavfi` erzeugt Testbilder und -töne.

Externe Filterressourcen ebenfalls als Assets bereitstellen. Whisper erwartet in `model` ein whisper.cpp-Modell, `arnndn` in `model` ein Rauschminderungsmodell und OCR in `datapath` eine zu `language` passende traineddata-Datei. `fontfile` von `drawtext` und `fontsdir` der Untertitelfilter nehmen Schriftdatei-Assets entgegen.

- Für Medieninformationen `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]` übergeben. `ffprobe` liefert ein kurzes Textergebnis und ein stdout-Asset.
- Zum Transkodieren ein beschreibbares Asset anlegen und `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]` übergeben. Asset-URLs haben keine Endung, daher das Ausgabeformat mit `-f` angeben.
- Für H.264-MP4 eignet sich `-c:v libx264 -pix_fmt yuv420p -f mp4`. `-preset` und `-crf` regeln Geschwindigkeit und Qualität. Für zwei Durchläufe `-passlogfile <log-asset-url> -x264-params mbtree=0` verwenden, das Protokoll-Asset im ersten Durchlauf als beschreibbar und dieselbe URL im zweiten als Eingabe deklarieren.

Der Host startet die FFmpeg-CLI in einem eigenen Prozess. AVIO-Callbacks der gemeinsamen Bibliothek übertragen Binärdaten. Deklarierte Assets werden blockweise zwischengespeichert, damit CLI und x264 wahlfrei darauf zugreifen können. Die mitgelieferte FFmpeg-Laufzeit enthält `libx264` und wird als Ganzes unter der GPL 3.0 oder neuer verteilt. `-formats`, `-encoders`, `-decoders` und `-filters` zeigen den Funktionsumfang. Entfernte Medien mit `curl` herunterladen. Geräteaufnahme, Netzwerkprotokolle und Filter oder Segmentformate mit direktem Zugriff auf Hostpfade sind ausgeschlossen.

Die VM startet beim ersten Zugriff auf den Arbeitsbereich. Das Öffnen eines Room allein erzeugt keine Arbeitsplatte. Das System liegt auf einem schreibgeschützten XZ-SquashFS. Das Home-Verzeichnis `/workspace` liegt auf einer separaten dünn bereitgestellten ext4-Platte. Aufrufe verwenden Kernel, Prozesse und temporäre Dateien weiter. Hintergrundausgaben lassen sich in den Arbeitsbereich umleiten. Ein Prüfpunkt hält ext4 kurz an. Beim Verlassen des Room wird die Platte gespeichert und die VM beendet.

Pro Room sind bis zu 2 GiB Gastspeicher verfügbar, den QEMU nach Bedarf zuweist. Mit dem cgroup-v2-Speichercontroller im Gast kann `memoryMiB` einen Befehl samt Kindprozessen weiter begrenzen. Das passende musl von Alpine wird mit 8 MiB Standardstack pro pthread neu gebaut. Android ARM64 nutzt microVM und TCG. Windows x64 bevorzugt verfügbares WHPX und unterstützt TCG.

Im Linux-User-Mode reserviert `-R` virtuelle Gastadressen. Die hohe x86-64-vsyscall-Seite liegt außerhalb von `-R 4G`, weshalb der PRoot-Prototyp auf Android ARM64 beim Start scheitert. [QEMU-Optionen](https://www.qemu.org/docs/master/user/main.html) · [Quellcode des x86-64-Laders](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.4/linux-user/x86_64/elfload.c)

Prüfpunkte speichern nur 256-KiB-Seiten der Arbeitsplatte mit mindestens einem Nichtnullbyte, einschließlich ext4-Metadaten. Der Inhalt wird per Hash dedupliziert und mit Brotli komprimiert. Das Archiv enthält alle von Preset-Sitzungen, Chats und Zweigen referenzierten Seiten. Der Import prüft Größe und SHA-256. Zweige stellen den Prüfpunkt der gewählten Nachricht wieder her. Beim Paketbau wird `eng/container/guest.py` mit `guest.sha256` abgeglichen. Nach Änderungen das gemeinsame Abbild neu bauen.

Revisionen speichern Sitzungsrohprotokolle und Weltzustände. Bei der Wiederherstellung wird der Volltextindex neu aufgebaut. Der aktive Index umfasst Notizen und abrufbare Nachrichten. Ein Archivpräfix durchsucht den Originaltext. Lokale Kompression erhält das Exportformat. Gelöschte Sitzungen bleiben 30 Tage im komprimierten Papierkorb. Die Bereinigung erhält referenzierte Revisionen und entfernt abgelaufene verwaiste VM-Arbeitsbereiche sowie temporäre Android-Import- und Exportdateien.

<a id="topic-3"></a>

## Build

1. `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` als root unter x86-64-Linux oder WSL ausführen. Benötigt werden curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, ein C-Compiler, make, binutils und patch. Android, Windows und Linux verwenden dasselbe Abbild, dieselbe Prüfsummenliste und die Kennung `ROOM_VM` aus diesem Build. Das schreibgeschützte Abbild enthält die Python-Quellen und den Bytecode für den Start und häufige Importe. Andere Bytecode-Caches entfallen nur bei vorhandenem Quelltext.
2. Für Android QEMU ohne Oberfläche samt Abhängigkeiten aus signaturgeprüften Termux-aarch64-Paketen entpacken oder mit `eng/container/build-qemu.sh android` eine minimale Laufzeit bauen. Auf dieselbe QEMU-Version die Termux-Patches und `eng/container/qemu-android-bionic.patch` anwenden. NDK-Compiler und Abhängigkeitspfade konfigurieren. `python3 eng/container/prepare-android.py <termux-prefix> artifacts/container-runtime/android` mit readelf und patchelf ausführen. Eigene Binärdateien mit `--executable` auswählen. Mit `eng/build-android.ps1` bauen. Release-APKs aus sauberen Gradle-Ausgaben erzeugen, damit alte Abbilder keine Lücken hinterlassen. SquashFS wird im APK direkt schreibgeschützt geöffnet, Kernel und initrd liegen im freigebbaren Cache.
3. Unter Windows QEMU aus einer vom Projekt genannten Windows-Distribution installieren oder entpacken. `eng/container/prepare-windows.ps1 -Qemu <qemu-dir> -Destination artifacts/container-runtime/windows` und danach `eng/build-desktop.ps1` ausführen. Das Paket enthält das x86-64-Ziel, Abhängigkeiten und Abbild. In einem frischen Verzeichnis entpacken und prüfen, dass der Start ohne QEMU im PATH gelingt. Für eine kleinere Laufzeit QEMU 11.1.4 unter Linux mit MinGW-w64 (einschließlich WHPX-VMX-Definitionen), GLib, zlib und pkg-config für das Zielsystem per `sh eng/container/build-qemu.sh windows <source> <build>` bauen. Unter Windows `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination artifacts/qemu-headless` ausführen. Dem Paketierungsskript `-QemuRuntime artifacts/qemu-headless` übergeben. Vorhandene Distributionspakete bleiben nutzbar.
4. Host-curl mit `eng/curl/build.sh` aus curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 und dem Mozilla-CA-Bündel bauen. Android benötigt außerdem OpenLDAP 2.6.16 und das NDK für Linux-Hosts. Linux nutzt die OpenLDAP-Entwicklungsbibliotheken des Systems und unterstützt `eng/curl/build.sh linux`. Je nach Ziel unter `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` oder `artifacts/curl-runtime/linux` ablegen. `--version` zeigt Protokolle und Funktionen.
5. Linux-Hosts können `qemu-system-x86_64` der Distribution nutzen oder über `MINIRP_QEMU_RUNTIME` ein kompatibles QEMU beilegen. Die Desktop-WebUI mit `eng/build-desktop.sh` und demselben Alpine-Abbild bauen.
6. [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) prüfen und entpacken, für [x264](https://www.videolan.org/developers/x264.html) Revision `31e19f92f00c7003fa115047ce50978bc98c3a0d` verwenden. vcpkg auf `ed403b337098c6dab8fbdf4dfdba9ec89612eb27` festlegen. `VCPKG_ROOT` setzen, `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` ausführen und das erzeugte Zielpräfix als `MINIRP_FFMPEG_DEPS` setzen. Python 3.11+, CMake, Ninja, Autotools mit autoconf-archive, pkg-config sowie die C/C++-Zieltoolchain installieren. `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>` ausführen. Linux benötigt die Entwicklungspakete von zlib, libva und libdrm. Windows verwendet MinGW-w64 und akzeptiert `MINIRP_MINGW_LICENSE` für dessen Laufzeitlizenz. Android nutzt das Linux-Host-NDK unter `ANDROID_NDK_ROOT`. Standardmäßig wird aus `artifacts/ffmpeg-complete-runtime/<platform>` paketiert. Windows und Android akzeptieren `-FfmpegRuntime`, Linux akzeptiert `MINIRP_FFMPEG_RUNTIME` als abweichenden Pfad. Installationspakete enthalten die GPL und `ffmpeg-source.sha256`. Führe nach dem Bau aller drei Laufzeitumgebungen und vor dem Paketieren der Apps `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime` aus. Hänge das gemeinsame Archiv `ffmpeg-source.zip` an dasselbe GitHub-Release an und prüfe die Prüfsummendatei jedes Pakets. Der Quellcode ist über „Info“ verfügbar.

Siehe [QEMU-Aufrufoptionen](https://www.qemu.org/docs/master/system/invocation.html), [WHPX-Beschleunigung](https://www.qemu.org/docs/master/system/whpx.html), [Termux-QEMU ohne Oberfläche](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless) und [ext4-Journal](https://docs.kernel.org/filesystems/ext4/journal.html).
