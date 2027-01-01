# Plugins und Skills

Öffentliche Fähigkeiten verwenden das Standard-Skill-Modell. Skill-Namen verwenden PascalCase. Actions, Hooks und Parameter verwenden camelCase. Kläre offene Fragen über `api.Skills.list()` und nach der Aktivierung über `inspect(url)`. Öffne einen aufrufbaren Skill mit `open(url)`. Agents übergeben die SkillURL aus der Liste dem Modellwerkzeug `activateSkill`. Plugins können berechtigte Skills direkt ermitteln. Assets ist für berechtigte Agents standardmäßig aktiv.

## Öffentliche Namen

- Plugin-Paketnamen bestehen aus 1 bis 150 ASCII-Kleinbuchstaben, Ziffern oder Punkten. Das erste und das letzte Zeichen müssen Kleinbuchstaben oder Ziffern sein. `example.reports2`, `7tools` und `example..reports` sind gültig. Der Host reserviert `base`, `minirp`, `minichat` und die mit einem Punkt abgegrenzten Namensräume unter den letzten beiden Namen.
- Skills, deklarierte und importierte Typen und ihre lokalen Aliasse verwenden PascalCase (`[A-Z][A-Za-z0-9]*`), etwa `RoomReports` und `SavedLine2`. Actions, Hooks, Methoden, Parameter und Felder verwenden camelCase (`[a-z][A-Za-z0-9]*`), etwa `readReport`, `onReport` und `roomId`. Nach dem Anfangsbuchstaben sind nur ASCII-Buchstaben und Ziffern zulässig. `room_reports`, `Saved_Line` und `room-id` sind ungültig.
- In `api.Library` ist `Library` ein Skill-Name. `Selector` bezeichnet einen Typ und seinen Konstruktor. `constructor`, `[Symbol.asyncIterator]` und TypeScript-Indexsignaturen sind Sprachkonstrukte.
- Der Host erkennt weiterhin Pakete, die unter einem früheren Namen signiert wurden. Pakete mit Unterstrichen im bisherigen Namen benötigen für die Veröffentlichung einen neuen, gültigen Namen. Der Paketname gehört zur signierten Identität. Aktualisiere deshalb auch URLs und Abhängigkeitsdeklarationen.

## Ripgrep: Suchen und Bearbeiten

Suchmuster und `find` müssen 1 bis 1.048.576 Einheiten enthalten: UTF-16-Codeeinheiten für Text oder Bytes für Binärdaten.

Verwende `await api.Ripgrep.search(options)` und `await api.Ripgrep.replace(options)` mit genau einer Quelle aus `string`, `blob`, `asset` und `path`. Textpositionen zählen UTF-16-Codeeinheiten, binäre Positionen Bytes. Der MIME-Typ eines Blob bleibt erhalten; der Host prüft Rechte für Asset und PathURL.

Suche bei großen Dateien nach einem Literal und übergib `start`, `end` und `version` des Treffers an die Ersetzung. ContainerFS verarbeitet reine Bereichsänderungen als Stream und prüft vor der Freigabe die Quellversion. Reguläre Ausdrücke und Ersetzungen mit `find` laden normale Dateien bis 128 MiB in den Speicher. Verwende für `.library` Datensatzschlüssel und JSON Pointer. Beschädigte Bibliotheken lassen sich nicht als Text bearbeiten.

Die Suche akzeptiert `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset` und `mode`. Treffer enthalten `start`, `end` und Gruppen; `mode: "files"` liefert eine seitenweise `files`-Liste und `fileCount`.

Jede Bearbeitung bezieht sich auf die ursprüngliche Eingabe: `{start,end,replace?,expect?}` ersetzt ein halboffenes Intervall; gleiche Positionen fügen ein, ein fehlender Ersatz löscht. `{find,replace?,all?}` verlangt standardmäßig genau einen Treffer. Reguläre Ausdrücke verwenden `{find,regex:true,replace,all?}` und unterstützen `$1`, `$<name>`, `$&` und `$$`. Ungültige oder überlappende Änderungen scheitern bei der Vorprüfung; `dryRun` veröffentlicht nichts. Ein Verzeichnis wird vorab vollständig geprüft und anschließend dateiweise atomar gespeichert. Gleichzeitige Änderungen oder Unterbrechungen können frühere Dateien bereits gespeichert haben; der Fehler nennt die betroffene PathURL.

