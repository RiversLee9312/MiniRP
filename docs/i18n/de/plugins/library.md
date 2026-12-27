# Libraries und Containerdateien

`api.Storage.listLibraries()` listet verfügbare Libraries und parametrisierte Abfragen. Übergib `kind` und `scope` an `getLibrary`, um die AssetURL zu erhalten. Unterstützt der Anbieter Beobachtung, liefert `Library.watch(url)` bestätigte Änderungen. Lies mit `read` erneut. Wiederherstellbare Quellen können über `Communications.subscribeFlow({flow})` an die Inbox liefern.

Verwalte den Library-Scope mit `await using`. Verwende `api.Library.read(url)` zum Lesen und `api.Library.transform(url)` zum Bearbeiten. Beim Verlassen des Scopes ruft `await using` automatisch `finish()` auf und bestätigt erfolgreiche Änderungen. Fehlgeschlagene Library-Operationen setzen die Transaktion zurück. Die URL stammt aus `api.Storage.getLibrary(kind, scope)` oder einem Dokumentationsverweis. Der Host prüft den Zugriff bei jeder Verwendung.

Im Handbuch enthält der Datensatz `root` im Store `index` für jedes Thema `key`, `title`, `sections` und `assetUrl: AssetURL`. Der Store `topics` verwendet Textschlüssel für Themen und enthält `text` und `assetUrl: AssetURL`.

