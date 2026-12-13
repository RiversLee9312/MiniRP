# Libraries und Containerdateien

Jede Library ist eine eigene SQLite-Datei. Dokumentation und Vorlagen in signierten Paketen verwenden `application/vnd.sqlite3`. Ein Plugin kann einen lesbaren AssetURL an `api.library.open(url)` übergeben und erhält einen schreibgeschützten Snapshot. Paketvorlagen stehen im Datensatz `root` des Speichers `template`. Rufe nach dem Lesen `await db.close()` auf. Versionsupdates und Schreibtransaktionen erfordern ein beschreibbares Dateihandle.

Das Beispiel speichert mit Promises und einem Transaktions-Callback einen Datensatz im privaten Plugin-Verzeichnis. Objektspeicher und Indizes können nur bei einem Versionsupdate über `upgrade` angelegt oder gelöscht werden. Wirft der Transaktions-Callback eine Ausnahme, wird die Transaktion zurückgerollt. Eine normale Rückgabe bestätigt die Transaktion.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.storage.plugin()
    const file = await api.containerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.containerFS.open(file, ["read", "write"])
    try {
        const db = await api.library.open(asset, {
            version: 1,
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            return await db.transaction("notes", "readwrite", async tx => {
                const notes = tx.objectStore("notes")
                await notes.put({ id: "today", title: "Nachthimmel", body: "Der erste Stern" })
                return await notes.search("erste")
            })
        } finally { await db.close() }
    } finally { await api.containerFS.close(asset) }
}
```

- Ein `ContainerURL` identifiziert einen Speichercontainer, ein `FileURL` eine Datei. Beide gehören dem ursprünglichen Eigentümer. Paketname und Signaturzertifikat identifizieren gemeinsam ein Plugin.
- `containerFS.open` öffnet standardmäßig nur zum Lesen. Solange ein Schreibhandle offen ist, kann kein weiteres Lese- oder Schreibhandle diese Datei öffnen. Am Ende des Aufrufs gibt der Host verbleibende Handles frei und bricht unbestätigte Transaktionen ab.
- `assets.open` liefert einen Byte-Stream. `assets.write` akzeptiert Blob, ArrayBuffer, Uint8Array oder einen Byte-Stream und ersetzt die Datei nach Abschluss atomar. Schreibe nicht direkt in die Datei, solange die Datenbank geöffnet ist.
- Teile eine Ressource mit einem anderen Plugin über den von `assets.grant(asset, packageName, ["read"])` zurückgegebenen URL. Die Freigabe gilt ausschließlich in der Vorlage, in der sie ausgestellt wurde. Bei jedem Zugriff prüft der Host Signaturidentität, Aktivierungsstatus und Vorlagenbereich des ursprünglichen Eigentümers, der vermittelnden Berechtigten und des Empfängers. Zum Weiterdelegieren brauchst du `ownership` und jedes einzelne weitergegebene Recht. Ein Widerruf entzieht auch nachgelagerte Freigaben. Schließe Schreibhandles, bevor du den Empfänger benachrichtigst.
- `store.openCursor(range, direction)` gibt einen asynchronen Iterator zurück. Indizes unterstützen `unique` und `multiEntry`. FTS5 indiziert Zeichenkettenfelder automatisch. Abfragen unter drei Zeichen verwenden die Kurztextsuche. Gib bei Vektorindizes `dimensions` ausdrücklich an und nutze `index.nearest(vector, limit)` für eine exakte Suche nach Kosinusähnlichkeit.

## Text-Embeddings und Vektorindizes

Wähle in den Modelleinstellungen einen eigenen OpenAI-kompatiblen Anbieter und ein eigenes Modell für Text-Embeddings. Die Funktion ist standardmäßig aus, und beide Zuweisungsmodi teilen dieselbe Einstellung. Nur ein ausdrücklicher Aufruf sendet den angegebenen Text an den Anbieter. Plugins benötigen die Berechtigung `model`. Agents verwenden `await skills.library.embed({text})`.

```ts
const vector = await api.library.embed("Gezeiten im Hafen")
const results = await db.transaction("notes", "readonly", tx =>
    tx.objectStore("notes").index("similarity").nearest(vector, 5))
```

Lege den Index in einer Upgrade-Transaktion mit `store.createIndex("similarity", "vector", {dimensions: vector.length})` an und befülle in jedem Datensatz das Feld `vector`. Warte auf Netzwerkanfragen für Embeddings außerhalb der Transaktion. Erzeuge nach einem Modellwechsel die Vektoren vorhandener Datensätze neu und nutze dasselbe Modell für die Suche.

## Linux-Arbeitscontainer

Ein signiertes Plugin mit `workspace.execute` kann während eines Action-Aufrufs eines Agents mit Arbeitscontainer auf diesen Container zugreifen. Die Berechtigung umfasst das gesamte Linux-Arbeitsverzeichnis und die Ausführung von Befehlen. Gewähre sie nur vertrauenswürdigen Plugins. Vorschauen, gewöhnliche Hintergrundbenachrichtigungen und Sitzungen ohne Arbeitscontainer können keine Befehle ausführen. Auch der ContainerURL eines privaten Plugin-Speichers eignet sich nicht dafür.

```ts
const workspace = await api.storage.workspace()
await api.workspace.shell(workspace, "printf ready > status", { seconds: 10 })
const file = await api.containerFS.getFile(workspace, "status")
const asset = await api.containerFS.open(file, ["read", "write"])
try {
    const {text} = await api.text.read(asset)
    if (text === "ready") await api.assets.write(asset, await api.text.encode("done"))
} finally {
    await api.containerFS.close(asset)
}
```

ContainerFS greift über relative Pfade auf normale Dateien und Verzeichnisse unter `/workspace` zu. Pfade außerhalb dieses Bereichs und symbolische Links werden zurückgewiesen. Beim Lesen wird ein Snapshot der Version zum Zeitpunkt des Öffnens verwendet. Nach erfolgreichem Schreiben oder Bestätigen einer Library-Transaktion sieht die Shell das Ergebnis. Wenn die Shell eine Datei geändert hat, schließe das alte Handle, öffne die Datei erneut, führe die Änderungen zusammen und versuche es erneut. Mehrere Lesehandles sind möglich. Schreiben erfordert exklusiven Zugriff. Ein Dateitransfer ist auf 128 MiB begrenzt. Dateien im Arbeitscontainer unterstützen `ownership` nicht und lassen sich nicht direkt weitergeben.

Der URL des Arbeitscontainers gehört zum aktuellen Aufrufkontext. Das Speichern in Plugin-Daten verlängert die Ausführungsberechtigung nicht. Jeder aufgerufene Dienst muss seine eigene Ausführungsberechtigung deklarieren.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · **Deutsch**
<!-- /doc-languages -->