## Mit einem Aufruf beginnen

Plugins werden in TypeScript entwickelt und beim Veröffentlichen in JavaScript kompiliert. Agents rufen ihre aktivierten Skills im Code Mode mit PsychoScript auf. Beide Aufrufer nutzen denselben Skill-Vertrag.

Jede öffentliche Funktion wird über einen Skill exportiert. Plugins können interne Handler und Ereignisquellen registrieren. Andere Plugins dürfen diese nur aufrufen oder abonnieren, wenn sie die Zugriffsprüfung des exportierenden Skills bestehen. Die URL allein gewährt keinen Zugriff.

## Einen Skill für Plugins deklarieren

Bearbeite den Datensatz `root` im Speicher `manifest` der Datei `manifest.library`. Der folgende Ausschnitt lässt Plugin-Identität und Einstiegspunkt aus. Das Beispielpaket heißt `example.reports`.

```json
{
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{"type": "asset", "href": "minirp://assets/example.reports/guide"}]
}
```

Jeder Skill hat eine eigene öffentliche, schreibgeschützte Library im Paket. In `manifest.skills` stehen nur ihre AssetURLs. Die Library enthält sechs Tabellen.

Lege Name und Zugriff in `metadata/root` fest. `actions` und `hooks` enthalten die Aufrufverträge, `exportedTypes` und `importedTypes` die eigenen und referenzierten Typen. Die Karten stehen in `cards`. `guide` kann mit `{library,table}` auf eine separate Library verweisen.

Deklariere und referenziere Typen als `package.Skill.Type`. Der Schlüssel in den Tabellen ist das Feld `id`, zum Beispiel `example.reports.Reports.ShiftReport`. Typ-Aliasse bleiben lokal im TypeScript-Quellcode.

Für SDK-Typen und Typen desselben Pakets genügt `{id}`. Für andere Pakete ermittelt `dotnet run --project sdk/MiniRP.Plugin.Tool -- type identify <provider.plugin> <package.Skill.Type>` den Eintrag `{id, signer, version, digest}`. Lege das unveränderte signierte Archiv unter `type-dependencies/<package>.plugin` ab. Paketwerkzeug und Laufzeit prüfen Signer, `metadata.version` und Hash der signierten Typabhängigkeiten und erzeugen daraus die RPC-Prüfung für Action-Parameter, Ergebnisse und Hook-Werte. `dependencies` bindet zusätzlich die zur Laufzeit benötigten Pakete.

`metadata/root`

```json
{
  "name": "Reports", "version": 1, "title": "Reports", "summary": "Save and refresh reports.",
  "important": "Keep credentials out of reports.",
  "access": { "plugins": ["protected"] }
}
```

## Von einer älteren Version migrieren

Registriere den Code unter `globalThis.skills.Reports` und lokale Rückrufe unter `globalThis.handlers`. Der Eigentümer veröffentlicht Hooks über `api.Hooks.source(skillUrl)`.

Behalte beim Aktualisieren eines installierten, signierten Pakets seine Kurz-ID, den Paketnamen und das Signaturzertifikat bei. Alte Pakete bleiben bis zum Update deaktiviert. Danach migriert der erste Aufruf von `api.Storage.getContainerAssetURL("plugin", {scope:scope})` für einen Bereich, der die alte `db`-API verwendete, dessen Daten. Öffne `data.library` über `api.ContainerFS` und lies oder aktualisiere mit `api.Library` den Speicher `entries` unter den ursprünglichen Schlüsseln. Migrierte Datensätze enthalten `content`, `revision` und `updatedAt`. Der Host prüft die Migration vor der Umstellung und behält die alte Datenbank zur Wiederherstellung. Der aktuelle Aufrufkontext bestimmt `session`, `chat`, `room` und `preset`. Eine vorhandene `state.library` bleibt separat nutzbar.

