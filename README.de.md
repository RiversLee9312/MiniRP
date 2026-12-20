<a id="topic-1"></a>

# MiniRP

<!-- doc-languages -->
[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Español](README.es.md) · [Français](README.fr.md) · **Deutsch**
<!-- /doc-languages -->

MiniRP ist eine Rollenspiel-App. Beschreibe eine Welt in deinen eigenen Worten oder bring eine Charakterkarte oder ein Dokument mit deinen Spielideen mit. Gemeinsam mit den Agenten legst du Figuren und Einstieg fest. Deine Spielregeln können sie als Plugins umsetzen, die im Gespräch tatsächlich greifen.

[Für Android, Windows oder Linux herunterladen](https://github.com/RiversLee9312/MiniRP/releases) · [Leitfaden für Presets](docs/i18n/de/presets/workflows.md) · [Plugin-Entwicklung](docs/i18n/de/plugins/getting-started.md)

<a id="topic-2"></a>

## Eine Runde *Die letzte Überfahrt*

_DeepSeek V4.1 Flash 1017 hat die Agentenantworten und das Plugin in diesem Durchlauf auf Android über OpenCode Go auf vereinfachtem Chinesisch erzeugt. Das Beispiel und die Texte in den Screenshots sind ins Deutsche übersetzt._

> Ich bin Leuchtturmwärter. Heute Nacht muss ich ein verirrtes Boot in den Hafen lotsen.

Der Spieler möchte mit Lan, die das Boot durch den Nebel steuert, nur über Funk sprechen. Der Preset-Agent entwirft die Figur und den Einstieg und hält eine Konsequenz des Funkkontakts fest: Lan hört den Wärter, sieht aber nicht, was im Leuchtturm geschieht.

Der Spieler wünscht sich für die nächtliche Überfahrt eine zusätzliche Herausforderung.

> Zu Beginn jeder Runde haben wir drei Einheiten Lampenöl und sind noch zwei Abschnitte vom Hafen entfernt. Sage ich Lan, sie soll das Licht anzünden, verbrauchen wir eine Einheit und rücken einen Abschnitt näher. Anlegen darf das Boot erst im Hafen.

Außerdem möchte der Spieler die vorige Fahrt nachschlagen können. Der Preset-Agent gibt den Auftrag an den Plugin-Agenten weiter. Dieser programmiert die Ölmechanik und versucht im Test, zu früh anzulegen. Das Boot bleibt auf Position. Beim erneuten Auslesen sind noch drei Einheiten Öl und zwei Abschnitte übrig. Das getestete Plugin wird für dieses Preset installiert.

<p>
  <img src="docs/screenshots/de/tide-preset.webp" width="32%" alt="Vorlagenerstellung unter Android: Der Agent nennt die gespeicherte Figur, Funkregel und Einstiegsszene." />
  <img src="docs/screenshots/de/tide-request.webp" width="32%" alt="Im selben Gespräch beschreibt der Spieler Lampenöl, Strecke, Anlegen und Speichern des Fortschritts." />
  <img src="docs/screenshots/de/tide-plugin.webp" width="32%" alt="Der Vorlagenagent berichtet vom Test: Verfrühtes Anlegen wurde verhindert, Ölstand, Entfernung und Rundenzahl blieben gleich." />
</p>

Im Spiel bittet der Spieler Lan absichtlich, zu früh anzulegen. Über Funk kommt die Antwort: „Hab's versucht. Ich komme nicht ran.“ Erst beim ersten Lichtsignal sieht Lan das Leuchten an Steuerbord. Auf die Frage nach dem Ölstand erscheint im Chat der Zustand des Leuchtturms: zwei Einheiten Öl, ein Abschnitt bis zum Ufer.

<img src="docs/screenshots/de/tide-light.webp" width="340" alt="Die Zustandskarte im Android-Chat zeigt zwei Einheiten Öl und einen Abschnitt bis zum Ufer. Darunter bestätigt Lan, dass das erste Lichtsignal gezählt wurde." />

Das zweite Signal führt Lan in den Hafen. Der Spieler importiert den Spielstand vom Handy in die Desktop-WebUI und öffnet das Wachbuch. Die erste Fahrt ist dort festgehalten: zwei Lichtsignale und eine Einheit Öl beim Anlegen.

![Das Wachbuch in der Desktop-WebUI zeigt das verhinderte vorzeitige Anlegen, zwei Lichtsignale, die Ankunft und den Anfangszustand der nächsten Runde.](docs/screenshots/de/tide-log.webp)

<a id="topic-3"></a>

## Installation

- **Android ARM64:** Lade `MiniRP.apk` herunter. Füge beim ersten Start nach Anleitung einen Modellanbieter hinzu und wähle ein Standardmodell. Zur Aktualisierung installierst du über die vorhandene Version.
- **Windows x64:** Installiere die MSI und öffne MiniRP über das Startmenü. Der Standardarbeitsbereich ist `%LOCALAPPDATA%\MiniRP`.
- **Linux x86-64:** Führe auf Debian oder Ubuntu `sudo apt install ./minirp_<版本>_amd64.deb` aus, auf RPM-Distributionen `sudo dnf install ./minirp-<版本>-1.x86_64.rpm`. Der Desktop-Arbeitsbereich liegt unter `$XDG_DATA_HOME/minirp`, standardmäßig `~/.local/share/minirp`.
- **macOS ARM64:** Erstelle `MiniRP.app` aus dem Quellcode. Der Standard-Arbeitsbereich ist `~/Library/Application Support/MiniRP`. Siehe [Erstellen und Ausführen unter macOS](docs/i18n/de/project/macos.md).

Auf dem Desktop kannst du den Pfad eines bestehenden Arbeitsbereichs übergeben, um Gespräche, Vorlagen und Modelleinstellungen weiterzuverwenden. Ältere ZIP- und TAR.GZ-Versionen lassen sich entpacken und direkt starten. Vorhandene Konfigurationsschlüssel `MINICHAT_*` werden weiterhin gelesen. Neue Einstellungen verwenden `MINIRP_*`.

<a id="topic-4"></a>

## Gespräche und Spielmöglichkeiten

- **Recherchieren.** Figuren können einen Suchagenten mit der Quellensuche beauftragen. In der ausgeklappten Werkzeugspur siehst du, welche Seiten er gesucht oder gelesen hat.
- **Die Welt verändern.** Sag dem Agenten im Weltbereich etwa: „Im Hafen ist der Strom ausgefallen. Gehe zur nächsten Schicht weiter.“ Er aktualisiert Fakten und Handlung nach den Regeln der Vorlage.
- **Interaktiv spielen.** Unter Android und in der Desktop-WebUI können OpenUI-Komponenten direkt in Antworten erscheinen, um Zustände abzulesen, Formulare auszufüllen oder Werte anzupassen.
- **Eine andere Handlung ausprobieren.** Verzweige von einer Nachricht mit Snapshot und spiele mit dem damaligen Welt- und Agentenzustand weiter. Laufende Antworten lassen sich jederzeit stoppen. Unter Android und in der Desktop-WebUI erzeugt „Erneut versuchen“ eine weitere Antwort aus dem Zustand vor dem Senden. Mit den Pfeilen neben dem Zähler wechselst du zwischen lokalen Varianten, ohne das Modell erneut aufzurufen. Eine ausdrücklich erstellte Verzweigung erhält einen lokalisierten Namen aus dem aktuellen Gesprächs- oder Vorlagentitel, etwa „Abzweigung von Hafen“. Wiederholungsvarianten teilen sich einen Seitenleisteneintrag und lassen sich über die Pfeile an der ursprünglichen Nachricht wechseln.

<a id="topic-5"></a>

## Aufgaben der Agenten

- **ChatAgent** führt das Hauptgespräch und verwendet agentengesteuerte Such- und Webwerkzeuge. Sein Systemprompt lässt sich je Vorlage konfigurieren und unterstützt `{date}`.
- **EnvAgent** entscheidet anhand von Gespräch, bestätigten Fakten und Vorlagenregeln, wann die Handlung fortschreitet. Er kann Fakten, Weltzustand und Handlungsdatum bearbeiten und die Änderungen anschließend übernehmen.
- **PresetAgent** bearbeitet Vorlagen mit gezielten Werkzeugen und liest Weltdokumente und Charakterkarten, um Figuren, Weltregeln und Einstieg zu ordnen. Hänge Dateien über die Dateiauswahl im Vorlagengespräch auf Android oder am Desktop an. Eine unfertige Vorlage öffnet weiterhin PresetAgent, bis er die Einrichtung mit seinem Werkzeug beendet.
- **SearchAgent** bearbeitet pro Runde eine Such- oder Webseitenanfrage. Er bestimmt selbst, ob und über wie viele Runden er sucht, welche Seiten er abruft und welches Material er hervorholt, bearbeitet oder speichert. Die endgültige Ergebniszahl ist nicht begrenzt.
- **BrowserAgent** ist ein temporärer Browseragent. Er bedient Webseiten, erfasst ihren vollständigen Text, überarbeitet Markdown in der DB und liefert Haupttext und Zusammenfassung getrennt.
- **PluginAgent** übernimmt von PresetAgent delegierte Plugin-Entwicklung. Er schreibt, debuggt, signiert und installiert Plugins der Vorlage.

Alle Agenten verwenden Streaming-Ereignisse, Werkzeugschleifen, Abbruch, Kontextkomprimierung und Erinnerungswerkzeuge aus `AgentSession`. Das Auf- oder Zuklappen von Spuren verändert nur ihre Darstellung. Die Denk-Einstellungen in der Modellanfrage bleiben gleich.

ChatAgent, PresetAgent und PluginAgent können `Workspace` aktivieren, um ARM64-Alpine-3.25-Befehle auszuführen und Daten zwischen Assets und Gastdateien auszutauschen. PresetAgent und PluginAgent einer Vorlage teilen Asset-URLs und Container-Arbeitsverzeichnis. Android und Windows x64 liefern Laufzeit und Image mit. Das Arbeitsverzeichnis wird bei Verzweigungen und Spielständen mitübernommen. Bereite vor dem Build das gemeinsame [Agentencontainer-Image und die Plattformlaufzeiten](docs/i18n/de/project/agent-container.md) vor.

Agenten können `FFprobe` und `FFmpeg` getrennt aktivieren, um Medienmetadaten zu lesen oder Medien zu transcodieren und zu schneiden. Beide Skills laufen auf dem Host und tauschen Sitzungs-Assets direkt aus. [Medien-Skills des Hosts](docs/i18n/de/project/agent-container.md#topic-2)

<a id="topic-6"></a>

## Desktop-App starten

Unter Windows und Linux öffnet `minirp` die WebUI in einem eigenen Fenster. `minirp --web` verwendet den Standardbrowser. Mit `--no-open` startet nur der lokale Dienst und zeigt den Zugriffslink an, auch ohne Desktop oder unter WSL. Jeder Start verwendet einen lokalen Loopback-Port. Pro Arbeitsbereich läuft ein Desktop-Backend. `Strg+C` beendet einen aus der Shell gestarteten Dienst.

Zum Bauen brauchst du .NET SDK 10.0.405, Node.js 26 LTS, Python 3 und CMake. Unter Windows kommen die Visual-Studio-Buildtools für Desktop-C++ hinzu. Linux und WSL benötigen clang, zlib-Entwicklungspakete und die üblichen C/C++-Linkerwerkzeuge. Die Buildskripte kompilieren einen schlanken Host mit einer festgelegten CEF-SDK-Version. Installationspakete enthalten das Hostprogramm. Bei API- oder Cache-Zugriffen startet der Abrufbrowser nicht.

<a id="topic-7"></a>

### Desktop-Installationspakete bauen

Vor dem Erstellen eines MSI-, DEB-, RPM- oder Release-APK-Pakets die [Bauanleitung für Container und Medien](docs/i18n/de/project/agent-container.md) befolgen. Dieselbe Datei `ffmpeg-source.zip` in das FFmpeg-Laufzeitverzeichnis jeder Plattform legen.

Unter Windows erstellt WiX Toolset 6 das MSI. Das Skript kopiert Laufzeit und Lizenz aus der aktuellen Node.js-x64-Distribution. Mit `-NodeRuntime` kannst du deren Verzeichnis angeben.

```powershell
dotnet tool install --global wix --version 6.0.2
pwsh -File eng/package-windows.ps1
```

Baue Linux-Pakete mit `dpkg-deb` oder `rpmbuild` auf der Zielarchitektur. Erstelle RPMs auf der Zieldistribution. Installationspakete landen standardmäßig in `artifacts/installers`. Eigenständige Release-Builds für Windows x64 und Linux x64 kürzen den .NET-Host per Trimming. Für amd64-DEBs werden außerdem GNU `ar` und `xz` benötigt, um nativen Code wie ClearScript V8 verlustfrei zu komprimieren.

```sh
sh eng/package-linux.sh deb
sh eng/package-linux.sh rpm
```

Vor dem Paketbau wird der freie Speicher auf den Volumes für temporäre Dateien, Installationspakete und Abhängigkeits-Caches geprüft. Windows- und Android-Pakete werden standardmäßig in `artifacts/.scratch` vorbereitet. Unter Linux wird `TMPDIR` oder `/tmp` verwendet. Mit `MINIRP_BUILD_SCRATCH` lässt sich ein Volume mit mehr freiem Speicher wählen. Die Variable gilt auch für Core-Tests und Desktop-Smoke-Tests, die standardmäßig das temporäre Systemverzeichnis verwenden. Paketbau und Core-Tests löschen ihre temporären Dateien beim Beenden und räumen beim nächsten Lauf ungenutzte Arbeitsverzeichnisse auf, die älter als einen Tag sind. Das Android-Paketierungsskript für PowerShell und der Build der Core-Tests benötigen ebenfalls Python 3. Wenn WSL keine Windows-Programme ausführen kann, lässt sich mit `MINIRP_WSL_HOST_PATH` das eingehängte Windows-Volume mit der virtuellen Festplatte angeben, etwa `/mnt/c`. So wird der freie Speicher auf dem Host ebenfalls geprüft.

<a id="topic-8"></a>

### Aus dem Quellcode starten

Die Desktop-Konvertierung von Bildern, Ton und Video verwendet `ffmpeg` und `ffprobe` aus dem Lieferumfang der App. Für PDF-Metadaten und Seitenrendering dienen `pdfinfo` und `pdftoppm`, zur PDF-Erstellung aus Bildern `img2pdf`. Textlesen und Übergabe von Asset-URLs funktionieren unabhängig davon.

```powershell
pwsh -File eng/build-desktop.ps1
.\artifacts\desktop\win-x64\minirp.exe .
.\artifacts\desktop\win-x64\minirp.exe --web .
```

Unter Linux oder WSL bauen und starten:

```sh
sh eng/build-desktop.sh
./artifacts/desktop/linux-x64/minirp .
./artifacts/desktop/linux-x64/minirp --web .
```

Die Buildskripte beider Plattformen akzeptieren `MINIRP_WEB_PREBUILT` für ein Verzeichnis bereits gebauter statischer Ressourcen. Es muss `index.html` der WebUI und `openui/index.html` von Desktop-OpenUI enthalten.

Unter Linux ARM64 liegt die Ausgabe in `linux-arm64`. Der Build übernimmt das vorbereitete Alpine-Room-Image und das eigenständige Linux-curl. Andere Speicherorte kannst du mit `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME` und `MINIRP_CURL_RUNTIME` angeben. Linux kann das systemweite `qemu-system-aarch64` verwenden. Die Vorbereitung von Image und curl beschreibt [Agentencontainer](docs/i18n/de/project/agent-container.md).

WebUI-Fenster und BrowserAgent teilen eine geprüfte Browser-Binärdatei. Jedes Fenster und jede Abrufaufgabe hat eigene Browserprofile, Cookies und Caches. Windows bevorzugt WebView2 Evergreen, danach systemweites Chrome oder Edge. Linux bevorzugt vollständiges Playwright Chromium, danach Chromium, Chrome oder Edge des Systems, einschließlich eines startfähigen Snap-Chromium. Eine reine Headless-Shell kann kein App-Fenster anzeigen. Starte unter Linux als gewöhnlicher Nutzer, damit die Browser-Sandbox aktiv ist.

Fehlt eine geeignete Laufzeit, sucht MiniRP zunächst nach einem kompatiblen lokalen CEF. Vor dem ersten Download zeigt es Zweck und Größe. Nach Bestätigung erscheint der Fortschritt, der Download ist jederzeit abbrechbar. Nach erfolgreicher Prüfung wird die Laufzeit versioniert im Nutzer-Cache gespeichert und der Vorgang fortgesetzt. Mit „Später“ verschiebst du die Entscheidung bis zum nächsten Bedarf. Linux nutzt Zenity für den grafischen Installationsdialog. `MINIRP_BROWSER` setzt eine Präferenz, `MINIRP_BROWSER=cef` verwendet CEF direkt. Für portable Umgebungen legt die Umgebungsvariable `MINIRP_BROWSER_DATA_DIR` mit absolutem Pfad das Cache-Stammverzeichnis fest.

Erstelle oder importiere beim ersten Start eine Vorlage. Modelle und Anbieter verwaltest du in den WebUI-Einstellungen. Die Konfiguration liegt im Arbeitsbereich in `.minirp-desktop.json`. Vorhandene `.env`-Dateien können weiterhin den Umgebungsanbieter konfigurieren. Das Format steht in `.env.example`. API-Schlüssel werden verdeckt.

Installiere mit `npm ci` die Playwright-Abhängigkeiten des Repositorys und prüfe die paketierte WebUI mit `node tests/desktop-web-smoke.mjs <minirp 路径>` in einem isolierten Arbeitsbereich. Tests verwenden ein lokales Modell-Dummy und standardmäßig Playwright Chromium. Mit `MINIRP_TEST_BROWSER=chrome` kannst du ein installiertes Chrome auswählen.

<a id="topic-9"></a>

## Android

Es gibt Builds für Android ARM64. Benötigt werden Android Studio oder JDK 25, SDK 37, NDK 30.0.16248370 und Node.js 26 LTS. Wähle das JDK über `JAVA_HOME` oder PATH, das Android SDK über `ANDROID_HOME`. Gradle baut die mitgelieferten OpenUI-Ressourcen anhand der Sperrdatei.

```powershell
pwsh -File eng/build-android.ps1 -Install
```

Liste bei mehreren verbundenen Geräten mit `adb devices` die Seriennummern auf und wähle das Ziel mit `-Device`. Mit `-Optimized` entsteht ein debug-signiertes APK mit Code- und Ressourcenverkleinerung wie im Release zum Testen einer Aktualisierung über die bestehende Installation.

Ausgabe: `artifacts/MiniRP.apk`. Du kannst `apps/android` auch in Android Studio öffnen. Erzeuge zuerst mit `eng/build-native.ps1 -Runtime linux-bionic-arm64` die native Bibliothek.

Welt- und Vorlagengespräche öffnen unter Android im Vollbild. Chats unterstützen gestreamtes Markdown, ausklappbare Werkzeugspuren und Anhänge. Suchspuren erscheinen eingerückt. Halte eine verzweigbare Nutzernachricht gedrückt, um mit dem Welt- und Agentenzustand unmittelbar vor ihrem Versand ein neues Gespräch zu beginnen. Ältere Nachrichten ohne Snapshot lassen keine Verzweigung zu. EnvAgent aktualisiert Titel normaler und Ensemble-Räume über die Welt-Library. EnvAgent benennt einen unbenannten normalen Raum nach dem ersten abgeschlossenen Gesprächszug. Bitte EnvAgent im Weltgespräch um eine Titeländerung oder ändere den Titel manuell in den Chateinstellungen.

Vorlagen können eine verborgene Systemnachricht als Einstieg für ChatAgent festlegen. Dann zeigt die Startseite „Neues Gespräch“ und ChatAgent begrüßt den Nutzer nach der Erstellung. Siehe [Einen Einstieg für neue Gespräche festlegen](docs/i18n/de/presets/workflows.md#topic-2).

ChatAgent kann `OpenUI` aktivieren und interaktive Oberflächen während der Markdown-Ausgabe einfügen. Unterstützt sind Diagramme, Tabellen, Formulare, lokale Berechnungen, Filter, Bilder und Karten. Probiere: „Erstelle einen Reisekostenrechner mit einstellbarer Personenzahl und Reisedauer.“ Die Oberfläche wird mit dem Gespräch gespeichert. Eingaben bleiben beim Scrollen und Ausklappen während derselben App-Ausführung erhalten. Siehe [Generative UI unter Android](docs/i18n/de/android/generated-ui.md).

Beim Android-Erststart führt dich die App durch das Hinzufügen eines Anbieters, das Abrufen der Modelle und die Auswahl des Standardmodells. „Ich verstehe das nicht“ kopiert eine Hilfeanfrage für Modelldienste oder Websuche und -abruf. Damit kannst du einen Assistenten nach regional verfügbaren Diensten, Abo- und API-Kosten sowie der Einrichtung gemäß offizieller Anleitung fragen.

Lege unter Anbieter Namen, Protokoll, Adresse und API-Schlüssel fest. Unter Modelle kannst du verfügbare Modelle abrufen, häufig verwendete speichern und Agenten Modelle zuordnen. Unter dem Eingabefeld kannst du die jeweils relevanten Agentenmodelle wechseln. Anbieter werden im DataStore gespeichert, Schlüssel mittels Android Keystore und AES-GCM verschlüsselt. Mit der Dateiauswahl kannst du gewöhnliche Dateien jedes Typs anhängen. Agenten greifen über Asset-URLs darauf zu. Ob Bilder, Audio, PDFs und Videos auch direkt als Medieneingabe an das Modell gehen können, hängt von Modell und Protokoll ab. Die Gesprächsleiste lädt mit Paging 3 vorlagenweise. Standardmäßig ist die Chatliste offen und die Vorlagenliste eingeklappt.

Android verwendet String-Ressourcen, AGP erzeugt die Sprachliste. Die App-Sprache ist in den Systemeinstellungen einzeln wählbar, auf älteren Systemen über AppCompat. RTL und gespiegelte Richtungssymbole werden unterstützt. Die Symbole der Benutzeroberfläche stammen aus einer offiziellen Teilmenge der Google Fonts Material Symbols. Die Vorlage des App-Symbols und die Ressourcen für den plattformspezifischen Export liegen in `assets/branding`.

Die .NET-NativeAOT-Unterstützung für Android/bionic ist experimentell. Plattformadapter bearbeiten Netzwerk- und Browseranfragen von Android und Desktop. Der C#-Kern verwaltet Agentenabläufe, Protokollumsetzung und Speicherung. Geprüft wurden Artefakte für Windows x64, WSL Linux x64 und Android ARM64. Linux- und macOS-Kerne verwenden die jeweiligen NativeAOT-Toolchains.

<a id="topic-10"></a>

## Anbieter

Native Protokolle sind OpenAI Responses, OpenAI Chat Completions, Anthropic Messages, Gemini und Ollama. OpenAI-kompatible Konfigurationen decken DeepSeek, OpenRouter, Groq, Mistral, xAI, Together, Fireworks, SiliconFlow, Alibaba Cloud, Moonshot, Z.ai, Cerebras, SambaNova, Perplexity, NVIDIA, GitHub Models, LM Studio und eigene Endpunkte ab.

In den Android-Anbietereinstellungen und in der Desktop-WebUI gibt es [Vorlagen für Coding Plans, Agent Plans und Modellabonnements](docs/i18n/de/project/provider-plans.md).

Wähle unter Android oder in der Desktop-WebUI unter Einstellungen → Agenten die Modelle für Bild- und Audiobeschreibungen. MiniRP aktiviert Beschreibungen standardmäßig für Medientypen, die das Chatmodell laut Eingabefähigkeiten und Protokoll nicht unterstützt. Sobald ein passendes Beschreibungsmodell ausgewählt ist, erhält das Chatmodell den Beschreibungstext und einen Link zum ursprünglichen Anhang.

Audiobeschreibungen erfassen verständliche Sprache und relevante Geräusche. Nutze Gemini oder einen OpenAI-Chat-Completions-kompatiblen Endpunkt mit Audioeingabe. Bei nötiger Konvertierung kann die Beschreibung auf höchstens die ersten 30 Sekunden begrenzt sein. Das Modell erhält die Zeitspanne.

Sind die Eingabefähigkeiten des Gesprächsmodells unbekannt, sind Beschreibungen standardmäßig aktiv, sobald das entsprechende Beschreibungsmodell eingerichtet ist. Bild- und Audiobeschreibungen lassen sich in den Modelleinstellungen einzeln ausschalten. Die Beschreibungsanfrage enthält nur den betreffenden Anhang und die Beschreibungsanweisung.

Die Kompatibilität hängt von unterstützten Modellen, Werkzeugaufrufen und Denkparametern ab. Protokolltests verwenden lokale Testdaten. Nicht jeder Dienst wurde mit echten Schlüsseln getestet. Plattformspezifische Cloud-Anmeldungen und signierte Authentifizierung werden von der aktuellen Schlüsselkonfiguration nicht abgedeckt.

Websuche unterstützt DeepSeek, Tavily, Exa und Brave Search. Seitenabruf unterstützt DeepSeek, Tavily und Exa. Unter Android und in der WebUI wählst du unter Einstellungen → Such- und Abruf-APIs → Anbieter beide Dienste und Schlüssel. Derselbe Dienstschlüssel kann für Suche und Abruf genutzt werden. DeepSeek verwendet standardmäßig den Schlüssel des gespeicherten Modellanbieters.

Wähle Dienste und Schlüssel in den Rechercheeinstellungen der Desktop-WebUI oder nutze `MINIRP_SEARCH_PROVIDER` und `MINIRP_FETCH_PROVIDER`. Als Schlüssel dienen entsprechend `MINIRP_SEARCH_API_KEY` (DeepSeek), `MINIRP_TAVILY_API_KEY`, `MINIRP_EXA_API_KEY` oder `MINIRP_BRAVE_SEARCH_API_KEY`.

Such- und Abrufschlüssel sind optional. Ist der gewählte Dienst nicht eingerichtet, schlägt er fehl oder liefert er keine Ergebnisse, versucht `realSearch` die [schlüssellose Such-API von Mwmbl](https://developer.mwmbl.org/). Bleiben dort ebenfalls brauchbare Treffer aus, fragt BrowserAgent nacheinander Suchseiten über den vorhandenen lokalen Browser ab. In Festlandchina sind es Baidu und Bing, andernorts Google, DuckDuckGo und Bing. Alle Quellen verwenden dasselbe Ergebnisformat. Die standardmäßige Abrufstrategie greift bei fehlender API auf den lokalen Browser zurück.

<a id="topic-11"></a>

## Websuche und Seitenabruf

`agentic_search` ist in Vorlagen standardmäßig aktiviert. Dann delegiert der Skill `Search` von ChatAgent über `search` und `openUrl` an SearchAgent. EnvAgent, PresetAgent und PluginAgent erhalten ebenfalls nur diese beiden Werkzeuge und verwenden Suche und Webcache ihres jeweiligen Scopes. Bei deaktivierter Option recherchiert ChatAgent mit `SearchFull` selbst. EnvAgent kann Suchhinweise für die aktuelle Welt ergänzen.

`realFetch({ url, backend })` verwendet für alle Strategien dieselbe Werkzeugschnittstelle:

- `api` ruft nur die gewählte Abruf-API auf.
- `local` verwendet ausdrücklich einen temporären BrowserAgent, etwa um eine möglicherweise abgeschnittene Seite erneut abzurufen.
- `api_then_local` verwendet bei API-Fehler, Zeitüberschreitung oder leerem Haupttext den lokalen Browser.
- `auto` verwendet die konfigurierte Standardstrategie.

Fehlt der API ein verlässliches Vollständigkeitsmerkmal, wird `unknown` vermerkt. Die lokale Erfassung hat keine Zeichengrenze für den Haupttext. Der Originaltext wird vollständig archiviert, die bearbeitbare Fassung in `page/markdown` gespeichert. Lange Inhalte lassen sich seitenweise aus der DB lesen. Zusammenfassungen stehen in einem eigenen Feld. Nicht zugängliche eingebettete Frames werden gekennzeichnet, damit die Erfassung nicht fälschlich als vollständig gilt.

Mit `api.Library.read(await api.Storage.getLibrary("research"))` findest du den Recherchecache der Sitzung. Lies die Treffer und bearbeite freigegebene Einträge. SearchAgent übermittelt die Auswahl über `SearchWorkflow`. Zweige und Archive behalten die jeweilige Cacheversion.

BrowserAgent bedient und erfasst die aktuelle Seite mit `Browser`. Abrufaufgaben übermitteln den Haupttext über `BrowserFetchWorkflow`, Ergebnisseitenaufgaben ihre Treffer über `BrowserSearchWorkflow`. Über `SearchFull` kann BrowserAgent konfigurierte APIs oder Caches abfragen. Lokale Seiteninteraktionen übernimmt die aktive Browseraufgabe.

Agenten können mit `api.ContainerFS` / `api.Assets` Sitzungsdateien erstellen und verwalten und sie in Antworten als Markdown-Downloadlinks anbieten. Android-OpenUI-Karten unterstützen ebenfalls Asset-Bilder und Downloadlinks.

Browserwerkzeuge finden Seiteninhalte anhand von Elementreferenzen in Snapshots: `browserNavigate`, `browserSnapshot`, `browserClick`, `browserType`, `browserPressKey`, `browserScroll` und `browserWait`, anschließend `capturePage` / `finishFetch` zur Übermittlung. Desktop verwendet das offizielle Playwright MCP und das C# MCP SDK. Android implementiert dieselbe Plattformschnittstelle mit WebView. Nur festgelegter Erfassungscode führt Seiten-JavaScript aus. Modelle haben kein Werkzeug zur Ausführung von Hostcode.

Quellen zum Design: [Playwright MCP](https://playwright.dev/mcp/introduction), [Snapshots und Referenzen](https://playwright.dev/mcp/snapshots), [agent-browser](https://github.com/vercel-labs/agent-browser), [browser-use](https://docs.browser-use.com/open-source/tools), [Microsoft UFO MCP](https://microsoft.github.io/UFO/mcp/overview/) und [OpenAI-Computer-Use-Treiber](https://developers.openai.com/api/docs/guides/tools-computer-use-sdk-drivers).

<a id="topic-12"></a>

## Kontext und Speicherung

ChatAgent, EnvAgent und SearchAgent haben getrennte Sitzungen und SQLite-Datenbanken unter `conversations/<preset>/<chat>/agents`. Sitzung und DB von PresetAgent liegen unter `preset_sessions/<preset>` und werden von allen Gesprächen der Vorlage geteilt. Die DB eines temporären BrowserAgent liegt im Verzeichnis `fetch` des jeweiligen Gesprächs.

Mit `api.Storage.getLibrary("memory")` erhältst du die Speicheradresse des aktuellen Agenten. Öffne sie mit `api.Library.read(url)`, um auf `notes` zuzugreifen. In `history` ist `messages` schreibgeschützt. Suche Einträge mit `api.Ripgrep.search` und ändere beschreibbare Felder gezielt mit `api.Ripgrep.replace`. Bestätigte Änderungen bleiben bei Abbruch und beim Zurücksetzen von Code Mode erhalten.

Alle Agenten werden angehalten, nützliche Informationen aktiv zu speichern und veraltete Notizen zu aktualisieren. `api.Library.read(await api.Storage.getLibrary("history"))` durchsuchen und lesen Originalnachrichten in der eigenen Sitzung unabhängig vom Modellkontext. Die Komprimierung aktualisiert eine fortlaufende Zusammenfassung von Aufgaben, Fakten, Verweisen und DB-Schlüsseln. Ein angewendeter Hintergrund-Checkpoint ersetzt den gesamten darin erfassten Verlauf und behält später hinzugekommene Nachrichten bei. Die Vordergrundkomprimierung erhält noch nicht verarbeitete Eingaben. Beim Anwenden werden der ersetzte Verlauf und der vorherige Checkpoint archiviert. Weltfortschritt und Suchcache sind je Chat getrennt und werden beim Verzweigen in ihrer jeweiligen Version wiederhergestellt.

Alle Agenten erstellen Anfragen, schätzen Eingaben und komprimieren über denselben Sitzungspfad. Geschätzt werden tatsächlich vom Protokoll gesendete Anweisungen, Nachrichten, Anhänge und Werkzeugdefinitionen. Meldet ein Anbieter Eingabetokens, verwenden Folgeanfragen den noch passenden Basiswert und schätzen nur neue Inhalte. Komprimierung, Verlaufsänderung und Modellwechsel machen den alten Basiswert ungültig. PresetAgent liest die aktuelle Konfiguration mit `api.Storage.getContainer("preset")` → `preset.library`. Vorlagen-Snapshots bleiben im Vorlagenspeicher.

Asynchrone Komprimierung ist standardmäßig aktiv. Bei 70 % des Kontextfensters beginnt die Checkpoint-Erstellung im Hintergrund. Ab 80 % kann ein fertiger Checkpoint angewendet werden, wobei inzwischen eingegangene Nachrichten angefügt werden. Solange der Checkpoint noch erstellt wird, antwortet der Agent standardmäßig bis zu einer Auslastung von 95 % weiter. Synchrone und asynchrone Komprimierung verzweigen von der aktuellen Sitzung, verwenden deren Modell und ergänzen am Ende eine Systemnachricht zur Checkpoint-Erstellung. Die Verzweigung behält den ins Fenster passenden ursprünglichen Nachrichtenpräfix und darf Notizen und Archive schreibgeschützt durchsuchen. Der Checkpoint verweist folgende Agenten auf relevante Fakten und genaue DB-Schlüssel. Ob der Präfix-Cache greift, hängt vom Anbieter ab.

Nach dem Anwenden eines Checkpoints schätzt MiniRP die Auslastung anhand der erhaltenen Inhalte neu. In den Einstellungen des gespeicherten Modells unter Android oder in der Desktop-WebUI kannst du das Kontextfenster verkleinern, die Komprimierungsschwellen ändern und die asynchrone Komprimierung ein- oder ausschalten. Leere das Fensterfeld oder setze es zurück, um die von der Modell-API gemeldete Größe oder ersatzweise den Wert des Anbieters zu verwenden. Die Planung lässt Platz für die Modellausgabe.

Gespräche im alten Python-Format werden automatisch importiert. Die Originale werden im Gesprächsverzeichnis unter `migration/python-v1.json` gesichert. Das alte `world_state.json` bleibt erhalten, Fortschritt und Cache der Vorlage werden beim Import migriert. Die Python-Laufzeit wurde aus dem Hauptzweig entfernt. Der letzte lauffähige Python-Stand ist Git-Commit `24a52c2`.

<a id="topic-13"></a>

### Export und Import

- Öffne oben rechts unter Weitere Optionen die Chateinstellungen, um ein Bild auszuwählen oder das Standardbild wiederherzustellen. Jeder normale Chat und jeder Gruppenchat hat ein eigenes Bild. Die Seitenleiste zeigt den Titel und weitere Listeninformationen. Bilder erscheinen weiterhin bei Nachrichten und in entsprechenden Ansichten.
- In Ensemble-Räumen auf Android und in der Desktop-WebUI zeigen Blasen andere Gruppenchats, in denen du anwesend bist. Ohne Copilot kannst du direkt antworten. Aktiviere unter Android die schwebende Anzeige und erlaube MiniRP, über anderen Apps zu erscheinen. So kannst du dieselben Bedienelemente im Hintergrund nutzen. Dort siehst du alle Gruppenchats, in denen du anwesend bist, oder nur Copilot, wenn du ihn aktiviert hast. Benachrichtigungen für neue Nachrichten kannst du separat einschalten. Dafür ist die Benachrichtigungsberechtigung erforderlich.
- Im Profimodus öffnet ⓘ neben der Verzweigung die Antwortdetails. Die Gesprächsdetails findest du oben rechts. Der Tokenverbrauch summiert alle Modellanfragen. Cache-Treffer zählen zur Eingabe, Denktokens zur Ausgabe. Das Kontextfenster zeigt die Eingabe der letzten Anfrage. Schätzwerte sind gekennzeichnet.
- In gewöhnlichen und Ensemble-Chats unter Android exportiert „Weitere Optionen“ ein JSONL-Transkript. Auf Transkriptseiten von Welt, Vorlage und Plugin-Unteragent übernimmt das die Download-Schaltfläche. Beim Plugin-Unteragenten wird der ausgewählte Lauf exportiert. Läuft eine Antwort oder ein Werkzeug noch, warte den Abschluss ab oder stoppe den Vorgang vor dem Export. Auf dem Desktop verwende `/export-transcript 文件名.jsonl` in der Eingabe des Gesprächs oder Panels.
- JSONL verwendet UTF-8. Die erste Zeile enthält Transkripttyp und Herkunft. Jede weitere enthält eine Nachricht, Denkspur, einen Werkzeugaufruf oder Rückgabewert, eine Karte oder einen Unteragentenstatus. Für Anhänge werden nur Dateiname und Medientyp angegeben. Prüfe Transkripte vor dem Teilen auf private Gespräche.
- Halte in der Android-Chatliste einen Room gedrückt, um ihn zu exportieren. Ein Ensemble-Room enthält dabei alle zugehörigen Chats.
- Halte in der Android-Vorlagenliste eine Vorlage gedrückt, um sie oder einen Spielstand zu exportieren. Die Vorlagendatei enthält Konfiguration und zugehörige Plugins. Ein Spielstand enthält zusätzlich Rooms, Sitzungen, Anhänge, Verzweigungs-Snapshots und Plugin-Daten des Geltungsbereichs.
- Öffne unter Android oder in der Desktop-WebUI die Vorlagenauswahl. Mit „Importieren…“ am unteren Rand kannst du Dateityp oder Anleitung auswählen. Die Desktop-WebUI kann Chatarchive im Format `.minirp-room` direkt importieren.
- Wähle am Desktop eine Vorlage oder einen Room und verwende `/export-room <文件>`, `/export-preset <文件>` oder `/export-save <文件>`. Zur Wiederherstellung dienen `/import-preset <文件>` oder `/import-save <文件>`.

Der Import bewahrt ursprüngliche UUIDs und Plugin-Signaturen. Gleiche Kennung bei widersprüchlichem Inhalt stoppt den Import und erhält die lokalen Daten. Geteilte Spielstände können private Chats und Anhänge enthalten. Anbieterzugangsdaten der App, private Plugin-Signaturschlüssel und unveröffentlichte Entwürfe sind vom Export ausgenommen.

<a id="topic-14"></a>

## Plugins

Android und Desktop verwenden dasselbe signierte Paketformat `.plugin`. Jedes Plugin verwendet sein eigenes V8-Isolate wieder. Das Manifest deklariert Actions, Assets, Skills, Anhänge und Einstellungen. Actions stellen Ereignisse per URL zu. Assets werden als WHATWG-Byteströme gelesen. Paketübergreifende Zugriffe prüfen Sichtbarkeit und Signaturzertifikat. Das integrierte Plugin `base` bietet App-Einstellungen, Anleitung zur Vorlagenerstellung, Open-Source-Lizenzen und Werkzeuge zum Lesen und Bearbeiten von Ressourcen. Agenten erhalten Anhänge und Werkzeugressourcen als Asset-URLs. `Assets` ist für berechtigte Agents standardmäßig aktiv.

[Entwickeln, signieren und installieren](docs/i18n/de/plugins/getting-started.md) · [Vollständige API-Referenz](docs/i18n/de/plugins/README.md) · [Plugin-SDK](sdk/javascript/) · [Beispiel-Plugins](examples/stream-assets/plugin/) · [MIT-Lizenz](LICENSE)

<a id="topic-15"></a>

## Code und Prüfung

Der MiniRP-Kern verwendet .NET 10 und C#. Der Desktop stellt die mitgelieferte React-WebUI über ASP.NET Core bereit. WebUI und Android teilen Übersetzungsressourcen und den OpenUI-Kartenrenderer. Android verwendet Kotlin und Jetpack Compose Material 3 Expressive. Die Hosts rufen denselben NativeAOT-Kern über eine UTF-8-C-ABI auf.

Der [Projektaufbau](docs/i18n/de/project/README.md) beschreibt HarnessCore, Desktop, Android, Tests, SDK und Build-Einstiege.

Der NativeAOT-Kern erzeugt P/Invoke mit `LibraryImport`, verwendet für JSON einen Quellgenerator und für SSE den integrierten .NET-Parser. Die C-ABI verwaltet Sitzungen und Ereignisse mit `mc_create`, `mc_dispatch`, `mc_poll`, `mc_release` und `mc_destroy` und überträgt Rohbytes mit `mc_binary_take` und `mc_binary_write`. Hosts mit Ereignisbenachrichtigung können im Lesethread mit `mc_wait_for_events` warten und die Warteoperation vor dem Zerstören des Kerns mit `mc_stop_waiting_for_events` beenden. Hosts mit dem Run-bezogenen Code-Mode-VM-Protokoll können diese Fähigkeit mit `mc_enable_code_mode_run_vm` registrieren.

```powershell
dotnet run --project tests/MiniRP.Core.Tests
.\apps\android\gradlew.bat -p apps/android :app:connectedDebugAndroidTest
```