Im öffentlichen Wissenskatalog aus `getLibrary("catalog")` verwendet der Store `entries` AssetURL-Objekte als Schlüssel. Jeder Datensatz enthält `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` und `writable`. Übergib das Objekt `assetUrl` des Eintrags direkt zum Lesen, Suchen oder zum autorisierten Bearbeiten. Das Feld `library` verweist auf das Index-Asset der zugehörigen Library.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        await using edit = await api.Library.transform(asset)
        if (edit.version === 0) {
            const schema = await edit.upgrade(1)
            await schema.createStore("notes", { keyPath: "id" })
            await schema.createIndex("notes", "title", "title", { unique: true })
        }
        const notes = edit.store("notes")
        await notes.put({ id: "today", title: "Night sky", body: "The first star" })
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- Ein `ContainerURL` identifiziert einen Speichercontainer, ein `PathURL` eine Datei oder ein Verzeichnis. Beide gehören dem ursprünglichen Eigentümer. Paketname und Signaturzertifikat identifizieren gemeinsam ein Plugin.
- PresetAgent öffnet einen vorhandenen Entwurf mit `PluginDev.projectOpen({id})` oder legt mit `projectCreate({name})` einen neuen an. `api.Storage.getContainer("pluginDraft")` liefert den aktuellen Projektcontainer. Öffne darin `manifest.library` über ContainerFS und lies im Store `manifest` den Schlüssel `root`.
- `getDirectory(container, "")` gibt die PathURL des Wurzelverzeichnisses zurück; `stat(path)` prüft Dateien und Verzeichnisse. `rename(path, newName)` benennt im selben Verzeichnis um und folgt den Sperr- und Konfliktregeln von `move`. Wurzelverzeichnisse und verwaltete Dateien sind nicht umbenennbar.
- `api.ContainerFS.open` öffnet standardmäßig nur zum Lesen. Solange ein Schreibhandle offen ist, kann kein weiteres Lese- oder Schreibhandle diese Datei öffnen. Am Ende des Aufrufs gibt der Host verbleibende Handles frei und bricht unbestätigte Transaktionen ab.
- `api.Assets.openRead` liefert einen lesbaren und `api.Assets.openWrite` einen beschreibbaren Bytestream. Beim Schließen wird die Datei atomar ersetzt. Solange eine Datenbank geöffnet ist, darf die Datei nicht direkt geschrieben werden.
- Teile eine Ressource mit einem anderen Plugin über den von `api.Assets.grant(asset, packageName, ["read"])` zurückgegebenen URL. Die Freigabe gilt ausschließlich in der Vorlage, in der sie ausgestellt wurde. Bei jedem Zugriff prüft der Host Signaturidentität, Aktivierungsstatus und Vorlagenbereich des ursprünglichen Eigentümers, der vermittelnden Berechtigten und des Empfängers. Zum Weiterdelegieren brauchst du `ownership` und jedes einzelne weitergegebene Recht. Ein Widerruf entzieht auch nachgelagerte Freigaben. Schließe Schreibhandles, bevor du den Empfänger benachrichtigst.
- `store.iterate(range, direction)` gibt einen asynchronen Iterator zurück. Indizes unterstützen `unique` und `multiEntry`. FTS5 indiziert Zeichenkettenfelder automatisch. Abfragen unter drei Zeichen verwenden die Kurztextsuche. Gib bei Vektorindizes `dimensions` ausdrücklich an und nutze `index.nearest(vector, limit)` für eine exakte Suche nach Kosinusähnlichkeit.
- `db.getAllKeys(store, range?, count?)`, `store.getAllKeys(range?, count?)` und `index.getAllKeys(range?, count?)` geben nur Primärschlüssel zurück, liefern keine Datensatzwerte und lockern keine Berechtigungen. Bereich, Reihenfolge und `count`-Grenze entsprechen `getAll`; gewöhnliche Schlüsselbereichs-Scans projizieren nur Schlüssel, während die Berechtigungsfilterung weiterhin im Host erfolgt.
- `LibraryKey` unterstützt Zeichenfolgen, Zahlen, Standardobjekte vom Typ `TypedURL<URLType>` und zusammengesetzte Array-Schlüssel wie `["entry", assetUrl]`. Lesen, Schreiben, Bereichsgrenzen (`only`, `lower`, `upper`) und Cursor verwenden dieselben Schlüsseltypen. Übergib URL-Schlüssel als Objekte. Die vom Cursor gelieferten `key` und `primaryKey` kannst du bei weiteren Abfragen verwenden. Einzelne Libraries können die Schlüsseltypen einschränken.
- Zum Löschen in einer Lese- und Schreibtransaktion dient `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. Der Indexcursor setzt die Suche anhand von Index- und Primärschlüssel fort. Nach dem Löschen der aktuellen Zeile wird die nächste nicht übersprungen. Verschiebt eine Änderung des Indexschlüssels die Zeile in den noch ungelesenen Bereich, kann sie erneut erscheinen.

## Vorlagen- und Template-Bearbeitung (PresetEditing)

`PresetEditing` ruft den Container der aktuellen Vorlage mit `api.Storage.getContainer("preset")` ab. Der Container listet nur `preset.library`, `templates/<role>.library` und `catalog.library`. Diese sind vom Host verwaltete echte SQLite-Libraries: Eigentum, Dateinamen und Umbenennen bleiben beim Host, und die Originalbytes werden nicht über Assets oder LibraryFile offengelegt. Lies und bearbeite sie über den Standardaufruf `api.Library.transform(url)` oder `api.Library.read(url)` und schließe Dateihandles nach jeder Bearbeitung. Der Store `preset` in `preset.library` und der Store `template` in `templates/<role>.library` speichern die bearbeitbare Arbeitsversion unter dem Schlüssel `"root"`; ein hosteigener Store `runnable` speichert die zuletzt geprüfte ausführbare Version. Die Bearbeitungsrolle sieht `runnable` nicht und kann ihn nicht ändern. `catalog.library` hat nur den schreibgeschützten Store `catalog` (Schlüssel `"root"`), dessen Listen `templates` und `backgrounds` der Host aus verfügbaren Vorlagen und installierten Hintergründen erzeugt.

Rufe für `preset.library` oder eine Vorlagendatei `api.Library.transform(url)` auf, lies den Datensatz mit `db.get(store, "root")`, ändere ihn, schreibe ihn mit `db.put(store, record, "root")` zurück und rufe `finish()` auf. Die Bestätigung schreibt direkt in die echte Arbeitsversion, ohne alte Projektion oder Austausch der ganzen Datei; auch eine schema-gültige Änderung, die noch nicht ausführbar ist, bleibt in der Arbeitsversion. `db.diagnostic` (oder `diagnostic` im Bestätigungsergebnis) meldet `Unpublished working version:` oder `Unpublished template working version:`, und der Host führt weiter die letzte gültige Version aus. Erhalte den Wurzeldatensatz und unabhängige Felder, folge der Diagnose und bearbeite weiter denselben Datensatz; nach der Reparatur wird er automatisch in `runnable` und die Host-Konfiguration übernommen und wirkt ab dem nächsten Zug. Schema-, Berechtigungs- oder Anlege-/Upgrade-Fehler der Library weisen das gesamte Schreiben zurück und rollen es zurück. Solange eine Vorlage eine ungelöste Diagnose hat, liefert eine Vorlagenbearbeitung eine Diagnose, die zuerst die Reparatur der Vorlage verlangt; nach deren Reparatur werden wartende Template-Arbeitsversionen weiter abgeglichen und veröffentlicht.

Vorlagen- und Template-Libraries setzen vom Host festgelegte kombinierte Berechtigungen durch: Dateizugriff, Lesen/Schreiben von Stores nach `LibraryPolicy`, Feldregeln und Datensatzschema werden gemeinsam geprüft. Der Store `preset` erlaubt das Bearbeiten deklarierter Vorlagenfelder, aber die Bearbeitungsrolle kann Identitäts- und Hostfelder wie `id` oder `agentTemplateAssets` nicht ändern. Der Store `template` erlaubt nur `name` und `instructions`; `role`, `url` und Identitätsfelder verwaltet der Host. Die erste Bearbeitung legt eine vorlageneigene Kopie an und aktualisiert `agentTemplates[role]`. Aufrufer können keine Rolle wählen, keine Stores anlegen oder löschen, den Datensatz `root` nicht löschen oder leeren und `runnable` weder lesen noch schreiben. `catalog` ist für die Bearbeitungsrolle schreibgeschützt und weist Schreibversuche zurück; auch die Katalogdatei bleibt anhand ihrer Originalbytes beim Host: Bei Schäden bewahrt er `.before-catalog-repair` und baut sie aus den aktuell verfügbaren Ressourcen neu auf.

Beim ersten Lesen einer alten `.json`-Vorlage entsteht `preset.library`, während die ursprüngliche JSON unverändert bleibt. Eine alte Vorlagen- oder Template-Library ohne `runnable` wird beim ersten Öffnen in die Struktur mit zwei Stores migriert und bewahrt die Originalbytes als `preset.library.before-preset-editing` beziehungsweise `templates/<role>.library.before-template-editing`. Temporäre Änderungen alter Sitzungen wandern in die Arbeitsversion, ursprüngliche Phasendatensätze werden archiviert. Bei der Migration eingebetteter `agentTemplateAssets` nach `templates/<role>.library` bewahrt eine vorhandene Vorlagen-Library `preset.library.before-template-assets`; eine vorhandene Vorlagendatei hat Vorrang und wird nie überschrieben. Strukturmigration, Schadensreparatur und Neuzuweisung von Vorlagen bewahren Originalkopien als `templates/<role>.library.before-template-editing`, `.before-template-repair` oder `.before-template-reassignment`; die Reparatur einer Vorlage bewahrt `preset.library.before-repair`. Vorhandene Sicherungen werden nicht überschrieben, beschädigte Dateien isoliert und andere Vorlagen bleiben nutzbar.

Integrierte Vorlagen bleiben über die öffentliche Vorlagen-API verfügbar: Jede Rolle besitzt eine öffentliche `application/vnd.sqlite3`-Vorlagen-Library unter `minirp://assets/minirp.base/agent-<role>` (etwa `agent-temporary` für `subagentSpawn`) mit denselben Feldern `url`, `role`, `name` und `instructions` unter `template/root`. Auch `agentTemplates` im Plugin-Manifest kann die öffentlichen Vorlagen-Libraries des Pakets für denselben Auflösungseingang auflisten.

