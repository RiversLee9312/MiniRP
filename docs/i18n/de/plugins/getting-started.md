<a id="topic-1"></a>

# Einstieg in die Plugin-Entwicklung

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Der erste Entwurf mit PluginAgent

Angenommen, eine Figur soll ihren Schichtstatus melden. Prüfe zuerst, dass der Aufruf mit „ Übergabe abgeschlossen “ den Text „Übergabe abgeschlossen“ zurückgibt. Prüfe den Vertrag, bearbeite den Quellcode und teste diesen Aufruf.

1. **Vertrag prüfen.** Aktiviere `Library` und öffne im nächsten `exec` `api.Storage.getLibrary("manual")`. Lies die benötigten Themen wie `schema`, `state` oder `development` aus dem Store `topics`.
2. **Den zugewiesenen Quellcode öffnen.** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainer("pluginDraft")
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: await db.get("manifest", "root")}
   } finally { await fs.close(url) }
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
   const file = await fs.getFile(container, "guide.library", {create:true})
   const url = await fs.open(file, ["read", "write"])
   try {
     await using edit = await api.Library.transform(url)
     if (edit.version === 0) await (await edit.upgrade(1)).createStore("documentation")
     await edit.put("documentation", {body: "Use report to submit a status line."}, "root")
     await edit.finish()
   } finally { await fs.close(url) }
   ```

5. **Export und Zugriff deklarieren.** Übernimm diese Felder in `manifest/root`, behalte Identität und Einstiegspunkt und ersetze `example.duty` durch den Paketnamen des Entwurfs. Das Beispiel erlaubt Plugins derselben Vertrauensgruppe: Aufrufer müssen dieselbe `groupId` im signierten Manifest angeben und mit demselben Zertifikat signieren. Für ChatAgent ergänze `"agents":["chat"]` in `access`.

   ```json
   {
     "groupId": "example.duty",
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"Reports", "description":"Schichtstatus melden.",
       "service":{ "type": "action", "href": "minirp://actions/example.duty/reports" },
       "documentation":{ "type": "asset", "href": "minirp://assets/example.duty/guide" },
       "access":{"plugins":["protected"]}
     }]
   }
   ```

6. **Installiertes Plugin prüfen.** Schließe Projekthandles mit `api.ContainerFS.close(url)`. Prüfe Kompilierung, Manifest, Dokumentation und Einstiegspunkt mit `await (await api.Skills.open("PluginDev")).pluginDebug({})`. Öffne nach der Veröffentlichung `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` aus einem zugelassenen Plugin. Rufe `report` am Stub mit einer gültigen Eingabe und mit Leerzeichen auf. Prüfe mit einem anders signierten Plugin, dass dieses den Skill nicht finden oder aufrufen kann. Siehe [Paketierung und Bereitstellung](packaging.md).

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

PresetAgent startet mit `subagentSpawn` aus `Subagents` einen Subagent. Der Pflichtparameter `template` ist der Asset-URL einer SQLite-Library-Vorlage. Eingebaute Agents verwenden dieselben Datensätze. Die Rolle bestimmt die Berechtigungen. Namen und Anweisungen erweitern sie nicht. Copilot hat die Rolle `copilot`. Deklariere öffentliche Assets mit `application/vnd.sqlite3` aus dem eigenen Paket unter `agentTemplates`. `template/root` enthält `role`, `name` und `instructions`. Die eingebaute Entwicklungsvorlage ist `minirp://assets/minirp.base/agent-plugin`.

Jeder länger dauernde Vorgang muss ein Promise für das Endergebnis anbieten. Erfüllen Sie es bei Abschluss und lehnen Sie es bei Fehler oder Abbruch ab. Liefert ein Hintergrundauftrag zuerst eine Startbestätigung, bieten Sie zusätzlich eine Wartemethode mit Auftrags-ID an. Dokumentieren Sie Abbruch, wiederholtes Warten und bereits abgeschlossene Aufträge. Fortschritts-Hooks dienen der Anzeige. Agenten dürfen nicht auf wiederholte Statusabfragen angewiesen sein.

Warte innerhalb desselben `exec` auf Promises. Unabhängige Aufgaben lassen sich mit `Promise.all` parallel abwarten. Nach Aktivierung von `Subagents` übergibt man `run` aus `subagentSpawn` an `watchRun({run})`. Der Flow gibt einen gespeicherten Endbericht erneut aus, auch nach dem Öffnen derselben Sitzung, und endet danach. Das Ende der Sammlung gibt den Leser frei. Zum Abbrechen des Auftrags dient `cancelRun({run})`. Normale Nachrichten können separat eintreffen.

```js
const workers = await api.Skills.open("Subagents")
const { run } = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-plugin"},
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const update of workers.watchRun({run})) {
  if (update.status !== "running") return update
}
```

PresetAgent ruft `api.Storage.getContainer("preset")` auf. Lies `catalog/root` in `catalog.library` und trage den gewählten URL in `agentTemplates[role]` im Datensatz `preset/root` von `preset.library` ein. Beim Bearbeiten von `template/root` in `templates/<role>.library` speichert der Host eine Kopie in der aktuellen Vorlage. Beide Agents lesen `api.Storage.getLibrary("manual")` aus `Library`. Der übergeordnete Agent kann den Abschlussbericht mit `api.Communications.subscribeFlow({flow: workers.watchRun({run})})` im eigenen Posteingang empfangen.

Sende Folgeanweisungen mit `api.Communications.sendMessage` und der Subagent-ID als `to`. Veröffentliche Chatnachrichten mit der aktuell erlaubten Funktion `chatSend`. Der optionale Parameter `attachments` von `chatSend` und `sendMessage` ist ein berechtigtes `AssetURL[]`, zum Beispiel `[assetUrl]`. Jeder Eintrag ist ein Objekt `{type:"asset",href:...}` und gewährt dem Empfänger Lesezugriff. Der Nachrichtentext `text` bleibt Text. Verwende darin `assetUrl.href` für einen Markdown-Link.

Erstelle zum Hinzufügen einer Datei ein Asset mit `api.Storage.getContainer("session") → api.ContainerFS.getFile(root, path, {create:true}) → api.ContainerFS.open(file, ["read","write"])`. `api.ContainerFS.getFile(container,path,{create:true}) → api.ContainerFS.open(file,["read","write"]) → (await api.Assets.openRead(source)).body.pipeTo(await api.Assets.openWrite(url))` liefert den PathURL. `api.ContainerFS.open(file,["read","write"])` öffnet einen AssetURL. Schließe ihn danach mit `api.ContainerFS.close(url)`. `api.ContainerFS.remove(file)` entfernt die Entwurfsdatei und erhält das Quell-Asset.

PresetAgent und PluginAgent derselben Vorlage können Asset-URLs weitergeben und `/workspace` teilen. PresetAgent kann empfangene Entwurfs-Assets lesen und Änderungen vorschlagen. Der ursprüngliche PluginAgent bearbeitet und testet das Projekt. Speichere Downloads mit `Curl` oder verwende den Skill `SearchFull` mit `realSearch` und `openUrl` für die eingerichteten Such- und Abrufdienste mit lokalem Browser als Ausweichweg.

Die Erstinstallation ist auf die aktuelle Vorlage beschränkt. Updates behalten den konfigurierten Bereich. `pluginUninstall` entfernt das installierte Plugin, der Entwurf bleibt bearbeitbar.
