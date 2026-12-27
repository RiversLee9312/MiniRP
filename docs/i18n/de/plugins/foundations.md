# Plugins und Skills

Öffentliche Fähigkeiten verwenden das Standard-Skill-Modell. Skill-Namen verwenden PascalCase. Actions, Hooks und Parameter verwenden camelCase. Kläre offene Fragen über `api.Skills.list()` und nach der Aktivierung über `inspect(url)`. Öffne einen aufrufbaren Dienst mit `open(url)`. Agents übergeben die SkillURL aus der Liste dem Modellwerkzeug `activateSkill`. Plugins können berechtigte Skills direkt ermitteln. Assets ist für berechtigte Agents standardmäßig aktiv.

## Ripgrep: Suchen und Bearbeiten

Suchmuster und `find` müssen 1 bis 1.048.576 Einheiten enthalten: UTF-16-Codeeinheiten für Text oder Bytes für Binärdaten.

Verwende `await api.Ripgrep.search(options)` und `await api.Ripgrep.replace(options)` mit genau einer Quelle aus `string`, `blob`, `asset` und `path`. Textpositionen zählen UTF-16-Codeeinheiten, binäre Positionen Bytes. Der MIME-Typ eines Blob bleibt erhalten; der Host prüft Rechte für Asset und PathURL.

Suche bei großen Dateien nach einem Literal und übergib `start`, `end` und `version` des Treffers an die Ersetzung. ContainerFS verarbeitet reine Bereichsänderungen als Stream und prüft vor der Freigabe die Quellversion. Reguläre Ausdrücke und Ersetzungen mit `find` laden normale Dateien bis 128 MiB in den Speicher. Verwende für `.library` Datensatzschlüssel und JSON Pointer. Beschädigte Bibliotheken lassen sich nicht als Text bearbeiten.

Die Suche akzeptiert `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset` und `mode`. Treffer enthalten `start`, `end` und Gruppen; `mode: "files"` liefert eine seitenweise `files`-Liste und `fileCount`.

Jede Bearbeitung bezieht sich auf die ursprüngliche Eingabe: `{start,end,replace?,expect?}` ersetzt ein halboffenes Intervall; gleiche Positionen fügen ein, ein fehlender Ersatz löscht. `{find,replace?,all?}` verlangt standardmäßig genau einen Treffer. Reguläre Ausdrücke verwenden `{find,regex:true,replace,all?}` und unterstützen `$1`, `$<name>`, `$&` und `$$`. Ungültige oder überlappende Änderungen scheitern bei der Vorprüfung; `dryRun` veröffentlicht nichts. Ein Verzeichnis wird vorab vollständig geprüft und anschließend dateiweise atomar gespeichert. Gleichzeitige Änderungen oder Unterbrechungen können frühere Dateien bereits gespeichert haben; der Fehler nennt die betroffene PathURL.

## Mit einem Aufruf beginnen

Plugins werden in TypeScript entwickelt und beim Veröffentlichen in JavaScript kompiliert. Agents rufen ihre aktivierten Skills im Code Mode mit PsychoScript auf. Beide Aufrufer nutzen denselben Dienstvertrag.

Jede öffentliche Funktion wird über einen Skill exportiert. Plugins können interne Handler und Ereignisquellen registrieren. Andere Plugins dürfen diese nur aufrufen oder abonnieren, wenn sie die Zugriffsprüfung des exportierenden Skills bestehen. Die URL allein gewährt keinen Zugriff.

## Einen Skill für Plugins deklarieren

Bearbeite den Datensatz `root` im Speicher `manifest` der Datei `manifest.library`. Der folgende Ausschnitt lässt Plugin-Identität und Einstiegspunkt aus. Das Beispielpaket heißt `example.reports`.

```json
{
  "actions": {
    "services": { "reports": { "source": "index.ts", "interface": "Reports" } }
  },
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{
    "name": "Reports",
    "description": "Berichte speichern und aktualisieren.",
    "important": "Keine Zugangsdaten in Berichten hinterlegen.",
    "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" },
    "access": { "plugins": ["protected"] },
    "service": { "type": "action", "href": "minirp://actions/example.reports/reports" }
  }]
}
```

