<a id="topic-1"></a>

# Einstieg in die Plugin-Entwicklung

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Der erste Entwurf mit PluginAgent

Angenommen, eine Figur soll ihren Schichtstatus melden. Prüfe zuerst, dass der Aufruf mit „ Übergabe abgeschlossen “ den Text „Übergabe abgeschlossen“ zurückgibt. Prüfe den Vertrag, bearbeite den Quellcode und teste diesen Aufruf.

1. **Vertrag prüfen.** Aktiviere `library` und öffne im nächsten `exec` `api.Storage.getLibrary("manual")`. Lies die benötigten Themen wie `schema`, `state` oder `development` aus dem Store `topics`.
2. **Den zugewiesenen Quellcode öffnen.** `plugin-dev` + `assets` + `library`

   ```js
   const container = await api.Storage.getContainer("pluginDraft")
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const file = await fs.getFile(container, "manifest.library")
   const url = await fs.open(file, ["read", "write"])
   const db = await api.Library.openDB(url)
   const tx = db.transaction("manifest")
   const manifest = await tx.store.get("root")
   await tx.done; await db.close()
   await fs.close(url)
   return {files,manifest}
   ```

3. **Dienst schreiben.** Deklariere die Schnittstelle in `index.ts`, dokumentiere jede Methode mit JSDoc und registriere die Implementierung. Hinweise zur Kurzbeschreibung im Manifest findest du unter [Skill-Beschreibungen schreiben](skills-settings.md#skill-description).

   ```ts
   interface Reports {
       /** Leerzeichen an den Rändern entfernen und leere Meldungen ablehnen. */
       report(input: {line: string}): Promise<{line: string}>
   }
   const reports: Reports = {
       async report({line}) {
           line = line.trim()
           if (!line) throw new Error("Gib den Schichtstatus ein.")
           return {line}
       }
   }
   globalThis.services = {reports}
   ```

4. **Anleitung schreiben.** Lege `guide.library` mit `api.ContainerFS.getFile(container,"guide.library",{create:true})` an. Öffne die Datei und übergib ihren AssetURL an die folgende Transaktion. Lege den Speicher nur bei einer neuen Datei an. Verwende bei vorhandenen Dokumenten `readwrite` und `put`. Schließe anschließend das Handle.

   ```js
   const db = await api.Library.openDB(url, 1, {async upgrade(db) { await db.createObjectStore("documentation") }})
   const tx = db.transaction("documentation", "readwrite")
   await tx.store.put({
       body:"Melde den Status mit report. Beispielsweise gibt {line:' Übergabe abgeschlossen '} den Wert {line:'Übergabe abgeschlossen'} zurück."
   }, "root")
   await tx.done; await db.close()
   ```

5. **Export und Zugriff deklarieren.** Übernimm diese Felder in `manifest/root`, behalte Identität und Einstiegspunkt und ersetze `example.duty` durch den Paketnamen des Entwurfs. Das Beispiel erlaubt Plugins derselben Vertrauensgruppe: Aufrufer müssen dieselbe `groupId` im signierten Manifest angeben und mit demselben Zertifikat signieren. Für ChatAgent ergänze `"agents":["chat"]` in `access`.

   ```json
   {
     "groupId": "example.duty",
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"Schichtstatus melden.",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["protected"]}
     }]
   }
   ```

6. **Installiertes Plugin prüfen.** Schließe Projekthandles mit `api.ContainerFS.close(url)`. Prüfe Kompilierung, Manifest, Dokumentation und Einstiegspunkt mit `await (await api.Skills.open("plugin-dev")).pluginDebug({})`. Öffne nach der Veröffentlichung `api.Skills.open<Reports>("minirp://skills/example.duty/duty")` aus einem zugelassenen Plugin. Rufe `report` am Stub mit einer gültigen Eingabe und mit Leerzeichen auf. Prüfe mit einem anders signierten Plugin, dass dieses den Skill nicht finden oder aufrufen kann. Siehe [Paketierung und Bereitstellung](packaging.md).

<a id="topic-3"></a>

## Integrierte Referenz nach Aufgabe

Das Thema `skills` in `api.Storage.getLibrary("manual")` enthält [Export und Zugriff](foundations.md) sowie das [Verzeichnis eingebauter Skills](host-skills.md). `schema` liefert das Manifest-Schema, `sdk-types` TypeScript-Deklarationen und `sdk` die mitgelieferten Hilfen. Methodensignaturen und Typen stehen in der Dokumentations-Library des jeweiligen Skills.

<a id="topic-5"></a>

## Mit TypeScript entwickeln und veröffentlichen

Neue Entwürfe verwenden `index.ts`. Skripte verwenden `.ts`, Module `.mts`. Debuggen und Veröffentlichen kompilieren zu `.js` oder `.mjs` und schreiben nur das Manifest im Paket um. Verwende bei relativen Importen die finale Erweiterung und bei reinen Typimporten `import type`. Plugins führen JavaScript in ihrem eigenen V8-Isolate aus. Agent-`exec` nutzt PsychoScript. Installiere die SDK-Abhängigkeiten im Wurzelverzeichnis des Repository und prüfe die Typen separat.

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### Ein Beispiel als Ausgangspunkt

Das [kürzeste TypeScript-Beispiel](../../../../examples/typed-actions/plugin/) enthält einen typisierten Dienst, einen Hook und eine Dokumentations-Library. Das [Streaming-Beispiel](../../../../examples/stream-assets/plugin/) zeigt eine dynamische Ressource und ein statisches Abonnement.

<a id="topic-4"></a>

## JavaScript auf mehrere Dateien verteilen

Importiere `format.ts` aus `index.mts` über `import {format} from "./format.js"`. Das signierte Paket enthält `index.mjs` und das kompilierte Modul. Importpfade beachten Groß- und Kleinschreibung. Registriere Dienste unter `globalThis.services` und interne Hook-Handler unter `globalThis.handlers`. Deklariere zum Export eines Hooks ein schreibgeschütztes Ereignisfeld und konfiguriere `access` des Skills. Siehe [Plugins und Skills](foundations.md).

<a id="topic-7"></a>

## Plugin-Entwicklung in einer Vorlage delegieren

PresetAgent startet mit `subagentSpawn` aus `subagents` einen Subagent. Der Pflichtparameter `template` ist der Asset-URL einer SQLite-Library-Vorlage. Eingebaute Agents verwenden dieselben Datensätze. Die Rolle bestimmt die Berechtigungen. Namen und Anweisungen erweitern sie nicht. Copilot hat die Rolle `copilot`. Deklariere öffentliche Assets mit `application/vnd.sqlite3` aus dem eigenen Paket unter `agentTemplates`. `template/root` enthält `role`, `name` und `instructions`. Die eingebaute Entwicklungsvorlage ist `minirp://assets/minirp.base/agent-plugin`.

Jeder länger dauernde Vorgang muss ein Promise für das Endergebnis anbieten. Erfüllen Sie es bei Abschluss und lehnen Sie es bei Fehler oder Abbruch ab. Liefert ein Hintergrundauftrag zuerst eine Startbestätigung, bieten Sie zusätzlich eine Wartemethode mit Auftrags-ID an. Dokumentieren Sie Abbruch, wiederholtes Warten und bereits abgeschlossene Aufträge. Fortschritts-Hooks dienen der Anzeige. Agenten dürfen nicht auf wiederholte Statusabfragen angewiesen sein.

Verwenden Sie `return await` im selben `exec` und `Promise.all` für unabhängige Aufgaben. Nach Aktivierung von `subagents` kann PresetAgent mit `id` und `run` aus der Startbestätigung auf einen bestimmten Lauf warten. Prüfen Sie `status` und `result`, ohne die Liste wiederholt abzufragen.

`subagentSpawn` liefert `run`. Sammle das schreibgeschützte Feld `workers.runUpdates` mit `api.Hooks.stateFlow` und filtere nach der Lauf-ID. `workers.runUpdates.current()` liefert den aktuellen Stand.

```js
const workers = await api.Skills.open("subagents")
const { run } = await workers.subagentSpawn({
  template: "minirp://assets/minirp.base/agent-plugin",
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const updates of api.Hooks.stateFlow(workers.runUpdates)) {
  const update = updates.find(item => item.run === run && item.status !== "running")
  if (update) return update
}
```

PresetAgent ruft `api.Storage.getContainer("preset")` auf. Lies `catalog/root` in `catalog.library` und trage den gewählten URL in `agentTemplates[role]` im Datensatz `preset/root` von `preset.library` ein. Beim Bearbeiten von `template/root` in `templates/<role>.library` speichert der Host eine Kopie in der aktuellen Vorlage. Beide Agents lesen `api.Storage.getLibrary("manual")` aus `library`. Der fertige Bericht geht in den Posteingang des übergeordneten Agents.

Sende Folgeanweisungen mit `api.Communications.sendMessage` und der Subagent-ID als `to`. Veröffentliche Chatnachrichten mit `api.Communications.chatSend`. Beide akzeptieren autorisierte Asset-URLs als `attachments` und gewähren dem Empfänger Lesezugriff.

Erstelle zum Hinzufügen einer Datei ein Asset mit `api.Storage.getContainer("session") → api.ContainerFS.getFile(root, path, {create:true}) → api.ContainerFS.open(file, ["read","write"])`. `api.ContainerFS.getFile(container,path,{create:true}) → api.ContainerFS.open(file,["read","write"]) → api.Assets.write(url,(await api.Assets.open(source)).body)` liefert den PathURL. `api.ContainerFS.open(file,["read","write"])` öffnet einen AssetURL. Schließe ihn danach mit `api.ContainerFS.close(url)`. `api.ContainerFS.remove(file)` entfernt die Entwurfsdatei und erhält das Quell-Asset.

PresetAgent und PluginAgent derselben Vorlage können Asset-URLs weitergeben und `/workspace` teilen. PresetAgent kann empfangene Entwurfs-Assets lesen und Änderungen vorschlagen. Der ursprüngliche PluginAgent bearbeitet und testet das Projekt. Speichere Downloads mit `curl` oder verwende den Skill `search` mit `search` und `openUrl` für die eingerichteten Such- und Abrufdienste mit lokalem Browser als Ausweichweg.

Die Erstinstallation ist auf die aktuelle Vorlage beschränkt. Updates behalten den konfigurierten Bereich. `pluginUninstall` entfernt das installierte Plugin, der Entwurf bleibt bearbeitbar.