## Bestätigte Änderungen abonnieren

Bei berechtigtem Zugriff auf `memory` und `history` der aktuellen Sitzung werden Änderungen und ihre Inbox-Benachrichtigungen in derselben Transaktion gespeichert. Ein Abonnement kann den Agent wecken. Nach dem erneuten Öffnen derselben Sitzung wird die Zustellung fortgesetzt.

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox-Benachrichtigungen und Abonnements aus `api.Communications.inboxStatus()` beschreiben eine Library-Quelle als `{type:"library", url:AssetURL}`. Wenn `source.type === "library"` gilt, übergib `source.url` direkt an `api.Library.read`. Die Abonnementliste gehört zur Inbox und nicht zu Outbox-Aufgaben; die vollständige Abonnementnutzlast liest das Skript über `Library.read` oder den `Library.watch`-Flow.

Flow-Benachrichtigungen im Inbox enthalten nur Standortinformationen wie Benachrichtigungs-ID, Quelle, Revision oder Status. Lies den ursprünglichen Wert nach Eingang mit `await api.Storage.getLibrary("flows")` und `api.Library.read`: Der Speicher `values` enthält den vollständigen ursprünglichen Wert unter der Benachrichtigungs-ID, und `notifications` enthält `{id,source,mode,revision,status,value}`. Beim Lesen werden die aktuellen Berechtigungen erneut geprüft; nach Widerruf, Änderung der Signaturidentität oder einem Branch-Schnitt ist der Wert nicht mehr lesbar.

