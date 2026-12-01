<a id="topic-1"></a>

# Paketierung, Installation und Debugging

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · [Español](../../es/plugins/packaging.md) · [Français](../../fr/plugins/packaging.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Zertifikat erstellen, Paket bauen und Signatur prüfen

Führe die Befehle im Projektstamm aus. Für die Entwicklung genügt ein lokales Zertifikat. Zur Veröffentlichung kannst du dein eigenes PKCS#12-Zertifikat verwenden. Sollen Plugins Assets mit der Sichtbarkeit `protected` teilen, signiere ihre Pakete mit demselben Zertifikat. Sichere das Zertifikat und den privaten Schlüssel. Zum Aktualisieren eines installierten Pakets wird dasselbe Zertifikat benötigt.

1. Setze `MINIRP_SIGNING_PASSWORD` im aktuellen Terminal. Das Signaturwerkzeug liest das Passwort aus dieser Umgebungsvariablen. Bewahre den Schlüssel außerhalb des Paketverzeichnisses auf. Die `.gitignore` des Repositorys schließt `.keys/` und `.pfx` aus.
2. Bereite die Verzeichnisse vor und erzeuge ein Zertifikat mit privatem Schlüssel. Das folgende Beispiel verwendet PowerShell.

       New-Item -ItemType Directory -Force .keys, artifacts/plugins
       dotnet run --project sdk/MiniRP.Plugin.Tool -- certificate .keys/dev.pfx

3. Baue das Paket und prüfe den Paketnamen und den SHA-256-Fingerabdruck des Zertifikats.

       dotnet run --project sdk/MiniRP.Plugin.Tool -- pack examples/stream-assets/plugin .keys/dev.pfx artifacts/plugins/stream-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- verify artifacts/plugins/stream-example.plugin

Das Paketwerkzeug überschreibt keine vorhandene Ausgabe. Wähle für jeden Build einen neuen Namen oder verschiebe das vorige Paket. Das ZIP darf komprimiert und entpackt jeweils bis zu 128 MiB groß sein und höchstens 256 Einträge enthalten. Die abgesetzte CMS-Signatur liegt in `META-INF/minichat.p7s`. Ihre Eingabe besteht aus UTF-8-Bytes. Erste Zeile ist `MCPLUGIN/2`, gefolgt von nach Namen ordinal aufsteigend sortierten Einträgen. Jede Zeile enthält den hexadezimalen SHA-256-Hash in Großbuchstaben, TAB, den exakten Eintragsnamen und LF, auch am Ende. Der Signatur-Eintrag selbst ist ausgenommen. Das Zertifikat belegt die Identität des Unterzeichners und darf selbstsigniert sein.

Bei einem `.mjs`-Einstieg gehören importierte Dateien an die entsprechenden Stellen im Quellverzeichnis. Ordne Entwurfsdateien den jeweiligen Paketpfaden zu. Jedes Modul ist von der Signatur erfasst. Der Paketbau prüft Manifest und Dateigrenzen. Importe und Ausführung werden beim Debuggen des Entwurfs oder Ausführen des installierten Plugins geprüft. Rufe eine Action auf, die importierten Code verwendet, und prüfe das Ergebnis. Siehe [JavaScript mit mehreren Dateien](getting-started.md#topic-4).

<a id="topic-3"></a>

## Installieren und prüfen

- Wähle unter Android in Einstellungen → Plugins ein signiertes `.plugin` aus. Prüfe in der Installationsbestätigung Paketname, Zertifikatsfingerabdruck, Berechtigungen und Netzwerk-Origins. Nach der Installation kannst du das Beispiel ausführen und die deklarierte Markdown-Seite aus den Einstellungen öffnen.
- Tippe unter Android in Einstellungen → Plugins auf ein Plugin, um dessen Details zu öffnen. Drittanbieter-Plugins lassen sich aktivieren, deaktivieren, in ihrem Vorlagenbereich einschränken, exportieren oder deinstallieren. „Exportieren“ speichert das signierte Originalpaket `.plugin` über die Systemdateiauswahl. Auf dem Desktop gibt es `/plugin-export stream-example stream-example.plugin`. Integrierte Plugins bleiben aktiv und haben kein separates Installationspaket.
- Gib auf dem Desktop `/plugin-install path/to/stream-example.plugin` ein. Mit `/plugins` kannst du das Plugin ansehen, mit `/plugin-run stream-example` ausführen und mit `/plugin-remove stream-example` deinstallieren. Die interaktive Dateiauswahl benötigt eine grafische Sitzung.
- Öffne vor dem Test einen Chat. Das Beispiel erzeugt 1.000.003 Bytes und verarbeitet sie blockweise. Es schreibt die Größe in `stream-example/last-size` der Chat-DB des Plugins. Mit `api.db.get({scope:"chat",key:"stream-example/last-size"})` kannst du sie in einem weiteren Debug-Hook prüfen.
- Zur Migration eines älteren Pakets füge `packageName` hinzu, setze `apiVersion:2`, registriere alle Callbacks zentral in `actions.handlers`, stelle alle Ereignis- und Callback-Deklarationen auf Hook-URLs um und signiere erneut. Die Installations-API akzeptiert signierte v2-Pakete. Bereits installierte ältere Pakete können über einen Kompatibilitätspfad gelesen werden. Alte unsignierte Datenbanken bleiben von der neuen Signaturidentität getrennt.

<a id="topic-4"></a>

## Zugehörige Vorlage

Trage vor dem Signieren eines vorlageneigenen Plugins `presetId` in `manifest.json` ein, mit der kleingeschriebenen UUID der Vorlage als Wert. Bei delegierter Erstellung übernimmt dies der Host. Vorlagen- und Spielstandarchive enthalten die signierten Originalpakete der zugehörigen Vorlage. Der Import prüft die Signaturen erneut. Neu installierte Plugins gelten zunächst nur für diese Vorlage. Die Zugehörigkeit bestimmt den Export, den Geltungsbereich zur Laufzeit verwaltet weiterhin der Host. Bei älteren veröffentlichten Entwürfen lassen sich Zugehörigkeit und Signatur anhand lokaler Bereitstellungsdaten prüfen.

<a id="topic-5"></a>

## Debuggen und veröffentlichen

Nach Aktivierung von `plugin-dev` signiert, prüft und lädt PluginAgent den Entwurf mit `plugin_debug({})`. Um ein Verhalten zu prüfen, übergib die deklarierte Action-URL als `handler` und die vom Handler gelesenen Felder in `event`. Ohne Ereignisname gilt `actions.invoke`. Das zurückgegebene `result` ist das Ergebnis des direkten Handler-Aufrufs. Ereignisse vom Typ `skill.tool` erzeugt der Host beim tatsächlichen Werkzeugaufruf eines Agenten. Dann prüft er Rolle, aktiven Skill und Ressourcenfreigaben. Ausführbare Argumente und Sollwerte stehen unter [Erstmals einen Entwurf bearbeiten](getting-started.md#topic-2).

Gewöhnliches Entwurfs-Debugging stellt `preset` und `session` des aktuellen Aufrufs bereit. Isolierte Einstellungen und Datenbanken sowie projektinterne Ressourcen und Actions sind zugänglich. Karten mit `chat`- oder `room`-Zustand lassen sich in einem `plugin_card_preview`-Aufruf per `handler` initialisieren und anschließend rendern. Echtes Netzwerk, Dateiauswahl, Modelle, Harness und das Zusammenspiel mit anderen Plugins prüfst du nach der Installation am jeweiligen Einstieg.

Ist ein Datenbank-Scope nicht verfügbar, nennt die Rückmeldung den angeforderten Scope und die vom Ereignis bereitgestellten Scopes. Prüfe Actions mit `chat` oder `room` über einen Einstieg, der den benötigten Kontext liefert. Bei Kartentests kann die Vorschau isolierte Chatdaten initialisieren.

<a id="topic-6"></a>

### Ein bereitgestelltes Plugin prüfen

1. Fordert der Auftrag eine Bereitstellung an, rufe `plugin_publish` auf. Übergib bei einem eigenständig ausführbaren Test die am Entwurf geprüften Werte für `handler`, `event` und `expected_result_json`. Der Host prüft den signierten Entwurf mit isolierten Daten und installiert ihn erst nach Erfolg. Ohne `handler` prüft er, ob das Skript geladen werden kann. Updates erhalten bestehende Einstellungen. Prüfe besonders die Verfügbarkeit in der aktuellen Vorlage.

   Lasse beim ersten Aufruf von `plugin_debug` das erwartete Ergebnis weg und prüfe den tatsächlichen Rückgabewert fachlich. Lautet die Rückmeldung `{"ok":true,"result":{"count":2}}`, übergib beim Veröffentlichen `"expected_result_json":"{\"count\":2}"`. Der Host parst das JSON und vergleicht Felder, Typen und Array-Reihenfolge genau. Bestehende Aufrufe können einen JSON-Wert direkt als `expected_result` übergeben. Verwende nur eines der beiden Felder.
2. Wähle einen tatsächlichen Nutzereinstieg und Testdaten. Ist ein Skill für ChatAgent deklariert, bitte die Figur in einem Testchat der Zielvorlage, „Übergabe abgeschlossen“ zu melden und die Zustandskarte zu zeigen. Prüfe Werkzeugspur und Kartentext. Eigene Skills kann PresetAgent aktivieren und einmal aufrufen. Bei Plugins mit `plugin.command` wählst du in den Android-Plugin-Details „Ausführen“ oder gibst am Desktop `/plugin-run <插件短 ID>` ein. Öffne für Einstellungen die entsprechende Seite, wähle für Anhänge einen Testanhang oder löse das zugehörige Host-Ereignis aus.
3. Prüfe das gewünschte Ergebnis. Lies gespeicherten Zustand erneut. Bei einer Agentenbenachrichtigung beobachte die Nachricht beim Empfänger oder die tatsächliche Zustandsänderung. Halte Einstieg, Eingabe, Soll- und Istwert fest. Die Rückmeldung `queued` oder `accepted` bestätigt nur die Einreihung.

Die Veröffentlichung liefert `id`, `packageName`, `enabled`, `scope` und `verification` des Plugins. Nach der Installation wiederholt der Host dieselbe Prüfung mit neuen isolierten Daten. `verification` meldet die tatsächlich getestete `generation` und das Ergebnis. `verification.ok:false` bedeutet, dass die Installation erfolgreich war, die anschließende Prüfung jedoch fehlgeschlagen ist. Mit `plugin_verify` und denselben Argumenten prüfst du die installierte Version erneut. Der Aufruf liest den installierten Code unter denselben Isolationsbedingungen wie beim Debuggen des Entwurfs.

Bei einer Abweichung nennt die Rückmeldung die fehlgeschlagene Phase und fasst Typen und Inhalt des erwarteten und tatsächlichen JSON zusammen. Prüfe Felder, Typen und Array-Reihenfolge. War eine Zeichenfolge erwartet, das Ergebnis aber ein Objekt oder Array, prüfe, ob `expected_result` serialisierten Text erhalten hat. Für die vollständige Anzeige eines sehr langen Ergebnisses rufe `plugin_debug` oder `plugin_verify` mit denselben Argumenten ohne Erwartungsfeld auf.

Die PluginAgent-Sitzung enthält integrierte Plugin-Skills. Gib PresetAgent das Bereitstellungsergebnis und die Testschritte für den echten Einstieg. Eigene Einstiege kann er selbst prüfen. Gehört der Einstieg einer anderen Rolle oder ist eine Aktion im Client nötig, nenne Gespräch oder Ansicht, Handlung und erwartetes Ergebnis. Kennzeichne ausstehende Prüfungen im Bericht. Bei Abweichungen gib den Istwert oder das beobachtete Oberflächenverhalten an denselben PluginAgent zurück, damit er im selben Projekt korrigieren und erneut testen kann.

<a id="topic-7"></a>

### Manuelle Fehlersuche

Prüfe Manifest- und Signaturfehler zuerst mit dem Paketwerkzeug. Teste danach Installation, Hooks, Ressourcenlesen und Abbruch einzeln. Nutze für große Ressourcen bevorzugt `assets.open`, verarbeite sie blockweise und brich den Reader beim Verlassen ab. Speichere aufruf- oder prozessübergreifenden Zustand mit `api.db` und wiederherstellbare Caches in Modulvariablen. Prüfe bei zwei ressourcenteilenden Plugins gleiche Zertifikate, unterschiedliche Zertifikate und private Assets.

Bei Fehlern meldet der Host `plugin_error` mit Plugin-Kurz-ID und Fehlertext. Behandle abgelehnte Promises der Host-API ausdrücklich im Callback. Hooks und Ressourcenerzeugung desselben Plugins können verschachtelt ablaufen. Beachte beim Aktualisieren gemeinsamer Zustände die Reihenfolge über `await` hinweg. Dokumentiere bei Updates und zur Reproduktion die SDK-API-Version, den Paketnamen, Zertifikatsfingerabdruck und die betreffenden Hook-URLs.