Jeder öffentliche Dienst gehört zu genau einem Skill. Ein Dienst, der nur Ereignisse anbietet, deklariert in seiner Schnittstelle lediglich schreibgeschützte Ereignisfelder. Der Skill legt die Zugriffsregeln des Dienstes in `access` fest. Die Dokumentations-Library ist öffentlich. Lege dort keine privaten Inhalte ab.

## Von einer älteren Version migrieren

Die Veröffentlichung weist die alten Felder `skills[].exports`, `skills[].tools`, `agents` und `instructions` zurück. Überführe Fachoperationen in TypeScript-Dienstmethoden und Rollen in `access.agents`. Beschreibe Abläufe und Parameter in der Dokumentations-Library. Rufe Methoden direkt beim Namen auf, etwa `(await api.Skills.open({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })).report({line:"Übergabe abgeschlossen"})`. Methodennamen werden innerhalb des aktuellen Skills aufgelöst.

Behalte beim Aktualisieren eines installierten, signierten Pakets seine Kurz-ID, den Paketnamen und das Signaturzertifikat bei. Alte Pakete bleiben bis zum Update deaktiviert. Danach migriert der erste Aufruf von `api.Storage.getContainer("plugin", scope)` für einen Bereich, der die alte `db`-API verwendete, dessen Daten. Öffne `data.library` über `api.ContainerFS` und lies oder aktualisiere mit `api.Library` den Speicher `entries` unter den ursprünglichen Schlüsseln. Migrierte Datensätze enthalten `content`, `revision` und `updatedAt`. Der Host prüft die Migration vor der Umstellung und behält die alte Datenbank zur Wiederherstellung. Der aktuelle Aufrufkontext bestimmt `session`, `chat`, `room` und `preset`. Eine vorhandene `state.library` bleibt separat nutzbar.

Für autorisierte Ausgaben listet `assetResults` die Methoden, die einen AssetURL oder ein Array von AssetURLs zurückgeben. Der Host prüft die tatsächlich zurückgegebenen Ressourcen. Eingaberessourcen sind nur für den aktuellen Aufruf freigegeben. Um eine noch geöffnete Datei aus dem Plugin-Speicher zurückzugeben, benötigt das Handle sowohl `read` als auch `ownership`. Vor Aufrufende kopiert der Host den Inhalt in einen schreibgeschützten Snapshot, den der aktuelle Agent sieben Tage lang lesen kann. Temporäre Ausgaben von Media oder Network lassen sich auf dieselbe Weise zurückgeben. Dateien aus dem Arbeitscontainer und vom Host verwaltete Dateien lassen sich so nicht weitergeben.

Für die Kartenanzeige verwendet `display` Methodennamen als Schlüssel und legt übersetzte Titel und `presentation`-Verweise auf schreibgeschützte Karten fest. `assetResults` und `display` müssen auf Methoden im Dienstvertrag verweisen. `stateEntries` und `cards` begrenzen weiterhin die verfügbaren Zustandsprojektionen und Karten.

## Zugriff festlegen

