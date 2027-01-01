<a id="topic-1"></a>

# Container für Agenten

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · **Deutsch**
<!-- /doc-languages -->

Windows, Linux und macOS verwenden QEMU ohne Oberfläche, Android verwendet PRoot in einem APK. Alle Plattformen nutzen den ARM64-Alpine-3.25-Userspace und LayerFS-Dateiversionen. Jeder Arbeitsbereich hat ein persistentes Verzeichnis, auf dem Desktop über VirtIO 9p und unter Android über PRoot. ChatAgent und PresetAgent können `Workspace` aktivieren. PresetAgent nutzt den gemeinsamen Arbeitsbereich der Vorlage und freigegebene Assets. Plugins mit `workspace.execute` erhalten die ContainerURL des aktuellen Linux-Containers über `api.Storage.getContainerAssetURL("workspace", {})`. FFmpeg und cURL auf dem Host laufen ohne VM und sind oft schneller. FFmpeg kann dort auch Hardwarebeschleunigung nutzen.

`Workspace.shell(input)` wartet innerhalb der aktuellen Ausführung, führt stdout und stderr zusammen und liefert die vollständige Ausgabe bis zur Gastgrenze; deren Überschreitung schlägt klar fehl. `Workspace.startShell(input)` gibt `ValueTask<ShellController,ShellOutput>` zurück. Der Shell-Auftrag wird von der Outbox der auslösenden Sitzung verwaltet; das Ende des `exec`, das ihn erstellt hat, bricht den Auftrag nicht ab. Lies mit `task.watch()` einen `SharedFlow<ShellOutput>`, mit `task.readHistory({cursor?,limit?})` die Historie (ohne Argumente die Standardhistorie) und fordere mit `task.controller.cancel()` den Abbruch an; mit `const outbox = await api.Skills.open("Outbox")` liefern `outbox.listTasks()` und `outbox.getTask({id})` dieselbe Aufgabenreferenz. Der Endzustand enthält die beim Start festgelegte inhärente AssetURL mit der vollständigen Ausgabe, vorbehaltlich Ressourcenberechtigungen; Ausgabewerte werden nicht größenabhängig durch ein Asset ersetzt. Die früheren APIs `waitShell`, `watchShell` und `cancelShell` wurden entfernt, und `startShell` gibt keinen `StateFlow` mehr zurück.