`actions/<name>.assetResult` → `true` · `AssetURL` / `AssetURL[]`

Verweise in `actions/report` mit `"presentation":{"arguments":"report-input","result":"report-output"}` auf schreibgeschützte Karten in `cards` derselben Skill Library. Eines der beiden Felder genügt.

## Zugriff festlegen

- `access.plugins` akzeptiert `private`, `protected`, `public` und ein bestimmtes `{packageName, signer}`. signer ist der 64-stellige hexadezimale SHA-256-Fingerabdruck des Zertifikats. Das frühere `*` bedeutet öffentlich. `same-signer` nutzt den alten Zertifikatsabgleich nur, wenn keine Seite eine Gruppe angibt; sonst ist zusätzlich dieselbe Gruppe nötig.
- `access.visibility` ergänzt eine Beschränkung: `private` gilt nur für den Besitzer, `protected` verlangt dieselbe Vertrauensgruppe und `public` weiterhin Rollen- oder Plugin-Berechtigung, Preset-Bereich und Ressourcenrechte.
- Die `groupId` eines Plugins verwendet umgekehrte Domain-Schreibweise und entspricht standardmäßig dem Paketnamen. Der Host prüft Zertifikatsfingerabdrücke und lehnt dieselbe Gruppe mit anderer Signatur ab. Ein Preset kann eine gleich formatierte Gruppe angeben; das Vertrauen gilt nur in diesem Preset. Standardmäßig isoliert die UUID; Kopieren oder ein gleicher Name verleiht keine Gruppenrechte. `base` ist reserviert.
- Servicemethoden erhalten `(input, api)`. `api.Harness.selfUUID` und `callerUUID` unterscheiden das aktuelle Subjekt und den direkten Aufrufer, `execution` und `callerExecution` ihre Ausführungen. Mit `await api.Harness.getCaller()` oder `await api.Harness.getExecution(id)` lässt sich die aktuelle oder direkt vorgelagerte Ausführung abfragen. Verschachtelte Aufrufe erben keine weiter vorgelagerten Rechte. UUIDs sind keine Zugangsdaten.
- `access.agents` listet die Agent-Rollen auf. Ohne das Feld sehen Agents den Skill nicht. Ein Agent muss eine aufgeführte Rolle haben und den Skill aktivieren, um ihn zu verwenden.
- Beide Gruppen lassen sich kombinieren. Die Laufzeit prüft auch Signatur, Installationsstatus und Vorlagenbereich. Beim Weitergeben eines AssetURLs gelten weiterhin die Zugriffsregeln der Ressource.

## Einen Skill im Plugin finden und verwenden

Öffne den Skill per `await api.Skills.open(nameOrURL)`. Verwende bei gleichen Namen die vollständige SkillURL. Lies Hooks als schreibgeschützte Felder des Clients.

Der Host durchsucht Textliterale als Stream mit Groß-/Kleinschreibung, Kontext und Seitennavigation; sehr lange Kontextzeilen bleiben im Speicher. Regex-Suche und Ersetzung unterliegen weiterhin der Größenbegrenzung pro Ressource. Reguläre Ausdrücke verwenden JavaScript-ähnliche Syntax; Randfälle können zwischen Host und lokaler Laufzeit abweichen.