Stößt ein Shared-Abonnement von `Library.watch(url)` einer Room- oder Preset-Library auf einen Beobachtungsverlauf außerhalb des Aufbewahrungsfensters, einen Epoch-Reset oder eine Verlaufsdiskontinuität, erhält es eine reine Standortmeldung über die Lücke: `kind: "gap"`, `needsResync: true` und `reason` ist `"retention"`, `"epoch"` oder `"discontinuity"`. Sie enthält keine Geschäftsnutzlast, und weder `values` noch `notifications` der `flows`-Library erzeugen einen falschen Wert für diese Lücke. Nach dem Senden der Lückenmeldung setzt der Abonnementcursor auf die aktuelle Revision; lies zuerst die aktuelle Library erneut und konsumiere danach spätere Ereignisse. Dass die globale `seq` des Hook-Journals zwischen verschiedenen Quellen springt, ist normal; allein wegen nicht fortlaufender Nummern wird keine Lücke gemeldet.

Ein Verlaufsimport erzeugt keine nachträglichen Benachrichtigungen. Eine durch eine Verlaufsbenachrichtigung ausgelöste Antwort bleibt im Verlauf lesbar und im Live-Flow sichtbar. Dieselbe Verlaufs-Subscription wird wegen dieser Antwort nicht erneut benachrichtigt. So entsteht keine Aufweckschleife.

`world`, raumbezogenes `knowledge` und raumbezogenes `searchCache` (die alte Adresse `research` funktioniert ebenfalls) beobachten den aktuellen berechtigten Raum. Vorlagenbezogenes `searchCache` und der `knowledge`-Seed im Vorlagen-Bearbeitungskontext beobachten die berechtigten Ressourcen der aktuellen Vorlage. Das `knowledge` jedes Raums ist ein unabhängiger Snapshot; spätere Änderungen am Vorlagen-Seed ändern diesen Raum nicht und benachrichtigen seine Abonnements nicht. Nach dem erneuten Öffnen derselben Sitzung werden die Abonnements fortgesetzt. Bei einer bestätigten relevanten Änderung senden sie `invalidate`. Benachrichtigungen entstehen erst, nachdem der Host Cache-Sätze bestätigt hat. Jede Raum- oder Vorlagenquelle hält zum Nachholen die letzten 64 Änderungsrevisionen bereit. Verwende nach einer Benachrichtigung `await using` mit `Library.read`, um den aktuellen Stand zu lesen.

Die Library `chats` unterstützt ebenfalls dauerhafte Abonnements mit `Library.watch(url)`. Verzeichnis- und Verwaltungsansichten beobachten Änderungen der für den Aufrufer sichtbaren Chats und Mitgliedschaften. Die Ansicht `history` beobachtet zusätzlich den erlaubten Verlauf einer bestimmten Chat-UUID. Auch mit `current:true` verweist die URL dauerhaft auf den zu diesem Zeitpunkt gewählten Chat. `query`, `before` und `limit` wirken sich nur auf Lesevorgänge aus. Gemeldet werden bestätigte Revisionen der erlaubten Projektion. Private Chats anderer und zuvor unzugängliche Nachrichten vor dem Beitritt bleiben geschützt. Der Verlust von Berechtigungen, Mitgliedschaften oder einer berechtigten Rolle macht das Abonnement ungültig. Bei erneutem Beitritt muss neu abonniert werden. Ein weiterhin gültiges Abonnement holt beim erneuten Öffnen derselben Sitzung Revisionen nach. Zweige übernehmen keine Beobachtungsregistrierungen.

Prüfe für andere Projektionen den Modus `watch` in `Storage.listLibraries()`, die Möglichkeiten des Anbieters und die aktuellen Berechtigungen. Inbox-Abonnements benötigen eine wiederherstellbare Quelle.

## Text-Embeddings und Vektorindizes

Wähle in den Modelleinstellungen einen eigenen OpenAI-kompatiblen Anbieter und ein eigenes Modell für Text-Embeddings. Die Funktion ist standardmäßig aus, und beide Zuweisungsmodi teilen dieselbe Einstellung. Nur ein ausdrücklicher Aufruf sendet den angegebenen Text an den Anbieter. Plugins benötigen die Berechtigung `model`. Agents verwenden `await api.Library.embed(text)`.