- `access.plugins` akzeptiert `private`, `protected`, `public` und ein bestimmtes `{packageName, signer}`. signer ist der 64-stellige hexadezimale SHA-256-Fingerabdruck des Zertifikats. Das frühere `*` bedeutet öffentlich. `same-signer` nutzt den alten Zertifikatsabgleich nur, wenn keine Seite eine Gruppe angibt; sonst ist zusätzlich dieselbe Gruppe nötig.
- `access.visibility` ergänzt eine Beschränkung: `private` gilt nur für den Besitzer, `protected` verlangt dieselbe Vertrauensgruppe und `public` weiterhin Rollen- oder Plugin-Berechtigung, Preset-Bereich und Ressourcenrechte.
- Die `groupId` eines Plugins verwendet umgekehrte Domain-Schreibweise und entspricht standardmäßig dem Paketnamen. Der Host prüft Zertifikatsfingerabdrücke und lehnt dieselbe Gruppe mit anderer Signatur ab. Ein Preset kann eine gleich formatierte Gruppe angeben; das Vertrauen gilt nur in diesem Preset. Standardmäßig isoliert die UUID; Kopieren oder ein gleicher Name verleiht keine Gruppenrechte. `base` ist reserviert.
- Servicemethoden erhalten `(input, api)`. `api.Harness.selfUUID` und `callerUUID` unterscheiden das aktuelle Subjekt und den direkten Aufrufer, `execution` und `callerExecution` ihre Ausführungen. Mit `await api.Harness.getCaller()` oder `await api.Harness.getExecution(id)` lässt sich die aktuelle oder direkt vorgelagerte Ausführung abfragen. Verschachtelte Aufrufe erben keine weiter vorgelagerten Rechte. UUIDs sind keine Zugangsdaten.
- `access.agents` listet die Agent-Rollen auf. Ohne das Feld sehen Agents den Skill nicht. Ein Agent muss eine aufgeführte Rolle haben und den Skill aktivieren, um ihn zu verwenden.
- Beide Gruppen lassen sich kombinieren. Die Laufzeit prüft auch Signatur, Installationsstatus und Vorlagenbereich. Beim Weitergeben eines AssetURLs gelten weiterhin die Zugriffsregeln der Ressource.

## Einen Skill im Plugin finden und verwenden

Der Dienst deklariert Actions als Methoden mit Promise-Rückgabe und Streams als schreibgeschützte Felder. Importiere `HookField` ausdrücklich aus dem SDK. Es umfasst nur `current()` und `next()`. Die Flow-Adapter des SDK setzen das standardisierte asynchrone Iterationsprotokoll um.

Der Host durchsucht Textliterale als Stream mit Groß-/Kleinschreibung, Kontext und Seitennavigation; sehr lange Kontextzeilen bleiben im Speicher. Regex-Suche und Ersetzung unterliegen weiterhin der Größenbegrenzung pro Ressource. Reguläre Ausdrücke verwenden JavaScript-ähnliche Syntax; Randfälle können zwischen Host und lokaler Laufzeit abweichen.

Für Harness und integrierte Plugins gelten dieselben Regeln. Öffentliche C#-Actions und schreibgeschützte `SkillHook<T>`-Felder werden beim zuständigen Skill registriert. Erkennung, Bindung, Ausführung, Lesen und Abonnements verwenden diesen Vertrag mit der aktuellen Berechtigung. Abkürzungen verwenden denselben autorisierten Service-Stub. Interne Adressen oder Sonderrechte dürfen die Registrierung und Prüfung nicht umgehen.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** Einen Bericht speichern und den gespeicherten Wert zurückgeben. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Nach dem Speichern den neuesten Bericht ausgeben. */
    readonly ready: HookField<{ line: string }>
}
```

Das veröffentlichende Plugin implementiert `report` unter `globalThis.services.reports`. Über die URL seines eigenen Dienstes erhält der Produzent eine nur schreibbare `StateSource<T>`. Jedes Feld bietet nur `emit`. Das Promise wird abgeschlossen, sobald der Host den Zustand annimmt, ohne auf Verbraucher zu warten.

```ts
const service = {type:"action", href:"minirp://actions/example.reports/reports"} as const
const output = api.Hooks.source<Reports>(service)
await output.ready.emit({ line: "Übergabe abgeschlossen" })
```

Das empfangende Plugin erhält denselben Stub über `api.Actions.stub<Reports>(service)` oder `await api.Skills.open<Reports>(skill.url)`. Nutze `async` und `await`, um Ergebnisse und Fehler von Actions zu behandeln.

```ts
const reports = api.Actions.stub<Reports>(service)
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

