<a id="topic-1"></a>

# Laufzeit, Manifest und Ereignisse

Promises der Plugin-Actions und von Code Mode bleiben in derselben Execution. Der Host hält den `AbortController` und liefert dessen `AbortSignal` über das schreibgeschützte `api.Harness.signal`. C# erhält `CancellationToken`. Eine gewöhnliche Action liefert `Promise<Result>`. Fortschritts-Actions verwenden `async *` und die Dienstsignatur `AsyncIterable<Progress>`. Der Host zieht und validiert jedes Element auf Anforderung. Standard-Lebenszyklus-Hooks sind schreibgeschützte `onXxx`-Felder. Paketinterne Callbacks verwenden `{handler}`.

Strukturierte URLs in API und Manifest verwenden `{type, href}`. Nutze bevorzugt das URL-Objekt aus der API. Im SDK prüft `parseURL(text, type)` eine Text-URL. Chatinhalte, Markdown-Links und Befehlstext bleiben Text. Der Host prüft die Ressourcenrechte gesondert. Das signierte Manifest enthält `skillContractVersion: 3`.

<!-- doc-languages -->
[简体中文](../../../plugins/runtime.md) · [繁體中文](../../zh-TW/plugins/runtime.md) · [English](../../en/plugins/runtime.md) · [日本語](../../ja/plugins/runtime.md) · [한국어](../../ko/plugins/runtime.md) · [Español](../../es/plugins/runtime.md) · [Français](../../fr/plugins/runtime.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Lebenszyklus und Ausführung

Das integrierte Plugin `base` wird mit MiniRP ausgeliefert und stellt App-Einstellungen, den Einstieg zur Vorlagenerstellung und die Seite für Open-Source-Lizenzen bereit.

- Beim Start lädt der Host installierte Pakete, prüft Signaturen und stellt aktivierten Plugins `app.ready` zu. Integrierte Plugins haben reservierte Identitäten. Aktivierte Plugins erhalten `plugin.enabled` nach manueller Installation, Aktualisierung, Veröffentlichung durch PresetAgent über `PluginDev` sowie beim erneuten Aktivieren. Das Ereignis nutzt den Kontext der aktuellen Vorlage, sofern zulässig. Fehlt einem eingeschränkten Plugin der passende Kontext, verwendet der Host eine erlaubte Vorlage. Bei leerem Scope kann das Aktivierungsereignis ohne Arbeitsbereichszugriff laufen. Deaktivieren, Aktualisieren oder Deinstallieren bricht Aufrufe der alten Instanz ab, schließt ihre Asset-Handles und lehnt ausstehende Harness-Schreibzugriffe ab. Gespeicherte Daten bleiben nach Paketname und Zertifikatsfingerabdruck erhalten. Der Host merkt sich den deaktivierten Zustand. Das signierte Paket bleibt exportierbar. Einen Deinstallations-Hook gibt es derzeit nicht.
- Jedes geladene Plugin erhält bei Bedarf ein V8-Isolate. Bei dessen Initialisierung läuft das Einstiegsskript einmal und definiert `globalThis.handlers`. Globale Caches und Speicherzustand sind innerhalb des Isolates wiederverwendbar und gehen bei Update, Deinstallation, App-Ende oder fehlerbedingter Neuerstellung verloren.
- Jedes Plugin hat eine eigene begrenzte Ereigniswarteschlange. Gewöhnliche Hooks und Actions laufen in Einreihungsreihenfolge. Auf Skill-Werkzeuge, Anhangverarbeitung und dynamische Ressourcen wartet der jeweilige Aufrufer. Sie können sich im selben Isolate mit Hooks abwechseln. Jeder Aufruf hat eigene Argumente, Umgebung und offene Promises. Einzelne V8-Schritte laufen in einem Thread. An `await`-Grenzen können sich Aufrufe verzahnen.
- V8-Schritte und Host-I/O laufen im Hintergrund. Wartet ein Plugin auf Modell, Dateiauswahl oder Netzwerk, erhalten andere weiterhin Ereignisse. Dynamische Ressourcen werden beim ersten Abruf ausgeführt. Offene Asset-Handles verfallen nach fünf Minuten. Für jeden V8-Schritt und JS-Bereinigungsschritt gilt ein Zeitlimit von zwei Sekunden. Bei abgebrochener Host-I/O räumt der Host den zugehörigen Aufruf auf. Wird ein Isolate unterbrochen, überschreitet das Zeitlimit oder scheitert die Bereinigung, schließt es der Host und lädt beim nächsten Aufruf den Einstieg neu. Andere Isolates laufen weiter. Die Warteschlange fasst 128 Einträge. Statische Hook-Abonnements reservieren vor dem Veröffentlichen Warteschlangenplatz; ist sie voll, schlägt die Veröffentlichung fehl, statt still zu überspringen. Gestreamte Host-Ereignisse können bei voller Warteschlange weiterhin entfallen, Actions erhalten eine ausdrückliche Annahmebestätigung.
- JavaScript basiert auf ECMAScript 2022. Der Host bietet WHATWG Streams sowie natives `Uint8Array`, `ArrayBuffer`, `DataView` und Promise. Die eingebettete V8-Laufzeit stellt die hier dokumentierten Fähigkeiten bereit. Für HTTP, Dateiauswahl, Modelle und Persistenz gibt es eigene Host-APIs.

<a id="topic-3"></a>

### Web Crypto

Plugins können globales `crypto` auch bei synchroner Initialisierung des Einstiegsskripts direkt verwenden. Zufallszahlen und Kryptografie benötigen keine zusätzliche Manifestberechtigung.

- `crypto.getRandomValues(view)` füllt ein ganzzahliges TypedArray synchron aus der sicheren Zufallsquelle der Plattform und liefert dieselbe Ansicht zurück. Grenze: 65.536 Bytes pro Aufruf.
- `crypto.randomUUID()` liefert synchron eine zufällige UUID der Version 4.
- `crypto.subtle` bietet asynchrone Hashes, Schlüsselerzeugung, Import und Export, Ver- und Entschlüsselung, Signieren und Prüfen, Schlüsselableitung sowie Ein- und Auspacken von Schlüsseln. Der Desktop verwendet den mitgelieferten Node.js-Anbieter, Android die Web-Crypto-Implementierung der System-WebView. Algorithmen und experimentelle Erweiterungen hängen vom Anbieter ab. Siehe [Web-Crypto-Spezifikation](https://www.w3.org/TR/webcrypto/) und [Algorithmustabelle von Node.js](https://nodejs.org/dist/latest-v24.x/docs/api/webcrypto.html).

`CryptoKey` bleibt in späteren Aufrufen desselben Plugin-Isolates nutzbar. Nur exportierbare Schlüssel lassen sich mit `exportKey` zur Speicherung ausgeben. Bei Deinstallation, Deaktivierung oder Neuerstellung der Laufzeit werden Speicherschlüssel mit dem Isolate freigegeben. TypeScript-Projekte erhalten mit der Typbibliothek `DOM` die Standardtypen `Crypto` und `CryptoKey`.

```js
const bytes = Uint8Array.of(97, 98, 99);
const digest = await crypto.subtle.digest("SHA-256", bytes);
const nonce = crypto.getRandomValues(new Uint8Array(12));
```

<a id="topic-4"></a>

## Manifest

`manifest.library` liegt schreibgeschützt und UTF-8-codiert im ZIP-Stamm und ist durch die Paketsignatur abgedeckt. Siehe [Beispielmanifest](../../../../examples/stream-assets/plugin/manifest.jsonl).

| Feld | Typ und Bedeutung |
| --- | --- |
| `id` | Kurz-ID für Host-Oberfläche, Plugin-Befehle und Präfixe von Skill-Werkzeugen. Beginnt mit einem Kleinbuchstaben und erlaubt Kleinbuchstaben, Ziffern, Bindestriche und Unterstriche, maximal 48 Zeichen. |
| `packageName` | Umgekehrter Domänenname für URLs und Signaturidentität, etwa `com.example.notes`. Jeder Abschnitt beginnt mit einem Kleinbuchstaben und erlaubt Kleinbuchstaben, Ziffern und Unterstriche. Maximale Gesamtlänge 150 Zeichen. `minirp.*` und das frühere Präfix `minichat.*` sind reserviert. |
| `name` | Bei der Installation angezeigter Name, 1–120 Zeichen. |
| `apiVersion` | Version des Host-Vertrags, derzeit `2`. |
| `entry` | UTF-8-Pfad zum Einstieg im ZIP. `.js` ist ein einzelnes Skript bis 2 MiB. `.mjs` ist ein ES-Modul-Einstieg. Paketinterne Dateien mit `.js` und `.mjs` dürfen zusammen höchstens 2 MiB umfassen. |
| `permissions` | `harness.read`, `harness.write`, `http`, `model`, `picker`, `secrets`, `workspace.execute` |
| `network` | Für HTTP-Zugriff die genauen HTTP(S)-Origins aufführen, etwa `{type:"web", href:"https://example.com/"}`. Pfade, Wildcards und automatische Weiterleitungen gewähren keine Freigabe. |
| `actions` | `services` registriert typisierte Dienste, die Skills exportieren. `subscriptions` ordnet Hook-Abonnement-URLs einer lokalen Action `{service, method}` zu. Ältere Manifeste verwenden `handlers` für Handler-Bindungen und `events` für Ereignisquellen. |
| `hooks` | Ältere Bindungen für Host-Ereignisse. Lies Skill-Hooks als Felder am Stub des zuständigen Dienstes. |
| `roomLoading` | Optional. Deklariert Höchstwerte für den Vorbereitungsfortschritt von Ensemble-Figuren. |
| `assets` | Liste der Ressourcendeklarationen, siehe Assets. |
| `skills` | Liste der Agenten-Skill-Deklarationen, siehe Skills. |
| `stateEntries` | Deklarationen strukturierter Plugin-Zustände, die über Rollen-Skills als schreibgeschützte Einträge in die Sitzungs-DB projiziert werden können. |
| `cards` | Von Agenten referenzierbare OpenUI-Karten. |
| `attachments` | Liste der Deklarationen von Anhangtypen. |
| `settings` | Liste der Einstellungsknoten. |
| `i18n` | Optional. Überschreibt deklarierte übersetzbare Manifesttexte je Sprache. |

Der Host ruft lokale Callbacks mit `handlers[exportName](event, api)` auf. Sie können ein Promise zurückgeben. Zu den lokalen Registrierungen zählen die Verarbeitung von Anhängen und dynamischen Assets. Statische Abonnements rufen eine typisierte Action eines Skills im Empfängerpaket auf.

Im älteren `actions.handlers` verweist eine Handler-ID wie `show-count` auf ihren JavaScript-Namen in `globalThis.handlers`, etwa `showCount`. Der Name umfasst höchstens 64 ASCII-Buchstaben, Ziffern, `_` oder `$`. Der Handler erhält `api` als zweites Argument. Typisierte Dienste und Hook-Felder sind unter [Plugins und Skills](foundations.md) beschrieben.

Module werden im jeweiligen Isolate nach Paketpfad geladen. Jede Datei wird je Isolate einmal ausgewertet, der Einstieg registriert Callbacks in `globalThis.handlers`. Verwende statisches `import` und `export` und verweise mit `./` oder `../` auf `.js`- oder `.mjs`-Dateien desselben signierten Pakets. Behalte Endungen und Groß- und Kleinschreibung bei. Externe Abhängigkeiten können lokal eingebündelt werden. Die Modulebene dient zur synchronen Initialisierung, asynchrone Host-APIs gehören in Callbacks. Siehe [JavaScript mit mehreren Dateien](getting-started.md#topic-4).

`api.environment` ist ein schreibgeschützter Snapshot zum Aufrufzeitpunkt. Er kann `locale`, `session`, `room`, `chat`, `preset`, `agent` und im Ensemble die Figur `participant` enthalten. Felder ohne Kontext können `null` sein oder fehlen. Etwa hat `app.ready` keine Sitzung. In gewöhnlichen Gesprächen teilen Chat und Room eine UUID. Im Ensemble gehört die Env-Sitzung zum Room. Dort liegen auch Chat- und Search-Sitzungen jeder Figur. `chat` des Ereignisses bezeichnet hingegen den Chat der aktuellen Interaktion. Preset-Sitzungen werden pro Vorlage geteilt, Fetch- und temporäre Sitzungen je Aufgabe angelegt. Siehe [Datenbank und Zustand](state.md) zu den Geltungsbereichen.

Nutzer konfigurieren den Vorlagenbereich in der Plugin-Verwaltung. Drittanbieter-Plugins gelten standardmäßig für alle Vorlagen. Man kann sie auf ausgewählte Vorlagen beschränken oder ausgewählte Vorlagen ausschließen. Im Einschlussmodus entfallen Ereignisse ohne Vorlagenkontext. Der Ausschlussmodus empfängt diese weiterhin. Integrierte Plugins gelten stets global. Der Host speichert die Konfiguration. Signierte Pakete und ihr `manifest.library` bleiben schreibgeschützt.

Der Scope gilt für Ereignisse, Skills, Anhänge, Einstellungen sowie über URLs aufgerufene Hooks und Assets. Explizite Zielvorlagen in Harness-Aufrufen werden ebenfalls geprüft. `api.Storage.getLibrary("sessions", {view: "presets"})` liefert Seiten innerhalb des Scopes. Beim Löschen einer Vorlage erweitert sich der Plugin-Scope nicht automatisch.

<a id="topic-5"></a>

### Vorbereitungsfortschritt im Ensemble

Trage die folgende Konfiguration ins signierte Manifest ein. Schlüssel sind Figuren-IDs der Vorlage. Jeder Wert ist ein ganzzahliger Höchstwert für den bei null beginnenden Fortschritt dieser Figur.

```json
{
  "roomLoading": {
    "progress": { "ada": 7, "bryn": 10 }
  }
}
```

Beim Öffnen eines Ensemble-Raums liest der Host die Manifeste aktivierter Plugins für diese Vorlage. Berücksichtigt werden nur vorhandene Figuren. Höchstwerte mehrerer Plugins für dieselbe Figur werden addiert. Jede Figur meldet mit `api.RoomLoading.roomProgress({progress})` ausschließlich ihren eigenen Rundenfortschritt. Werte dürfen gleich bleiben oder steigen. Das Melden des Höchstwerts schließt die Vorbereitung ab. Figuren ohne angegebenen Höchstwert melden mit `api.RoomLoading.roomProgress({percent})` bis zu 100. Die Figuren entscheiden selbst, wann sie ihren Fortschritt melden. Gibt die Vorlage eine Eröffnung vor, schließen sie diese vor der Meldung des Höchstwerts ab. Der Room-Fortschritt ist die Summe der gemeldeten Werte geteilt durch die Summe der Höchstwerte. Melden Ada 3 und Bryn 5, ergibt sich im Beispiel der Raumfortschritt `(3 + 5) / 17`.

Bei gültigen Deklarationen bestätigen auch nicht deklarierte Figuren ihre Bereitschaft. Der Raum öffnet, wenn alle bereit und die Einstiege abgeschlossen sind. Ohne passende Deklaration werden Figuren und Einstiege weiterhin gleich gewichtet.

<a id="topic-6"></a>

## Lokalisierung

Belasse Ausgangstexte im Manifest und speichere Übersetzungen in `i18n.locales`. Jeder Eintrag verwendet einen groß-/kleinschreibungssensitiven RFC-6901-JSON-Pointer mit Array-Indizes ab null. In Pfadsegmenten steht `~1` für einen Schrägstrich und `~0` für eine Tilde. Der folgende Ausschnitt stammt aus dem [Beispiel zum Raumdienststatus](../../../../examples/room-status/plugin/manifest.jsonl).

```json
{
  "i18n": {
    "defaultLocale": "en",
    "locales": {
      "zh-Hans": {
        "/name": "房间值班状态",
        "/settings/0/title": "房间值班状态",
        "/settings/0/items/0/markdown": "记录每个房间最近一次核实的值班状态。",
        "/cards/0/title": "值班状态"
      }
    }
  }
}
```

Der Host akzeptiert nur Pointer auf bestehende Zeichenfolgenfelder. `i18n.locales` muss mindestens ein nicht leeres Wörterbuch enthalten. Jede Übersetzung muss mehr als Leerraum enthalten und die Längengrenze des Zielfelds einhalten. Unterstützt werden folgende Felder.

- `name` und `description` auf oberster Ebene.
- `name` und `description` bei Anhangtypen, `title` und einzelne Texte in `labels` bei Karten sowie `description` bei Zustandseinträgen.
- `title`, `description` und eingebettetes `markdown` auf jeder Einstellungsebene sowie `title` bei Optionen.
- `title`, `description` und `instructions` bei Skills, `title` und `description` bei Werkzeugen sowie `title`, `description` und `markdownDescription` auf allen Unterebenen des JSON-Schemas der Werkzeugargumente. Beispielsweise übersetzt `/skills/0/display/report/title` den Anzeigenamen des ersten Werkzeugs.

Bezeichner, Berechtigungen, URLs, Optionswerte, Schemaeinschränkungen, Programme und eigenständige Asset-Inhalte behalten ihre Manifestwerte. Referenziere in [OpenUI-Karten](state.md#topic-4) die Felder `$title` und `$labels` oder schreibe Laufzeitübersetzungen in die Kartendaten.

Sprachkennungen folgen BCP 47 (bis 128 Zeichen), der Vergleich ignoriert Groß- und Kleinschreibung. Für jedes Feld werden der angeforderte vollständige Tag und seine Eltern, MiniRP-Sprachaliase, `defaultLocale` und dessen Eltern sowie schließlich der Manifest-Ausgangstext versucht. Beispielsweise können `zh-TW`, `zh-HK` und `zh-MO` auf `zh-Hant` zurückfallen, `zh-CN` und `zh` auf `zh-Hans` sowie `pt-PT` und `pt` auf `pt-BR`. Bei chinesischen Tags hat eine explizite Angabe für vereinfachte oder traditionelle Schrift Vorrang. Bei Erweiterungen versucht `en-US-u-ca-gregory` nacheinander `en-US-u-ca`, `en-US` und `en`. Eine fehlende oder ungültige Anforderung beginnt mit der Standardsprache. Enthält ein Knoten noch die alte `titles`-Zuordnung, verwendet der Host zuerst einen passenden Einstellungstitel im neuen Wörterbuch und prüft danach wie bisher `titles` und den Ausgangstitel. Ein Sprachwechsel löst die Texte erneut auf, ohne das signierte Manifest zu ändern.

<a id="topic-7"></a>

### Texte in Handlern übersetzen

Lies die Sprache bei jedem Callback aus `api.environment.locale`. Einstellungen und Actions verwenden die Oberflächensprache des Hosts. Agentenaufrufe bevorzugen die Sprache der aktuellen Runde, dann die zuletzt gespeicherte Sitzungs- oder Oberflächensprache und schließlich Englisch. Bei Startereignissen und älteren Hosts kann die Sprache fehlen oder leer sein. Wörterbücher können im Isolate verbleiben. Ermittle die Übersetzung jeweils beim Textzugriff.

Nutze `defineI18n` des JavaScript-SDKs für zur Laufzeit erzeugte Benachrichtigungen, Fehler und Kartentexte. Bündele das SDK mit dem Anwendungscode. `getLocale(api, fallback?)` liest die aktuelle Callback-Sprache und verwendet bei fehlendem oder ungültigem Wert den angegebenen Ersatz, sonst Englisch. Beim Erzeugen des Manifests erstellt `localePointer("cards", 0, "labels", "status")` Übersetzungspfade mit korrekter Maskierung.

```js
import { defineI18n, getLocale } from "@minirp/plugin-sdk";

const t = defineI18n({
    defaultLocale: "en",
    locales: {
        en: { progress: "{1} of {2} rooms checked" },
        "zh-Hans": { progress: "共 {2} 个房间，已检查 {1} 个" },
    },
});

globalThis.handlers = {
    async report(event, api) {
        return { message: t(getLocale(api), "progress", 2, 5) };
    },
};
```

Zur Laufzeit gilt dieselbe Sprachreihenfolge für jeden Schlüssel einzeln. Fehlende oder leere Übersetzungen führen zur nächsten Variante, zuletzt zum Ausgangstext im optionalen Wörterbuch `source` oder zum Schlüssel selbst. Leere oder nur aus Leerraum bestehende Schlüssel ergeben eine leere Zeichenfolge. Nummerierte Platzhalter beginnen bei `{1}` und dürfen umgeordnet oder wiederholt werden. Fehlende Argumente, `null` und `undefined` erhalten den zugehörigen Platzhalter. Zahlen und boolesche Werte werden als Zeichenfolgen eingefügt. Eingefügter Text bleibt unverändert. Maskiere ihn beim Einbetten des Ergebnisses in HTML, Markdown oder OpenUI-Code passend zum Zielformat.

<a id="topic-8"></a>

## Host-Ereignisse

Alle Host-Ereignisse enthalten `name`. Ausführliche Nutzdaten etwa für Chats oder Werkzeuge erfordern `harness.read`. Ohne Berechtigung bleiben Name und Umgebung verfügbar. Reservierte App-Berechtigungen und Ereignisse dienen integrierten Erweiterungen.

| Name | Auslöser und wesentliche Nutzdaten |
| --- | --- |
| `onAppReady` | Plugin geladen, ohne Chatkontext. |
| `onPluginEnabled` | Aktiviertes Paket erfolgreich installiert oder aktualisiert oder vom Nutzer erneut aktiviert. |
| `onPluginCommand` | Der Nutzer wählt unter Android oder in der Desktop-WebUI „Ausführen“ in den Plugin-Details. |
| `onChatLoaded` | Ein gewöhnlicher Chat oder ein Chat im Ensemble-Room wird geöffnet. Im Ensemble sind `room`, `chat` und `preset` enthalten. |
| `onRoomLoaded` | Der Ensemble-Room ist bereit, seine Szenen sind zugänglich. Liefert `room`, `preset`, `chats` und `config`. |
| `onChatChanged` | Startseite geöffnet oder Vorlage gewechselt, `preset` und `config`. |
| `onChatTitle` | Titel erzeugt oder aktualisiert, `id` und `name`. |
| `onRoomTitle` | Titel eines Ensemble-Rooms erzeugt oder aktualisiert, `id`, `preset` und `name`. |
| `onLibraryChanged` | Sitzungs- oder Vorlagenverzeichnis geändert, möglicherweise mit `preset`. |
| `onPresetChanged` | Konfiguration der aktuellen Vorlage geändert, `config`. |
| `onPresetCreated` | Nach Anlegen einer Vorlage. Die Umgebung enthält die neue Vorlagen-ID. Mit `harness.read` sind auch `preset` und `title` lesbar. |
| `onMessageUser` | Nutzernachricht geschrieben, `agent`, `block` und `text`. Kann Checkpoint oder Anhänge enthalten. |
| `onMessageSystem` | Systemnachricht geschrieben, `agent`, `block` und `text`. |
| `onMessageCompleted` | Agent hat eine Antwort abgeschlossen, `agent` und `text`. |
| `onTurnStarted` | Modellanfrage gestartet, `agent` und `block`. |
| `onTurnDelta` | Textzuwachs im Stream, `block` und `text`. |
| `onTurnFinished` | Modellanfrage beendet, `agent`, `block` und `interrupted`. |
| `onTurnCancelled` | Arbeitsbereichsvorgang abgebrochen, optional `request`. |
| `onToolStarted` | Werkzeugausführung gestartet, `agent`, `block`, `name` (Ereignisname überschreibt ursprüngliches Feld) und `arguments`. |
| `onToolFinished` | Werkzeugausführung beendet, `agent`, `block` und `text`. |
| `onContextCompacted` | Komprimierung des Agentenverlaufs abgeschlossen. |
| `onWorldChanged` | Weltzustand des Rooms gespeichert, `calendar` ist `{mode,date}`. Bei Auslösung durch einen Harness-Datumszugriff entspricht `request` dem Einreihungsergebnis des Schreibvorgangs. |
| `onSkillActivated` | Das Modell aktiviert einen Skill erstmals ausdrücklich mit `activateSkill`. Mit `harness.read` enthält die Nutzlast `agent` und `skill` vom Typ SkillURL. |
| `onSettingsChanged` | Einstellungen dieses Pakets gespeichert, `key` und `value`. |

Die Lebenszyklen von Modellrunden und Werkzeugen sowie Skill-Aktivierungen werden über die Standard-`Hooks` veröffentlicht. Standardmäßig aktive und aus einer Sitzung wiederhergestellte Aktivierungen lösen `onSkillActivated` nicht erneut aus. Ist OpenUI bereits standardmäßig für Karten aktiv, löst die erste ausdrückliche Aktivierung seines Streaming-Modus diesen Hook ebenfalls aus.

Anhangverarbeitung und dynamische Ressourcen werden über ihre jeweiligen paketinternen Callback-Deklarationen als `attachment.process` und `asset.requested` zugestellt.

`asset.changed` eines beobachtbaren Assets wird über das Abonnement-Routing von Actions zugestellt. Siehe [Asset-Änderungen beobachten](actions-assets.md#topic-5).