```ts
const vector = await api.Library.embed("Gezeiten im Hafen")
await using db = await api.Library.read(asset)
return await db.store("notes").index("similarity").nearest(vector, 5)
```

Lege den Index in einer Upgrade-Transaktion mit `schema.createIndex("notes", "similarity", "vector", {dimensions: vector.length})` an und befülle in jedem Datensatz das Feld `vector`. Warte auf Netzwerkanfragen für Embeddings außerhalb der Transaktion. Erzeuge nach einem Modellwechsel die Vektoren vorhandener Datensätze neu und nutze dasselbe Modell für die Suche.

## Linux-Arbeitscontainer

Der Arbeitscontainer verwendet Alpine Linux 3.25 ARM64 (`aarch64`). Beim Upgrade bleiben vorhandene Dateien, Prüfpunkte und Verzweigungen erhalten. Kompilieren Sie ältere x86-64-ELF-Dateien, native Python-Erweiterungen und native npm-Abhängigkeiten bei Bedarf für Linux ARM64 neu.

Ein signiertes Plugin mit `workspace.execute` kann während eines Action-Aufrufs eines Agents mit Arbeitscontainer auf diesen Container zugreifen. Die Berechtigung umfasst das gesamte Linux-Arbeitsverzeichnis und die Ausführung von Befehlen. Gewähre sie nur vertrauenswürdigen Plugins. Vorschauen, gewöhnliche Hintergrundbenachrichtigungen und Sitzungen ohne Arbeitscontainer können keine Befehle ausführen. Auch der ContainerURL eines privaten Plugin-Speichers eignet sich nicht dafür.

`Workspace.shell(input)` wartet innerhalb der aktuellen Ausführung, führt stdout und stderr zusammen und liefert die vollständige Ausgabe bis zur Gastgrenze; deren Überschreitung schlägt klar fehl. `Workspace.startShell(input)` gibt `ValueTask<ShellController,ShellOutput>` zurück. Der Shell-Auftrag wird von der Outbox der auslösenden Sitzung verwaltet; das Ende des `exec`, das ihn erstellt hat, bricht den Auftrag nicht ab. Lies mit `task.watch()` einen `SharedFlow<ShellOutput>`, mit `task.readHistory({cursor?,limit?})` die Historie (ohne Argumente die Standardhistorie) und fordere mit `task.controller.cancel()` den Abbruch an; mit `const outbox = await api.Skills.open("Outbox")` liefern `outbox.listTasks()` und `outbox.getTask({id})` dieselbe Aufgabenreferenz. Der Endzustand enthält die beim Start festgelegte inhärente AssetURL mit der vollständigen Ausgabe, vorbehaltlich Ressourcenberechtigungen; Ausgabewerte werden nicht größenabhängig durch ein Asset ersetzt. Die früheren APIs `waitShell`, `watchShell` und `cancelShell` wurden entfernt, und `startShell` gibt keinen `StateFlow` mehr zurück.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await ReadableStream.from([await api.Text.encode("done")]).pipeTo(await api.Assets.openWrite(asset))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS greift über relative Pfade auf normale Dateien und Verzeichnisse unter `/workspace` zu. Pfade außerhalb dieses Bereichs und symbolische Links werden zurückgewiesen. Beim Lesen wird ein Snapshot der Version zum Zeitpunkt des Öffnens verwendet. Nach erfolgreichem Schreiben oder Bestätigen einer Library-Transaktion sieht die Shell das Ergebnis. Wenn die Shell eine Datei geändert hat, schließe das alte Handle, öffne die Datei erneut, führe die Änderungen zusammen und versuche es erneut. Mehrere Lesehandles sind möglich. Schreiben erfordert exklusiven Zugriff. Ein Dateitransfer ist auf 128 MiB begrenzt. Dateien im Arbeitscontainer unterstützen `ownership` nicht und lassen sich nicht direkt weitergeben.

Der URL des Arbeitscontainers gehört zum aktuellen Aufrufkontext. Das Speichern in Plugin-Daten verlängert die Ausführungsberechtigung nicht. Jeder aufgerufene Dienst muss seine eigene Ausführungsberechtigung deklarieren.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · **Deutsch**
<!-- /doc-languages -->