Agents verwenden nach Aktivierung des Skills denselben Stub und dieselben Felder. Verwende im Code Mode `api.Hooks.stateFlow` und `api.Hooks.sharedFlow`. Melde Benachrichtigungen über mehrere Runden hinweg ausdrücklich über den Skill `api.Hooks` an und ab. Benachrichtigungen und aktueller Zustand werden getrennt verwaltet.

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

Ordne unter `actions.subscriptions` des Empfängers die Feld-URL einer im eigenen Paket deklarierten Action zu. Feld-URL und Vertrag stehen unter `hooks/<fieldName>` in der Dokumentations-Library. Das Beispielfeld hat den Schlüssel `hooks/ready`. Die Beispielmethode `receive(input: {line: string}): Promise<void>` gehört zum Dienst `archive` des Empfängers. Dieser benötigt einen eigenen Skill, Zugriffsregeln und Dokumentation. Primitive Werte und Arrays werden der Action als `{value: T}` übergeben.

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"service":{ "type": "action", "href": "minirp://actions/example.reader/archive" },"method":"receive"}
}]
```

Die Laufzeit verwaltet Zustellwarteschlangen, Zeitlimits und Ausnahmen für jedes Plugin getrennt. Vor dem Veröffentlichen einer statischen Hook-Benachrichtigung reserviert sie Warteschlangenplatz für alle ausstehenden Listener; ist eine Warteschlange voll, schlägt die Veröffentlichung vor dem Entstehen von Effekten fehl, sodass der Aufrufer erneut versuchen kann. Eine Benachrichtigung wird nicht mehr angenommen, während eine statische Zustellung übersprungen wird. Ein Abonnement erteilt dem Herausgeber weder RPC-Berechtigungen noch zusätzliche Asset-Rechte.

Auch Host-Lebenszyklusereignisse werden unter `actions.subscriptions` einer Action im Empfängerpaket mit Rückgabetyp `Promise<void>` zugeordnet. Ordne beispielsweise `minirp://hooks/minirp.app/chat-loaded` der Methode `observe(input: {name: string})` zu. Der Host wählt die für den aktuellen Vorlagenbereich und die Berechtigungen verfügbaren Felder aus und liefert die Felder gemäß dem Handler-Parameter. Die ursprünglichen `hooks`-Bindungen im Manifest bleiben für lokale Callbacks verfügbar. Existieren beide Bindungen für dasselbe Ereignis, hat das typisierte Abonnement Vorrang.

## Dokumentation bei Bedarf lesen

Die Dokumentations-Library nutzt vier Speicher: `documentation/root` enthält eine nicht leere Anleitung, `actions/<actionName>` die Action-Verträge, `hooks/<fieldName>` die Hook-Verträge ohne `event:`-Präfix und `properties/<propertyName>` lokale Eigenschaften. Autoren liefern `description`, optional `usage` und die Zeichenkettenliste `examples`; bei der Veröffentlichung ergänzt der Packager die Vertragsfelder aus dem kompilierten TypeScript-Dienst und lehnt fehlende, zusätzliche, umbenannte oder abweichende Einträge ab. Version 3 liest den alten Speicher `methods` nie.

```ts
await using doc = await api.Library.read(skill.documentation)
return await doc.get("actions", "report")
```

Verwalte den Library-Scope mit `await using`. Verwende `api.Library.read(url)` zum Lesen und `api.Library.transform(url)` zum Bearbeiten. Beim Verlassen des Scopes ruft `await using` automatisch `finish()` auf und bestätigt erfolgreiche Änderungen. Fehlgeschlagene Library-Operationen setzen die Transaktion zurück. Die URL stammt aus `api.Storage.getLibrary(kind, scope)` oder einem Dokumentationsverweis. Der Host prüft den Zugriff bei jeder Verwendung.

Siehe auch das [Verzeichnis eingebauter Skills](host-skills.md), [Dateien und Libraries](library.md) und [Paketierung und Signaturprüfung](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · **Deutsch**
<!-- /doc-languages -->
