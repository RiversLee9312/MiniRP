<a id="topic-1"></a>

# Paketierung, Installation und Debugging

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · [Español](../../es/plugins/packaging.md) · [Français](../../fr/plugins/packaging.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Zertifikat erstellen, Paket bauen und Signatur prüfen

Führe die Befehle im Projektstamm aus. Verwende für Entwicklung ein lokales Zertifikat, für Releases dein eigenes PKCS#12-Zertifikat. Für gemeinsame `protected`-Assets setze in den Manifesten dieselbe groupId und signiere mit demselben Zertifikat. Sichere Zertifikat und privaten Schlüssel; Updates benötigen dasselbe Zertifikat.

Unter macOS ARM64 lädt das Paketierungswerkzeug PFX-Dateien im Arbeitsspeicher. Verwende eine PFX-Datei mit nur dem vorgesehenen privaten Signaturschlüssel. Sie darf die vollständige Zertifikatskette enthalten. Mehrere Signaturidentitäten werden abgelehnt, damit bei Updates das richtige Zertifikat verwendet wird.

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

- Öffne unter Android oder in der Desktop-WebUI Einstellungen → Plugins und wähle eine signierte `.plugin`-Datei aus. Prüfe Paketname, Signaturfingerabdruck, Rechte und erlaubte Netzwerk-Origins, bevor du die Installation bestätigst.
- In den Details eines Drittanbieter-Plugins kannst du es aktivieren oder deaktivieren, den Vorlagenbereich anpassen, das signierte Original exportieren oder es deinstallieren. Eingebaute Plugins bleiben aktiv und haben kein separates Paket. Deklariert ein in der aktuellen Vorlage aktives Plugin einen Ausführungseinstieg, wähle in seinen Details „Ausführen“. Dort stehen auch deklarierte Einstellungen und Markdown-Seiten bereit.
- `stream-example` → `sizes.library` → `sizes` → `api.environment.chat + "/last-size"`
- Verwende beim Migrieren eines alten Pakets `manifest.library` und behalte Paketname, Kurz-ID und Zertifikat bei. Aktualisiere Skills und Dokumentation gemäß der [Migrationsanleitung](foundations.md) und signiere das Paket erneut. Alte unsignierte Datenbanken bleiben getrennt von signierten Paketidentitäten.

<a id="topic-4"></a>

## Zugehörige Vorlage

Trage vor dem Signieren eines vorlageneigenen Plugins `presetId` in `manifest.library` ein, mit der kleingeschriebenen UUID der Vorlage als Wert. Bei delegierter Erstellung übernimmt dies der Host. Vorlagen- und Spielstandarchive enthalten die signierten Originalpakete der zugehörigen Vorlage. Der Import prüft die Signaturen erneut. Neu installierte Plugins gelten zunächst nur für diese Vorlage. Die Zugehörigkeit bestimmt den Export, den Geltungsbereich zur Laufzeit verwaltet weiterhin der Host. Bei älteren veröffentlichten Entwürfen lassen sich Zugehörigkeit und Signatur anhand lokaler Bereitstellungsdaten prüfen.

<a id="topic-5"></a>

## Debuggen und veröffentlichen

Nach Aktivierung von `PluginDev` signiert, prüft und lädt PluginAgent den Entwurf mit `await (await api.Skills.open("PluginDev")).pluginDebug({})`. Zum Testen eines internen Handlers übergib die im Entwurf deklarierte Hook-URL als `handler` und die nötigen Felder in `event`. Das Standardereignis ist `actions.invoke`. `result` enthält das Ergebnis des direkten Aufrufs. Prüfe einen Dienst durch einen Stub-Aufruf aus einem zugelassenen Plugin oder aktiviere den Skill mit einer passenden Agent-Rolle und rufe ihn im Code Mode auf. Siehe [Erstmals einen Entwurf bearbeiten](getting-started.md#topic-2).

Der optionale `handler` eines Debug-Aufrufs ist eine HookURL eines im eigenen Paket deklarierten Handlers. Verwende `parseURL("minirp://hooks/<owner>/<handler>", "hook")` mit tatsächlichem Paketnamen und Handler-ID oder ein bereits erhaltenes entsprechendes HookURL-Objekt. Der Host setzt `event.url` des Debug-Ereignisses als HookURL-Objekt.

Gewöhnliches Entwurfs-Debugging stellt `preset` und `session` des aktuellen Aufrufs bereit. Isolierte Einstellungen und Datenbanken sowie projektinterne Ressourcen und Actions sind zugänglich. Karten mit `chat`- oder `room`-Zustand lassen sich in einem `api.OpenUI.preview`-Aufruf per `handler` initialisieren und anschließend rendern. Echtes Netzwerk, Dateiauswahl, Modelle, Harness und das Zusammenspiel mit anderen Plugins prüfst du nach der Installation am jeweiligen Einstieg.

Nach erfolgreicher Aufnahme kann `api.OpenUI.preview` die `assetUrl` der PNG-Datei zurückgeben. Öffne die Datei mit `api.Assets.openRead` und schließe sie nach dem Lesen.

Ist ein Datenbank-Scope nicht verfügbar, nennt die Rückmeldung den angeforderten Scope und die vom Ereignis bereitgestellten Scopes. Prüfe Actions mit `chat` oder `room` über einen Einstieg, der den benötigten Kontext liefert. Bei Kartentests kann die Vorschau isolierte Chatdaten initialisieren.

<a id="topic-6"></a>

### Ein bereitgestelltes Plugin prüfen

1. Fordert der Auftrag eine Bereitstellung an, rufe `pluginPublish` auf. Übergib bei einem eigenständig ausführbaren Test die am Entwurf geprüften Werte für `handler`, `event` und `expectedResultJson`. Der Host prüft den signierten Entwurf mit isolierten Daten und installiert ihn erst nach Erfolg. Ohne `handler` prüft er, ob das Skript geladen werden kann. Updates erhalten bestehende Einstellungen. Prüfe besonders die Verfügbarkeit in der aktuellen Vorlage.

   Lasse beim ersten Aufruf von `pluginDebug` das erwartete Ergebnis weg und prüfe den tatsächlichen Rückgabewert fachlich. Lautet die Rückmeldung `{"ok":true,"result":{"count":2}}`, übergib beim Veröffentlichen `"expectedResultJson":"{\"count\":2}"`. Der Host parst das JSON und vergleicht Felder, Typen und Array-Reihenfolge genau. Bestehende Aufrufe können einen JSON-Wert direkt als `expectedResult` übergeben. Verwende nur eines der beiden Felder.
2. Wähle einen tatsächlichen Nutzereinstieg und Testdaten. Ist ein Skill für ChatAgent deklariert, bitte die Figur in einem Testchat der Zielvorlage, „Übergabe abgeschlossen“ zu melden und die Zustandskarte zu zeigen. Prüfe Werkzeugspur und Kartentext. Eigene Skills kann PresetAgent aktivieren und einmal aufrufen. Ein Plugin mit `plugin.command` lässt sich auf Android und in der Desktop-WebUI über „Ausführen“ in den Plugin-Details testen. Öffne für Einstellungen die entsprechende Seite, wähle für Anhänge einen Testanhang oder löse das zugehörige Host-Ereignis aus.
3. Prüfe das gewünschte Ergebnis. Lies gespeicherten Zustand erneut. Bei einer Agentenbenachrichtigung beobachte die Nachricht beim Empfänger oder die tatsächliche Zustandsänderung. Halte Einstieg, Eingabe, Soll- und Istwert fest. Die Rückmeldung `queued` oder `accepted` bestätigt nur die Einreihung.

Die Veröffentlichung liefert `id`, `packageName`, `enabled`, `scope` und `verification` des Plugins. Nach der Installation wiederholt der Host dieselbe Prüfung mit neuen isolierten Daten. `verification` meldet die tatsächlich getestete `generation` und das Ergebnis. `verification.ok:false` bedeutet, dass die Installation erfolgreich war, die anschließende Prüfung jedoch fehlgeschlagen ist. Mit `pluginVerify` und denselben Argumenten prüfst du die installierte Version erneut. Der Aufruf liest den installierten Code unter denselben Isolationsbedingungen wie beim Debuggen des Entwurfs.

Bei einer Abweichung nennt die Rückmeldung die fehlgeschlagene Phase und fasst Typen und Inhalt des erwarteten und tatsächlichen JSON zusammen. Prüfe Felder, Typen und Array-Reihenfolge. War eine Zeichenfolge erwartet, das Ergebnis aber ein Objekt oder Array, prüfe, ob `expectedResult` serialisierten Text erhalten hat. Für die vollständige Anzeige eines sehr langen Ergebnisses rufe `pluginDebug` oder `pluginVerify` mit denselben Argumenten ohne Erwartungsfeld auf.

Die PluginAgent-Sitzung enthält integrierte Plugin-Skills. Gib PresetAgent das Bereitstellungsergebnis und die Testschritte für den echten Einstieg. Eigene Einstiege kann er selbst prüfen. Gehört der Einstieg einer anderen Rolle oder ist eine Aktion im Client nötig, nenne Gespräch oder Ansicht, Handlung und erwartetes Ergebnis. Kennzeichne ausstehende Prüfungen im Bericht. Bei Abweichungen gib den Istwert oder das beobachtete Oberflächenverhalten an denselben PluginAgent zurück, damit er im selben Projekt korrigieren und erneut testen kann.

<a id="topic-7"></a>

### Manuelle Fehlersuche

Prüfe Manifest- und Signaturfehler zuerst mit dem Paketwerkzeug. Teste danach Installation, Hooks, Ressourcenlesen und Abbruch einzeln. Nutze für große Ressourcen bevorzugt `api.Assets.openRead`, verarbeite sie blockweise und brich den Reader beim Verlassen ab. Speichere aufruf- oder prozessübergreifenden Zustand mit `api.Library` und wiederherstellbare Caches in Modulvariablen. Prüfe bei zwei ressourcenteilenden Plugins gleiche Zertifikate, unterschiedliche Zertifikate und private Assets.

Bei Fehlern meldet der Host `plugin_error` mit Plugin-Kurz-ID und Fehlertext. Behandle abgelehnte Promises der Host-API ausdrücklich im Callback. Hooks und Ressourcenerzeugung desselben Plugins können verschachtelt ablaufen. Beachte beim Aktualisieren gemeinsamer Zustände die Reihenfolge über `await` hinweg. Dokumentiere bei Updates und zur Reproduktion die SDK-API-Version, den Paketnamen, Zertifikatsfingerabdruck und die betreffenden Hook-URLs.
