# Libraries und Containerdateien

Jede Library ist eine eigene SQLite-Datei. Dokumentation und Vorlagen in signierten Paketen verwenden `application/vnd.sqlite3`. Ein Plugin kann einen lesbaren AssetURL an `api.Library.openDB(url)` übergeben und erhält einen schreibgeschützten Snapshot. Paketvorlagen stehen im Datensatz `root` des Speichers `template`. Rufe nach dem Lesen `await db.close()` auf. Versionsupdates und Schreibtransaktionen erfordern ein beschreibbares Dateihandle.

Das Beispiel speichert einen Datensatz im privaten Plugin-Verzeichnis. Objektspeicher und Indizes lassen sich nur bei einem Versionsupgrade über `upgrade` anlegen oder löschen. `db.transaction` gibt die Transaktion synchron zurück; nach den Operationen bestätigt `await tx.done` den automatischen Commit. Mit `tx.abort()` wird ausdrücklich zurückgerollt.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const db = await api.Library.openDB(asset, 1, {
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            const tx = db.transaction("notes", "readwrite")
            const notes = tx.store
            await notes.put({ id: "today", title: "Nachthimmel", body: "Der erste Stern" })
            const results = await notes.search("erste")
            await tx.done
            return results
        } finally { await db.close() }
    } finally { await api.ContainerFS.close(asset) }
}
```

- Ein `ContainerURL` identifiziert einen Speichercontainer, ein `PathURL` eine Datei oder ein Verzeichnis. Beide gehören dem ursprünglichen Eigentümer. Paketname und Signaturzertifikat identifizieren gemeinsam ein Plugin.
- `getDirectory(container, "")` gibt die PathURL des Wurzelverzeichnisses zurück; `stat(path)` prüft Dateien und Verzeichnisse. `rename(path, newName)` benennt im selben Verzeichnis um und folgt den Sperr- und Konfliktregeln von `move`. Wurzelverzeichnisse und verwaltete Dateien sind nicht umbenennbar.
- `api.ContainerFS.open` öffnet standardmäßig nur zum Lesen. Solange ein Schreibhandle offen ist, kann kein weiteres Lese- oder Schreibhandle diese Datei öffnen. Am Ende des Aufrufs gibt der Host verbleibende Handles frei und bricht unbestätigte Transaktionen ab.
- `api.Assets.open` liefert einen Byte-Stream. `api.Assets.write` akzeptiert Blob, ArrayBuffer, Uint8Array oder einen Byte-Stream und ersetzt die Datei nach Abschluss atomar. Schreibe nicht direkt in die Datei, solange die Datenbank geöffnet ist.
- Teile eine Ressource mit einem anderen Plugin über den von `api.Assets.grant(asset, packageName, ["read"])` zurückgegebenen URL. Die Freigabe gilt ausschließlich in der Vorlage, in der sie ausgestellt wurde. Bei jedem Zugriff prüft der Host Signaturidentität, Aktivierungsstatus und Vorlagenbereich des ursprünglichen Eigentümers, der vermittelnden Berechtigten und des Empfängers. Zum Weiterdelegieren brauchst du `ownership` und jedes einzelne weitergegebene Recht. Ein Widerruf entzieht auch nachgelagerte Freigaben. Schließe Schreibhandles, bevor du den Empfänger benachrichtigst.
- `store.iterate(range, direction)` gibt einen asynchronen Iterator zurück. Indizes unterstützen `unique` und `multiEntry`. FTS5 indiziert Zeichenkettenfelder automatisch. Abfragen unter drei Zeichen verwenden die Kurztextsuche. Gib bei Vektorindizes `dimensions` ausdrücklich an und nutze `index.nearest(vector, limit)` für eine exakte Suche nach Kosinusähnlichkeit.
- Zum Löschen in einer Lese- und Schreibtransaktion dient `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. Der Indexcursor setzt die Suche anhand von Index- und Primärschlüssel fort. Nach dem Löschen der aktuellen Zeile wird die nächste nicht übersprungen. Verschiebt eine Änderung des Indexschlüssels die Zeile in den noch ungelesenen Bereich, kann sie erneut erscheinen.

## Text-Embeddings und Vektorindizes

Wähle in den Modelleinstellungen einen eigenen OpenAI-kompatiblen Anbieter und ein eigenes Modell für Text-Embeddings. Die Funktion ist standardmäßig aus, und beide Zuweisungsmodi teilen dieselbe Einstellung. Nur ein ausdrücklicher Aufruf sendet den angegebenen Text an den Anbieter. Plugins benötigen die Berechtigung `model`. Agents verwenden `await api.Library.embed(text)`.

```ts
const vector = await api.Library.embed("Gezeiten im Hafen")
const tx = db.transaction("notes", "readonly")
const results = await tx.store.index("similarity").nearest(vector, 5)
await tx.done
```

Lege den Index in einer Upgrade-Transaktion mit `store.createIndex("similarity", "vector", {dimensions: vector.length})` an und befülle in jedem Datensatz das Feld `vector`. Warte auf Netzwerkanfragen für Embeddings außerhalb der Transaktion. Erzeuge nach einem Modellwechsel die Vektoren vorhandener Datensätze neu und nutze dasselbe Modell für die Suche.

## Linux-Arbeitscontainer

Ein signiertes Plugin mit `workspace.execute` kann während eines Action-Aufrufs eines Agents mit Arbeitscontainer auf diesen Container zugreifen. Die Berechtigung umfasst das gesamte Linux-Arbeitsverzeichnis und die Ausführung von Befehlen. Gewähre sie nur vertrauenswürdigen Plugins. Vorschauen, gewöhnliche Hintergrundbenachrichtigungen und Sitzungen ohne Arbeitscontainer können keine Befehle ausführen. Auch der ContainerURL eines privaten Plugin-Speichers eignet sich nicht dafür.

Der Host wählt den Arbeitsbereich für den aktuellen Aufruf. Plugins und Agenten übergeben ein Objekt mit `command` sowie optional `seconds`, `memoryMiB` und `async`. Synchrone Ergebnisse enthalten `exitCode` und `output`. Hintergrundaufträge liefern `status`, `dbKey` und `assetUrl`. Nur Dateizugriffe benötigen eine ContainerURL. Warte mit `await api.Workspace.waitShell({dbKey: job.dbKey})` in derselben Sitzung auf den Auftrag und lies anschließend den Endzustand und die URL des Ausgabe-Assets.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await api.Assets.write(asset, await api.Text.encode("done"))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS greift über relative Pfade auf normale Dateien und Verzeichnisse unter `/workspace` zu. Pfade außerhalb dieses Bereichs und symbolische Links werden zurückgewiesen. Beim Lesen wird ein Snapshot der Version zum Zeitpunkt des Öffnens verwendet. Nach erfolgreichem Schreiben oder Bestätigen einer Library-Transaktion sieht die Shell das Ergebnis. Wenn die Shell eine Datei geändert hat, schließe das alte Handle, öffne die Datei erneut, führe die Änderungen zusammen und versuche es erneut. Mehrere Lesehandles sind möglich. Schreiben erfordert exklusiven Zugriff. Ein Dateitransfer ist auf 128 MiB begrenzt. Dateien im Arbeitscontainer unterstützen `ownership` nicht und lassen sich nicht direkt weitergeben.

Der URL des Arbeitscontainers gehört zum aktuellen Aufrufkontext. Das Speichern in Plugin-Daten verlängert die Ausführungsberechtigung nicht. Jeder aufgerufene Dienst muss seine eigene Ausführungsberechtigung deklarieren.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · **Deutsch**
<!-- /doc-languages -->
