<a id="topic-1"></a>

# Container für Agenten

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · **Deutsch**
<!-- /doc-languages -->

Android und Windows x64 liefern dasselbe x86-64-Alpine-Abbild und jeweils eine plattformspezifische QEMU-Version ohne Oberfläche mit. ChatAgent, PresetAgent und PluginAgent können `container` aktivieren. PresetAgent und sein PluginAgent teilen sich Preset-Container, `/workspace` und Asset-URLs. Ist die Laufzeit verfügbar, startet die virtuelle Maschine des ausgewählten Raums im Hintergrund. Ein Werkzeugaufruf verwendet die bereits laufende Maschine oder startet sie bei Bedarf. Beim Wechsel wird die Arbeitsplatte pro Preset gespeichert. Plugin-Projekte können eigene Unterverzeichnisse nutzen.

- `shell(command, seconds?, memory_mib?, async?)` führt Bash in `/workspace` aus und liefert Exitcode und zusammengeführte Ausgabe. Ein synchroner Aufruf liefert bis zu 1 MiB UTF-8-Text an Code Mode. Beim Kürzen enthält das Ergebnis `output_truncated` und `output_bytes`. Bei `async: true` kommen `asset_url` und `db_key` sofort zurück. Nach Abschluss steht das Ergebnis unter derselben URL. `db_watch` abonniert Aktualisierungen vor dem nächsten Modellaufruf, `db_read` liest `running`, `failed` oder `success`. Ein Exitcode ungleich null, ein Timeout, das Erreichen von 128 MiB Ausgabe oder ein Abbruch setzen `failed`. Die bisherige Ausgabe bleibt lesbar.