Bei `shell`, `Curl`, `FFmpeg` und `FFprobe` gibt `seconds` optional ein Zeitlimit an. Ohne Angabe läuft der Befehl bis zum Abschluss oder Abbruch.
- Das Abbild enthält Alpines `apk`, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` und GNU diffutils. Desktop-QEMU nutzt ein gemeinsames User-Mode-Netzwerk, Android-PRoot das Hostnetzwerk. Die Werkzeugparameter sind gemeinsam.
- Zwischen Sitzungsdateien und dem Linux-Arbeitsbereich kopieren (`Assets`, `container`).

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
- `Curl` lässt sich separat aktivieren und über `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})` aufrufen. `args` enthält die ursprünglichen curl-Argumente ohne Programmnamen. Dateien als Asset-URLs angeben und in `readAssets` oder `writeAssets` deklarieren. Explizite Ziele wie `-o` werden nur bei Erfolg übernommen. `stdinAsset` kann stdin liefern. Stdout wird als Asset gespeichert; `assetUrl` wählt eine vorhandene beschreibbare Datei. Pro Asset gelten 128 MiB. Der Host enthält ein separat gebautes curl und muss nicht auf die Room-VM warten.

## Android-Arbeitsbereichscontainer

Der Linux-Arbeitsbereich unter Android verwendet PRoot innerhalb des APK. PRoot teilt sich den Android-Kernel, die Systemidentität der App und das Hostnetzwerk einschließlich Loopback-Adressen. Jeder Lauf hat eigene Wurzel-, Arbeits- und temporäre Verzeichnisse. Die anwendungsseitigen Pfad- und Prozessbeschränkungen sind für vertrauenswürdige Befehle und autorisierte Plugins vorgesehen. PRoot bietet keine Sicherheitsdomäne mit eigenem Gastkernel.

Alle Plattformen nutzen LayerFS Store, Project, Branch und Commit. Prüfpunkte halten den Gast oder die überwachten PRoot-Prozesse an und übernehmen Änderungen inkrementell. Unveränderte Daten nutzen denselben Commit; sauberes erneutes Öffnen derselben Revision kopiert keine Arbeitsdateien. Hintergrundprozesse bleiben nach regulären Befehlen aktiv; Abbruch und Zeitüberschreitung beenden die betroffenen Nachkommen vor dem Speichern und Fortsetzen anderer Prozesse. Beim Schließen enden alle Nachkommen. PRoot verwendet `memoryMiB` als Adressraumlimit je Prozess.

Nicht verlustfrei darstellbare Metadaten, Berechtigungs- oder E/A-Fehler verweigern die neue Version; die letzte gespeicherte Version und das Original für schreibgeschützte Migration bleiben erhalten.



<a id="workspace-recovery"></a>

## Älteren Arbeitsbereich wiederherstellen

Beim ersten Zugriff auf einen älteren ext4-Prüfpunkt prüft MiniRP die Originalblöcke, importiert Dateien und Metadaten über das schreibgeschützte Migrationswerkzeug und aktualisiert nach Prüfung die LayerFS-Referenz. Originaldatenträger, historische Zweige und Rückfallkopie bleiben erhalten. Ältere ELF-Dateien sowie native Python- und npm-Abhängigkeiten bei Bedarf neu erstellen. Geprüfte alte signierte Plugins bleiben bis zur Reparatur ihres Presets deaktiviert. Andere Presets bleiben verfügbar.

Beende MiniRP und sichere den ursprünglichen Arbeitsbereich. Mit dem aktuellen Repository-SDK kannst du den alten Checkpoint prüfen oder eine separate Wiederherstellungskopie anlegen. Gib die UUIDs von Voreinstellung und Raum an oder nutze `preset` als Raumargument für den gemeinsamen Container. Das neue Verzeichnis muss außerhalb der Quelle liegen und darf noch nicht existieren. `source` bezeichnet den vollständigen ursprünglichen Arbeitsbereich, `newWorkspace` die unabhängige Kopie. Aktualisiert der verifizierte ursprüngliche Signierer ein älteres Plugin, behält der Host dessen altes signiertes Paket zur Wiederherstellung.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

Für eine Offline-Wiederherstellung die App schließen und den Originalprüfpunkt in ein neues, noch nicht vorhandenes Verzeichnis exportieren. Ausgabe: `workspace.raw`, `checkpoint.json`, `SHA256SUMS` und gegebenenfalls eine preARM-Kopie.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export-container-original "$source" "$preset" "$room" "$newDirectory"
```

<a id="topic-2"></a>

## Medien-Skills des Hosts

