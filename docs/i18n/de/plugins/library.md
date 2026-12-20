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
- `getDirectory(container, "")` gibt die PathURL des Wurzelverzeichnisses zurück; `stat(path)` prüft Dateien und Verzeichnisse. `rename(path, newName)` benennt im selben Verzeichnis um und folgt den Sperr- und Konfliktregeln von `move`. Wurzelverzeichnisse und verwaltete Dateien sind nicht umbenennbar.
- `api.ContainerFS.open` öffnet standardmäßig nur zum Lesen. Solange ein Schreibhandle offen ist, kann kein weiteres Lese- oder Schreibhandle diese Datei öffnen. Am Ende des Aufrufs gibt der Host verbleibende Handles frei und bricht unbestätigte Transaktionen ab.
- `api.Assets.openRead` liefert einen lesbaren und `api.Assets.openWrite` einen beschreibbaren Bytestream. Beim Schließen wird die Datei atomar ersetzt. Solange eine Datenbank geöffnet ist, darf die Datei nicht direkt geschrieben werden.
- Teile eine Ressource mit einem anderen Plugin über den von `api.Assets.grant(asset, packageName, ["read"])` zurückgegebenen URL. Die Freigabe gilt ausschließlich in der Vorlage, in der sie ausgestellt wurde. Bei jedem Zugriff prüft der Host Signaturidentität, Aktivierungsstatus und Vorlagenbereich des ursprünglichen Eigentümers, der vermittelnden Berechtigten und des Empfängers. Zum Weiterdelegieren brauchst du `ownership` und jedes einzelne weitergegebene Recht. Ein Widerruf entzieht auch nachgelagerte Freigaben. Schließe Schreibhandles, bevor du den Empfänger benachrichtigst.
- `store.iterate(range, direction)` gibt einen asynchronen Iterator zurück. Indizes unterstützen `unique` und `multiEntry`. FTS5 indiziert Zeichenkettenfelder automatisch. Abfragen unter drei Zeichen verwenden die Kurztextsuche. Gib bei Vektorindizes `dimensions` ausdrücklich an und nutze `index.nearest(vector, limit)` für eine exakte Suche nach Kosinusähnlichkeit.
- `LibraryKey` unterstützt Zeichenfolgen, Zahlen, Standardobjekte vom Typ `TypedURL<URLType>` und zusammengesetzte Array-Schlüssel wie `["entry", assetUrl]`. Lesen, Schreiben, Bereichsgrenzen (`only`, `lower`, `upper`) und Cursor verwenden dieselben Schlüsseltypen. Übergib URL-Schlüssel als Objekte. Die vom Cursor gelieferten `key` und `primaryKey` kannst du bei weiteren Abfragen verwenden. Einzelne Libraries können die Schlüsseltypen einschränken.
- Zum Löschen in einer Lese- und Schreibtransaktion dient `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. Der Indexcursor setzt die Suche anhand von Index- und Primärschlüssel fort. Nach dem Löschen der aktuellen Zeile wird die nächste nicht übersprungen. Verschiebt eine Änderung des Indexschlüssels die Zeile in den noch ungelesenen Bereich, kann sie erneut erscheinen.

## Bestätigte Änderungen abonnieren

Bei berechtigtem Zugriff auf `memory` und `history` der aktuellen Sitzung werden Änderungen und ihre Inbox-Benachrichtigungen in derselben Transaktion gespeichert. Ein Abonnement kann den Agent wecken. Nach dem erneuten Öffnen derselben Sitzung wird die Zustellung fortgesetzt.

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox-Benachrichtigungen und Abonnements aus `api.Communications.inboxStatus()` beschreiben eine Library-Quelle als `{type:"library", url:AssetURL}`. Wenn `source.type === "library"` gilt, übergib `source.url` direkt an `api.Library.read`.

Ein Verlaufsimport erzeugt keine nachträglichen Benachrichtigungen. Eine durch eine Verlaufsbenachrichtigung ausgelöste Antwort bleibt im Verlauf lesbar und im Live-Flow sichtbar. Dieselbe Verlaufs-Subscription wird wegen dieser Antwort nicht erneut benachrichtigt. So entsteht keine Aufweckschleife.

`world`, `facts` und raumbezogenes `research` beobachten den aktuellen berechtigten Raum. Vorlagenbezogenes `research` und `knowledge` beobachten die berechtigten Ressourcen der aktuellen Vorlage. Nach dem erneuten Öffnen derselben Sitzung werden die Abonnements fortgesetzt. Bei einer bestätigten relevanten Änderung senden sie `invalidate`. Rechercheentwürfe erzeugen erst beim Speichern im Cache Benachrichtigungen. Jede Raum- oder Vorlagenquelle hält zum Nachholen die letzten 64 Änderungsrevisionen bereit. Verwende nach einer Benachrichtigung `await using` mit `Library.read`, um den aktuellen Stand zu lesen.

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

`Workspace.shell(input)` wartet innerhalb der aktuellen Ausführung. Starte Hintergrundaufträge mit `Workspace.startShell(input)` und verwende die zurückgegebene `id` in `watchShell({id})` oder `waitShell({id})`. Ein Agent kann den Flow mit `Communications.subscribeFlow({flow})` für die Inbox der Sitzung abonnieren. Das Ende des Lesens gibt den Leser frei. Verwende `cancelShell({id})`, um den Auftrag abzubrechen. Die Ausgabe als AssetURL unterliegt der Zugriffsprüfung.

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