Bei `shell`, `curl`, `ffmpeg` und `ffprobe` gibt `seconds` optional ein Zeitlimit an. Ohne Angabe läuft der Befehl bis zum Abschluss oder Abbruch.
- Das Abbild enthält Alpines `apk`, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` und GNU diffutils. Beide Plattformen bieten dasselbe User-Mode-Netzwerk und dieselben Werkzeugparameter.
- `export_asset(url, path)` schreibt ein für Sitzung oder Preset freigegebenes Asset in eine Gastdatei.
- `import_asset(url, path)` übernimmt eine reguläre Gastdatei in ein zum Schreiben freigegebenes Asset. Der Commit nutzt den bestehenden Geltungsbereich und atomaren Austausch.
- `curl` lässt sich separat aktivieren und über `curl(args, read_assets?, write_assets?, stdin_asset?, asset_url?, seconds?)` aufrufen. `args` enthält die ursprünglichen curl-Argumente ohne Programmnamen. Dateien als Asset-URLs angeben und in `read_assets` oder `write_assets` deklarieren. Explizite Ziele wie `-o` werden nur bei Erfolg übernommen. `stdin_asset` kann stdin liefern. Stdout wird als Asset gespeichert; `asset_url` wählt eine vorhandene beschreibbare Datei. Pro Asset gelten 128 MiB. Der Host enthält ein separat gebautes curl und muss nicht auf die Room-VM warten.

<a id="topic-2"></a>

## Medien-Skills des Hosts

`ffmpeg` und `ffprobe` werden separat aktiviert. Die Asset-Autorisierung entspricht `curl`. `args` enthält native Argumente ohne Programmnamen. Eingaben in `read_assets`, beschreibbare Ausgaben in `write_assets` deklarieren. Stdin mit `stdin_asset` und `pipe:0` zuführen. In `pipe:1` geschriebenes stdout liefert seine `asset_url`. Ausgabedateien werden nur nach Erfolg übernommen.

Stellt der Host FFmpeg bereit, können ChatAgent, EnvAgent, PresetAgent, SearchAgent, BrowserAgent, PluginAgent und von Plugins erzeugte TemporaryAgents beide Skills aktivieren. Ein TemporaryAgent kann über stdout ein temporäres Asset in seiner Sitzung erzeugen.

Die Eingabe `image2` liest `minirp:frame-%d` ab Index null in der Reihenfolge von `read_assets`. Für ein einzelnes JPEG die Ausgabe von `image2` an ein deklariertes beschreibbares Asset leiten. `lavfi` erzeugt Testbilder und -töne.

Externe Filterressourcen ebenfalls als Assets bereitstellen. Whisper erwartet in `model` ein whisper.cpp-Modell, `arnndn` in `model` ein Rauschminderungsmodell und OCR in `datapath` eine zu `language` passende traineddata-Datei. `fontfile` von `drawtext` und `fontsdir` der Untertitelfilter nehmen Schriftdatei-Assets entgegen.

- Für Medieninformationen `["-v","error","-show_streams","-show_format","-of","json","<输入 Asset URL>"]` übergeben. `ffprobe` liefert ein kurzes Textergebnis und ein stdout-Asset.
- Zum Transkodieren ein beschreibbares Asset anlegen und `["-nostdin","-y","-i","<输入 Asset URL>","-ar","24000","-f","wav","<输出 Asset URL>"]` übergeben. Asset-URLs haben keine Endung, daher das Ausgabeformat mit `-f` angeben.
- Für H.264-MP4 eignet sich `-c:v libx264 -pix_fmt yuv420p -f mp4`. `-preset` und `-crf` regeln Geschwindigkeit und Qualität. Für zwei Durchläufe `-passlogfile <日志 Asset URL> -x264-params mbtree=0` verwenden, das Protokoll-Asset im ersten Durchlauf als beschreibbar und dieselbe URL im zweiten als Eingabe deklarieren.

Der Host startet die FFmpeg-CLI in einem eigenen Prozess. AVIO-Callbacks der gemeinsamen Bibliothek übertragen Binärdaten. Deklarierte Assets werden blockweise zwischengespeichert, damit CLI und x264 wahlfrei darauf zugreifen können. Die mitgelieferte FFmpeg-Laufzeit enthält `libx264` und wird als Ganzes unter der GPL 3.0 oder neuer verteilt. `-formats`, `-encoders`, `-decoders` und `-filters` zeigen den Funktionsumfang. Entfernte Medien mit `curl` herunterladen. Geräteaufnahme, Netzwerkprotokolle und Filter oder Segmentformate mit direktem Zugriff auf Hostpfade sind ausgeschlossen.

Das Systemlaufwerk ist ein schreibgeschütztes, XZ-komprimiertes SquashFS. `/workspace` ist ein separates ext4-Laufwerk mit Journal und das Home-Verzeichnis des Agenten. Beim Öffnen eines Room startet die VM asynchron. Weitere Aufrufe verwenden Kernel, Prozesse und temporäres Verzeichnis erneut. Hintergrundausgaben zur späteren Auswertung nach `/workspace` umleiten. Beim Verlassen wird ein Prüfpunkt der Arbeitsplatte gespeichert und die VM beendet. ext4 wird beim Speichern kurz eingefroren, danach werden Schreibzugriffe fortgesetzt.

Pro Room sind bis zu 2 GiB Gastspeicher verfügbar, den QEMU nach Bedarf zuweist. Mit dem cgroup-v2-Speichercontroller im Gast kann `memory_mib` einen Befehl samt Kindprozessen weiter begrenzen. Das passende musl von Alpine wird mit 8 MiB Standardstack pro pthread neu gebaut. Android ARM64 nutzt microVM und TCG. Windows x64 bevorzugt verfügbares WHPX und unterstützt TCG.

Im Linux-User-Mode reserviert `-R` virtuelle Gastadressen. Die hohe x86-64-vsyscall-Seite liegt außerhalb von `-R 4G`, weshalb der PRoot-Prototyp auf Android ARM64 beim Start scheitert. [QEMU-Optionen](https://www.qemu.org/docs/master/user/main.html) · [Quellcode des x86-64-Laders](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.3/linux-user/x86_64/elfload.c)

Prüfpunkte speichern komprimierte Plattenblöcke nach Inhaltshash. Vollständige Archive enthalten die von Preset-Sitzungen, Chats und Zweigen referenzierten Blöcke. Beim Import werden Größe und SHA‑256 geprüft. Mit Export und Import des Preset-Archivs lässt sich das Arbeitsverzeichnis zwischen Android und Windows übertragen. Eine Verzweigung stellt den Plattenprüfpunkt der gewählten Nachricht wieder her.

Revisionen speichern Sitzungsrohprotokolle und Weltzustände. Bei der Wiederherstellung wird der Volltextindex neu aufgebaut. Der aktive Index umfasst Notizen und abrufbare Nachrichten. Ein Archivpräfix durchsucht den Originaltext. Lokale Kompression erhält das Exportformat. Gelöschte Sitzungen bleiben 30 Tage im komprimierten Papierkorb. Die Bereinigung erhält referenzierte Revisionen und entfernt abgelaufene verwaiste VM-Arbeitsbereiche sowie temporäre Android-Import- und Exportdateien.

<a id="topic-3"></a>

## Build

1. `sh eng/container/build-image.sh <仓库路径>/artifacts/container-image` als root unter x86-64-Linux oder WSL ausführen. Benötigt werden curl, cpio, kmod, squashfs-tools, Python 3, ein C-Compiler, make, binutils und patch. Beide Plattformen verwenden dasselbe Abbild, dieselbe Prüfsummenliste und die Kennung `ROOM_VM` aus diesem Build.
2. Für Android QEMU ohne Oberfläche samt Abhängigkeiten aus signaturgeprüften Termux-aarch64-Paketen entpacken oder mit `eng/container/build-qemu.sh android` eine minimale Laufzeit bauen. Auf dieselbe QEMU-Version die Termux-Patches und `eng/container/qemu-android-bionic.patch` anwenden. NDK-Compiler und Abhängigkeitspfade konfigurieren. `python3 eng/container/prepare-android.py <Termux前缀> artifacts/container-runtime/android` mit readelf und patchelf ausführen. Eigene Binärdateien mit `--executable` auswählen. Mit `eng/build-android.ps1` bauen. Release-APKs aus sauberen Gradle-Ausgaben erzeugen, damit alte Abbilder keine Lücken hinterlassen. SquashFS wird im APK direkt schreibgeschützt geöffnet, Kernel und initrd liegen im freigebbaren Cache.
3. Unter Windows QEMU aus einer vom Projekt genannten Windows-Distribution installieren oder entpacken. `eng/container/prepare-windows.ps1 -Qemu <QEMU目录> -Destination artifacts/container-runtime/windows` und danach `eng/build-desktop.ps1` ausführen. Das Paket enthält das x86-64-Ziel, Abhängigkeiten und Abbild. In einem frischen Verzeichnis entpacken und prüfen, dass der Start ohne QEMU im PATH gelingt.
4. Host-curl mit `eng/curl/build.sh` aus curl 8.23.0, Mbed TLS 3.6.7, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 und dem Mozilla-CA-Bündel bauen. Android benötigt außerdem OpenLDAP 2.6.16 und das NDK für Linux-Hosts. Linux nutzt die OpenLDAP-Entwicklungsbibliotheken des Systems und unterstützt `eng/curl/build.sh linux`. Je nach Ziel unter `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` oder `artifacts/curl-runtime/linux` ablegen. `--version` zeigt Protokolle und Funktionen.
5. Linux-Hosts können `qemu-system-x86_64` der Distribution nutzen oder über `MINIRP_QEMU_RUNTIME` ein kompatibles QEMU beilegen. Die Desktop-WebUI mit `eng/build-desktop.sh` und demselben Alpine-Abbild bauen.
6. [FFmpeg 8.1.3](https://ffmpeg.org/download.html#releases) prüfen und entpacken, für [x264](https://www.videolan.org/developers/x264.html) Revision `31e19f92f00c7003fa115047ce50978bc98c3a0d` verwenden. vcpkg auf `ed403b337098c6dab8fbdf4dfdba9ec89612eb27` festlegen. `VCPKG_ROOT` setzen, `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <依赖构建目录>` ausführen und das erzeugte Zielpräfix als `MINIRP_FFMPEG_DEPS` setzen. Python 3.11+, CMake, Ninja, Autotools mit autoconf-archive, pkg-config sowie die C/C++-Zieltoolchain installieren. `sh eng/ffmpeg/build.sh <android|windows|linux> <FFmpeg 源码目录> <构建目录> <运行时目录> <x264 源码目录>` ausführen. Linux benötigt die Entwicklungspakete von zlib, libva und libdrm. Windows verwendet MinGW-w64 und akzeptiert `MINIRP_MINGW_LICENSE` für dessen Laufzeitlizenz. Android nutzt das Linux-Host-NDK unter `ANDROID_NDK_ROOT`. Standardmäßig wird aus `artifacts/ffmpeg-complete-runtime/<平台>` paketiert. Windows und Android akzeptieren `-FfmpegRuntime`, Linux akzeptiert `MINIRP_FFMPEG_RUNTIME` als abweichenden Pfad. Die Laufzeit enthält GPL-Lizenztext und zugehöriges Quellarchiv.

Siehe [QEMU-Aufrufoptionen](https://www.qemu.org/docs/master/system/invocation.html), [WHPX-Beschleunigung](https://www.qemu.org/docs/master/system/whpx.html), [Termux-QEMU ohne Oberfläche](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless) und [ext4-Journal](https://docs.kernel.org/filesystems/ext4/journal.html).