`FFmpeg` und `FFprobe` werden separat aktiviert. Die Asset-Autorisierung entspricht `Curl`. `args` enthält native Argumente ohne Programmnamen. Eingaben in `readAssets`, beschreibbare Ausgaben in `writeAssets` deklarieren. Stdin mit `stdinAsset` und `pipe:0` zuführen. In `pipe:1` geschriebenes stdout liefert seine `assetUrl`. Ausgabedateien werden nur nach Erfolg übernommen.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url.href], readAssets: [url]})
```

Stellt der Host FFmpeg bereit, können ChatAgent, EnvAgent, PresetAgent und TemporaryAgent beide Skills aktivieren. Ein TemporaryAgent kann über stdout ein temporäres Asset in seiner Sitzung erzeugen.

Die Eingabe `image2` liest `minirp:frame-%d` ab Index null in der Reihenfolge von `readAssets`. Für ein einzelnes JPEG die Ausgabe von `image2` an ein deklariertes beschreibbares Asset leiten. `lavfi` erzeugt Testbilder und -töne.

Externe Filterressourcen ebenfalls als Assets bereitstellen. Whisper erwartet in `model` ein whisper.cpp-Modell, `arnndn` in `model` ein Rauschminderungsmodell und OCR in `datapath` eine zu `language` passende traineddata-Datei. `fontfile` von `drawtext` und `fontsdir` der Untertitelfilter nehmen Schriftdatei-Assets entgegen.

- Für Medieninformationen `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]` übergeben. `ffprobe` liefert ein kurzes Textergebnis und ein stdout-Asset.
- Zum Transkodieren ein beschreibbares Asset anlegen und `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]` übergeben. Asset-URLs haben keine Endung, daher das Ausgabeformat mit `-f` angeben.
- Für H.264-MP4 eignet sich `-c:v libx264 -pix_fmt yuv420p -f mp4`. `-preset` und `-crf` regeln Geschwindigkeit und Qualität. Für zwei Durchläufe `-passlogfile <log-asset-url> -x264-params mbtree=0` verwenden, das Protokoll-Asset im ersten Durchlauf als beschreibbar und dieselbe URL im zweiten als Eingabe deklarieren.

Der Host startet die FFmpeg-CLI in einem eigenen Prozess. AVIO-Callbacks der gemeinsamen Bibliothek übertragen Binärdaten. Deklarierte Assets werden blockweise zwischengespeichert, damit CLI und x264 wahlfrei darauf zugreifen können. Die mitgelieferte FFmpeg-Laufzeit enthält `libx264` und wird als Ganzes unter der GPL 3.0 oder neuer verteilt. `-formats`, `-encoders`, `-decoders` und `-filters` zeigen den Funktionsumfang. Entfernte Medien mit `curl` herunterladen. Geräteaufnahme, Netzwerkprotokolle und Filter oder Segmentformate mit direktem Zugriff auf Hostpfade sind ausgeschlossen.

Desktop-QEMU startet beim ersten Zugriff. Das schreibgeschützte SquashFS-System im ARM64-Gast nutzt das persistente `/workspace` über VirtIO 9p. Kern, Prozesse und temporäre Dateien werden wiederverwendet. Prüfpunkte halten den Gast an; beim Verlassen wird gespeichert und heruntergefahren.

Im QEMU-Modus sind pro Room bis zu 2 GiB Gastspeicher verfügbar, die nach Bedarf zugewiesen werden. Mit dem cgroup-v2-Speichercontroller im Gast kann `memoryMiB` einen Befehl samt Kindprozessen weiter begrenzen. Das passende musl von Alpine wird mit 8 MiB Standardstack pro pthread neu gebaut. Die Desktop-Plattformen nutzen ARM virt, GICv3, cortex-a72, VirtIO MMIO und TCG, mit direktem Start von Kernel und initrd.

Arbeitsbereichsversionen nutzen unveränderliche LayerFS-Inhaltsbäume, deduplizierte Dateien und Zweigreferenzen. Archive enthalten nur ausgewählte Geschichte und notwendige Vorfahren; Inhalt und Identität werden geprüft. Die Wiederherstellung aktualisiert das persistente Verzeichnis inkrementell. Der Paketbau überprüft Gastskripte und Abbild mit `guest.sha256`.

Beim ausdrücklichen Archivimport werden die Daten in einem privaten Store-Entwurf auf demselben Volume wiedergegeben und geprüft, bevor dieser atomar veröffentlicht wird. Halten Sie vorübergehend Platz für die Zieldatenbank und das Eingangsarchiv frei. Reguläre Commits, Revisionswechsel und sauberes erneutes Öffnen kopieren nicht den gesamten Store.

Verlaufsdaten behalten Originalnachrichten und Weltzustände und bauen Textindizes bei Wiederherstellung neu auf. Die Löschfrist für entfernte Gespräche gilt weiterhin; persistente Arbeitsverzeichnisse werden nicht automatisch entfernt, referenzierter LayerFS-Verlauf bleibt erhalten.

<a id="topic-3"></a>

## Build

1. `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` als root unter x86-64-Linux oder WSL ausführen. Benötigt werden curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, ein C-Compiler, make, binutils und patch. Windows, Linux und macOS verwenden Abbild, Prüfsummenliste und Kennungen `ROOM_VM`, `ARM64_VIRT`, `HOST_FFMPEG`, `LAYERFS_WORKSPACE` aus diesem Build. Android-PRoot erzeugt seinen Userspace aus demselben Wurzelabbild. Das schreibgeschützte Abbild enthält die Python-Quellen und den Bytecode für den Start und häufige Importe. Andere Bytecode-Caches entfallen nur bei vorhandenem Quelltext. Ein x64-Buildhost benötigt qemu-aarch64-static im eigenen Build-Namespace, damit AArch64-Programme direkt im chroot laufen, sowie einen AArch64-C-Crosscompiler und dessen Zielruntime.
2. Für Android gemäß [PRoot-Bauanleitung](../../../../eng/container/proot/README.md) und [LayerFS-Bauanleitung](../../../../eng/container/layerfs/README.md) Laufzeit, Bridge und schreibgeschützten Konverter bauen. `eng/build-android.ps1 -ProotRuntime <Verzeichnis> -LayerfsRuntime <Verzeichnis>` ausführen. Das APK enthält kein QEMU.
3. Windows x64 benötigt QEMU 11.1.4 mit festen QCW- und MiniRP-VirtFS-Patches. Unter Linux/WSL MinGW-w64, GLib, zlib, Ninja und Cross-pkg-config vorbereiten, dann `sh eng/container/build-qemu.sh windows <geprüfte-Quelle> <Build-Verzeichnis>`. Unter Windows `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination <Laufzeitverzeichnis>` ausführen. `eng/build-desktop.ps1 -QemuRuntime <Verzeichnis> -LayerfsRuntime <Verzeichnis>` bauen und ohne System-PATH testen.
4. Host-curl mit `eng/curl/build.sh` aus curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 und dem Mozilla-CA-Bündel bauen. Android benötigt außerdem OpenLDAP 2.6.16 und das NDK für Linux-Hosts. Linux nutzt die OpenLDAP-Entwicklungsbibliotheken des Systems und unterstützt `eng/curl/build.sh linux`. Je nach Ziel unter `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` oder `artifacts/curl-runtime/linux` ablegen. `--version` zeigt Protokolle und Funktionen.
5. Linux x64 und Apple-Silicon-Mac benötigen QEMU mit VirtIO 9p und mapped-xattr. `MINIRP_QEMU_RUNTIME` und `MINIRP_LAYERFS_RUNTIME` setzen, siehe [LayerFS-Bauanleitung](../../../../eng/container/layerfs/README.md) und [macOS-Anleitung](macos.md). Gast und Host tatsächlich testen.
6. [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) prüfen und entpacken, für [x264](https://www.videolan.org/developers/x264.html) Revision `31e19f92f00c7003fa115047ce50978bc98c3a0d` verwenden. vcpkg auf `ed403b337098c6dab8fbdf4dfdba9ec89612eb27` festlegen. `VCPKG_ROOT` setzen, `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` ausführen und das erzeugte Zielpräfix als `MINIRP_FFMPEG_DEPS` setzen. Python 3.11+, CMake, Ninja, Autotools mit autoconf-archive, pkg-config sowie die C/C++-Zieltoolchain installieren. `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>` ausführen. Linux benötigt die Entwicklungspakete von zlib, libva und libdrm. Windows verwendet MinGW-w64 und akzeptiert `MINIRP_MINGW_LICENSE` für dessen Laufzeitlizenz. Android nutzt das Linux-Host-NDK unter `ANDROID_NDK_ROOT`. Standardmäßig wird aus `artifacts/ffmpeg-complete-runtime/<platform>` paketiert. Windows und Android akzeptieren `-FfmpegRuntime`, Linux akzeptiert `MINIRP_FFMPEG_RUNTIME` als abweichenden Pfad. Installationspakete enthalten die GPL und `ffmpeg-source.sha256`. Führe nach dem Bau aller drei Laufzeitumgebungen und vor dem Paketieren der Apps `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime` aus. Hänge das gemeinsame Archiv `ffmpeg-source.zip` an dasselbe GitHub-Release an und prüfe die Prüfsummendatei jedes Pakets. Der Quellcode ist über „Info“ verfügbar.

Für die Weitergabe gehören `qemu-source-desktop.zip` (QEMU und gebündelte Bibliotheken), `container-source-all.zip` (Alpine), `proot-source-android.zip` (PRoot) und `legacy-source-all.zip` (schreibgeschütztes Migrationswerkzeug) dazu. Quellarchive werden mit `eng/container/package-source.py`, `eng/container/package-image-source.py`, `eng/container/proot/collect-source.py` und `eng/container/layerfs/legacy/package-source.py` erstellt. Die tatsächlich gebündelten macOS-Bibliotheken benötigen ihren Quellcode.



Siehe [QEMU-Aufrufoptionen](https://www.qemu.org/docs/master/system/invocation.html), [ARM virt](https://www.qemu.org/docs/master/system/arm/virt.html), [Termux PRoot](https://github.com/termux/proot/tree/v5.1.107.105) und [ext4-Journal](https://docs.kernel.org/filesystems/ext4/journal.html).