Für Harness und integrierte Plugins gelten dieselben Regeln. Öffentliche C#-Actions und schreibgeschützte `SkillHook<T>`-Felder werden beim zuständigen Skill registriert. Erkennung, Bindung, Ausführung, Lesen und Abonnements verwenden diesen Vertrag mit der aktuellen Berechtigung. Abkürzungen verwenden denselben autorisierten Skill-Client. Interne Adressen oder Sonderrechte dürfen die Registrierung und Prüfung nicht umgehen.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** Einen Bericht speichern und den gespeicherten Wert zurückgeben. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Nach dem Speichern den neuesten Bericht ausgeben. */
    readonly ready: HookField<{ line: string }>
}
```

Registriere den Code unter `globalThis.skills.Reports` und lokale Rückrufe unter `globalThis.handlers`. Der Eigentümer veröffentlicht Hooks über `api.Hooks.source(skillUrl)`.

```ts
const skillUrl = {type:"skill",href:"minirp://skills/example.reports/Reports"} as const
const output = api.Hooks.source<Reports>(skillUrl)
await output.ready.emit({ line: "Übergabe abgeschlossen" })
```

Öffne den Skill per `await api.Skills.open(nameOrURL)`. Verwende bei gleichen Namen die vollständige SkillURL. Lies Hooks als schreibgeschützte Felder des Clients.

```ts
const reports = await api.Skills.open<Reports>(skillUrl)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "Übergabe abgeschlossen" })
const after = await update
```

`current()` liest den aktuellen Wert und liefert vor der ersten Ausgabe `undefined`. `next()` wartet auf einen Wert, der nach dem Aufruf ausgegeben wird. Zustände werden nach Vorlage, Installationsinstanz und Feld getrennt und nur im Arbeitsspeicher gehalten. Neuladen oder Neustart löscht den Zustand. Schreibe ihn bei Bedarf dauerhaft in eine Library.

## Einen Stream lesen

```ts
for await (const report of api.Hooks.stateFlow(reports.ready)) {
    if (report.line === "Übergabe abgeschlossen") break
}
```

- `stateFlow(field)` bietet `current()`. Die erste Iteration liest den vorhandenen Zustand. Später fasst der Adapter gleiche Werte zusammen. Langsame Verbraucher sehen nur den neuesten Zustand.
- `sharedFlow(field)` empfängt neue Werte ab der ersten Anforderung des nächsten Elements. Duplikate bleiben erhalten, der aktuelle Zustand wird nicht wiederholt. Jeder Iterator puffert bis zu 64 Werte und erhält die ursprüngliche Reihenfolge und den Präfix; treffen nach vollem Puffer weitere Werte ein, wirft das Lesen nach dem gepufferten Präfix `FlowGapError` (`code: "flow_gap"`, `needsResync: true`, `skipped` ist die Anzahl der übersprungenen Werte) und schließt diesen Iterator, statt die Lücke als Geschäftswert zu yielden. `stateFlow` fasst weiterhin zum neuesten Zustand zusammen.
- Beende das Lesen mit `break` oder mit `return()` des Iterators. Der Host gibt verbleibende Leser am Ende eines Plugin-Aufrufs oder eines einzelnen `exec` frei. Ein Hot Stream endet nicht von allein.

Agents verwenden nach Aktivierung des Skills denselben Skill-Client und dieselben Felder. Verwende im Code Mode `api.Hooks.stateFlow` und `api.Hooks.sharedFlow`. Melde Benachrichtigungen über mehrere Runden hinweg ausdrücklich über den Skill `api.Hooks` an und ab. Benachrichtigungen und aktueller Zustand werden getrennt verwaltet.

```ts
const reports = await api.Skills.open({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const flow = api.Hooks.sharedFlow(reports.ready)
const {id} = await api.Communications.subscribeFlow({flow})
return id
```

Stößt ein Shared-Abonnement von `Library.watch` einer Room- oder Preset-Library auf einen Beobachtungsverlauf außerhalb des Aufbewahrungsfensters, einen Epoch-Reset oder eine Verlaufsdiskontinuität, erhält die Inbox eine reine Standortmeldung über die Lücke: `kind: "gap"`, `needsResync: true` und `reason` ist `"retention"`, `"epoch"` oder `"discontinuity"`. Sie enthält keine Geschäftsnutzlast, und die `flows`-Library enthält keinen falschen Wert für diese Lücke. Nach dem Senden der Meldung setzt der Host den Abonnementcursor auf die aktuelle Revision; der Aufrufer liest die aktuelle Library erneut und konsumiert danach spätere Ereignisse. Dass die globale `seq` des Hook-Journals zwischen verschiedenen Quellen springt, ist normal; allein wegen nicht fortlaufender Nummern wird keine Lücke gemeldet.

## Varianten für Argumente und Rückgabewerte unterscheiden

Verwende 2 bis 32 Objektvarianten in einer Methodensignatur. Gib jeder Variante ein eigenes Pflichtfeld oder nutze ein gemeinsames Pflichtfeld mit einem anderen Literal für jede Variante.

```ts
type Source = { string: string } | { blob: Blob } | { asset: AssetURL } | { path: PathURL }
type Result = { kind: "ok", size: number } | { kind: "error", message: string }
interface Inspector {
  inspect(input: Source): Promise<Result>
}
```

Plugins und Code Mode verwenden denselben Vertrag. Fehlende Pflichtfelder, gemischte Varianten und zusätzliche Felder sind unzulässig. URLs kennzeichnen den Ressourcentyp und vergeben keine Zugriffsrechte. Übergib Binärdaten direkt als Blob, Uint8Array oder ArrayBuffer.

## Statische Abonnements

`actions.subscriptions` · `source: HookURL` → `target: {skill: SkillURL, method: string}`

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"skill":{"type":"skill","href":"minirp://skills/example.reader/Archive"},"method":"receive"}
}]
```

Die Laufzeit verwaltet Zustellwarteschlangen, Zeitlimits und Ausnahmen für jedes Plugin getrennt. Vor dem Veröffentlichen einer statischen Hook-Benachrichtigung reserviert sie Warteschlangenplatz für alle ausstehenden Listener; ist eine Warteschlange voll, schlägt die Veröffentlichung vor dem Entstehen von Effekten fehl, sodass der Aufrufer erneut versuchen kann. Eine Benachrichtigung wird nicht mehr angenommen, während eine statische Zustellung übersprungen wird. Ein Abonnement erteilt dem Herausgeber weder RPC-Berechtigungen noch zusätzliche Asset-Rechte.

Auch Host-Lebenszyklusereignisse werden unter `actions.subscriptions` einer Action im Empfängerpaket mit Rückgabetyp `Promise<void>` zugeordnet. Ordne beispielsweise `minirp://hooks/minirp.app/chat-loaded` der Methode `observe(input: {name: string})` zu. Der Host wählt die für den aktuellen Vorlagenbereich und die Berechtigungen verfügbaren Felder aus und liefert die Felder gemäß dem Handler-Parameter. Die ursprünglichen `hooks`-Bindungen im Manifest bleiben für lokale Callbacks verfügbar. Existieren beide Bindungen für dasselbe Ereignis, hat das typisierte Abonnement Vorrang.

## Dokumentation bei Bedarf lesen

Öffne die Dokumentation über `await api.Skills.inspect("CodeMode")` für gemeinsame SDK-Typen oder mit dem Namen eines autorisierten Skills. Suche den Eintrag in `exportedTypes` oder `importedTypes` mit dem vollständigen Schlüssel `package.Skill.Type`.

```ts
await using doc = await api.Library.read(skill.documentation)
return (await Selector.where(Selector.key().eq("report")).select(doc.tables.actions).result())[0]
```

Verwalte den Library-Scope mit `await using`. Verwende `api.Library.read(url)` zum Lesen und `api.Library.modify(url)` zum Bearbeiten. Beim Verlassen des Scopes ruft `await using` automatisch `finish()` auf und bestätigt erfolgreiche Änderungen. Fehlgeschlagene Library-Operationen setzen die Transaktion zurück. Die URL stammt aus `api.Storage.getLibraryAssetURL(kind, scope)` oder einem Dokumentationsverweis. Der Host prüft den Zugriff bei jeder Verwendung.

Siehe auch das [Verzeichnis eingebauter Skills](host-skills.md), [Dateien und Libraries](library.md) und [Paketierung und Signaturprüfung](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · **Deutsch**
<!-- /doc-languages -->
