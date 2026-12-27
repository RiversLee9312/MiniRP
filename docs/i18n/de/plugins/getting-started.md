<a id="topic-1"></a>

# Einstieg in die Plugin-Entwicklung

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## In einem Plugin-Projekt der Vorlage entwickeln

Sag PresetAgent im Vorlagengespräch, welches Plugin du erstellen, reparieren, aktualisieren oder deinstallieren möchtest. Mit `PluginDev.projectList()` listet PresetAgent die Entwürfe der aktuellen Vorlage auf. Mit `projectOpen({id})` öffnet er einen vorhandenen oder migrierten Entwurf, mit `projectCreate({name})` legt er einen eigenständigen Entwurf an. Nur PresetAgent kann `PluginDev` verwenden. Erstelle für die Plugin-Entwicklung keine Subagenten.

Angenommen, eine Figur soll ihren Schichtstatus im Vorlagengespräch melden. Prüfe zuerst, dass der Aufruf mit „ Übergabe abgeschlossen “ den Text „Übergabe abgeschlossen“ zurückgibt. Prüfe den Vertrag, bearbeite den Quellcode und teste diesen Aufruf. Wenn Felder oder Verhalten unklar sind, lies zuerst die relevante Stelle und probiere eine Eingabe aus.

1. **Vertrag prüfen.** Führe im `exec` von PresetAgent `return (await api.Skills.list()).map(({url,name,active}) => ({url,name,active}))` aus. Prüfe `PluginDev`, `Assets` und `Library` und aktiviere fehlende Einträge gemeinsam mit dem separaten Modellwerkzeug `activateSkill`, etwa `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`. Schließe vor einem Projektwechsel alle offenen Dateien des aktuellen Entwurfs. Öffne dann den nächsten Entwurf mit `projectOpen({id})`.
2. **Den Quellcode des aktuellen Plugin-Projekts öffnen.** `PluginDev` + `Assets` + `Library`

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

6. **Installiertes Plugin prüfen.** Schließe Projekthandles mit `api.ContainerFS.close(url)`. Prüfe Kompilierung, Manifest, Dokumentation und Einstiegspunkt mit `await (await api.Skills.open("PluginDev")).pluginDebug({})`. Nach ausdrücklicher Freigabe durch den Nutzer rufe `pluginPublish` auf; es liefert die Bereitstellungsbeschreibung und `verification`. `verification.ok:false` bedeutet, dass die Installation gelang, aber die Prüfung danach fehlschlug; teste die aktuell installierte Version mit `pluginVerify` erneut. Öffne danach `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` aus einem zugelassenen Plugin. Rufe `report` am Stub mit einer gültigen Eingabe und mit Leerzeichen auf. Prüfe mit einem anders signierten Plugin, dass dieses den Skill nicht finden oder aufrufen kann. Siehe [Paketierung und Bereitstellung](packaging.md).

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

## Subagenten für unabhängige Aufgaben verwenden

Die Plugin-Entwicklung läuft direkt im aktiven Plugin-Projekt von PresetAgent und verwendet keine Subagenten. Für unabhängige, parallel ausführbare Arbeiten kann PresetAgent `subagentSpawn` aus `Subagents` verwenden. Der Pflichtparameter `template` ist der autorisierte Asset-URL einer SQLite-Library-Vorlage; die eingebaute Vorlage des temporären Agenten ist `minirp://assets/minirp.base/agent-temporary`. Vorlagen liefern nur Anweisungen; Subagenten laufen immer mit `temporary`-Berechtigungen und können weder die Vorlagenrolle noch Plugin-Projekte oder `PluginDev` erhalten. Copilot hat die eigene Rolle `copilot`. Plugins deklarieren öffentliche Assets mit `application/vnd.sqlite3` aus dem eigenen Paket unter `agentTemplates`. `template/root` enthält `role`, `name` und `instructions`. Die alte Vorlage `agent-plugin` und alte Plugin-Worker bleiben schreibgeschützte Historie und können keine Subagenten erzeugen.

Jeder länger dauernde Vorgang muss ein Promise für das Endergebnis anbieten. Erfüllen Sie es bei Abschluss und lehnen Sie es bei Fehler oder Abbruch ab. Hintergrund- und lang laufende Aufgaben nutzen den einheitlichen Skill-Action-Task-Vertrag: Sie liefern `Task<Controller>` oder `ValueTask<Controller, State>` mit `task.controller.cancel()`, `task.watch()` für einen `SharedFlow` und `task.readHistory({cursor?,limit?})`. `api.Outbox.listTasks()` liefert das vollständige `Task[]` und `api.Outbox.getTask({id})` dieselbe Referenz; States sind `ShellOutput`, `ExecOutput` oder `SubagentOutput`. Die Inbox stellt nur Benachrichtigungen zu, keine Aufgabenverfolgung. `kind` ist eine offene registrierte Aufgabenart. Öffentliche Outbox-Operationen sind nur `api.Outbox.listTasks()` und `api.Outbox.getTask({id})`; `getTask({id})` liefert die vollständige aufrufbare Task (dieselbe Referenz), ohne Zustand oder Historienarrays einzubetten. Nur Aufgaben mit Zustand bieten `task.watch()` und `task.readHistory({cursor?,limit?})`, und historische `items` sowie der `SharedFlow` liefern denselben State-Typ. Dokumentieren Sie Abbruch, wiederholtes Warten und bereits abgeschlossene Aufgaben. Fortschritts-Hooks dienen der Anzeige. Agenten dürfen nicht auf wiederholte Statusabfragen angewiesen sein.

Warte innerhalb desselben `exec` auf Promises. Unabhängige Aufgaben lassen sich mit `Promise.all` parallel abwarten. Skill-Actions verwenden den einheitlichen Task-Vertrag: `Task<Controller>` oder `ValueTask<Controller, State>`. Nach Aktivierung von `Subagents` liefert `subagentSpawn` ein `ValueTask<SubagentController,SubagentOutput>`. Lies mit `task.watch()` einen `SharedFlow`, mit `task.readHistory({cursor?,limit?})` die Historie und fordere mit `task.controller.cancel()` den Abbruch an. `api.Outbox.listTasks()` liefert das vollständige `Task[]` einschließlich über Erweiterungen registrierter Aufgaben, und `api.Outbox.getTask({id})` liefert dieselbe Referenz. Die Inbox stellt nur Benachrichtigungen zu, nicht die parallele Aufgabenverfolgung. Nur Aufgaben mit Zustand bieten `task.watch()` und `task.readHistory({cursor?,limit?})`; historische `items` und der `SharedFlow` liefern denselben State-Typ. Normale Nachrichten können weiterhin separat eintreffen.

```js
const workers = await api.Skills.open("Subagents")
const task = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-temporary"},
  name: "Calendar", message: "Read the notes and report three open questions. Do not modify any files."
})
const page = await task.readHistory()
const initial = page.items[0]
if (!initial) throw new Error("Subagent initial state is unavailable")
await api.Communications.sendMessage({to: initial.id, text: "Please include your sources."})
for await (const update of await task.watch()) {
  if (update.status !== "running") return update
}
```

`task.id` ist die Lauf-ID. Die zuerst empfangene `SubagentOutput.id` gibt die Worker-ID für Nachrichten an; `SubagentOutput.run` ist die Lauf-ID. Die Worker-ID ist auch über `subagentList` verfügbar.

PresetAgent ruft `api.Storage.getContainer("preset")` auf. Lies `catalog/root` in der schreibgeschützten `catalog.library` und trage den gewählten URL in `agentTemplates[role]` im Datensatz `preset/root` von `preset.library` ein. Der Store `preset` in `preset.library` und der Store `template` in `templates/<role>.library` sind hostverwaltete echte Arbeitsversionen, die mit dem Standard `api.Library.transform` bestätigt werden; beim Bearbeiten einer Vorlage speichert der Host eine Kopie in der aktuellen Vorlage, geprüfte Bestätigungen wirken ab dem nächsten Zug, und unveröffentlichte Diagnosen bleiben zur weiteren Reparatur in `db.diagnostic`. PresetAgent liest die integrierte Dokumentation über `api.Storage.getLibrary("manual")` in `Library`. `api.Outbox.getTask({id})` liefert dieselbe Aufgabenreferenz und `api.Outbox.listTasks()` die vollständige Liste. Lies Fortschritt und Berichte mit `task.watch()` oder `task.readHistory({cursor?,limit?})`; die Inbox stellt nur Benachrichtigungen zu, keine parallele Aufgabenverfolgung.

Sende Folgeanweisungen mit `api.Communications.sendMessage` und der Subagent-ID als `to`. Veröffentliche Chatnachrichten mit der aktuell erlaubten Funktion `chatSend`. Der optionale Parameter `attachments` von `chatSend` und `sendMessage` ist ein berechtigtes `AssetURL[]`, zum Beispiel `[assetUrl]`. Jeder Eintrag ist ein Objekt `{type:"asset",href:...}` und gewährt dem Empfänger Lesezugriff. Der Nachrichtentext `text` bleibt Text. Verwende darin `assetUrl.href` für einen Markdown-Link.

Lege neue Dateien direkt im geöffneten Entwurf an. `const container = await api.Storage.getContainer("pluginDraft")` liefert den Projektcontainer, `const file = await api.ContainerFS.getFile(container, path, {create:true})` die PathURL. Mit `const url = await api.ContainerFS.open(file, ["read","write"])` erhältst du die AssetURL. Schließe sie nach dem Schreiben in `finally` mit `await api.ContainerFS.close(url)`. Zum Löschen der Datei übergib die PathURL an `await api.ContainerFS.remove(file)`.

PresetAgent nutzt den gemeinsamen Arbeitsbereich der Vorlage (`/workspace`) und autorisierte Assets und kann im aktiven Plugin-Projekt Entwurfsdateien lesen oder erstellen. Er kann Downloads mit dem Host-Skill `Curl` als Asset speichern oder `search` und `openUrl` des Skills `Search` mit den eingerichteten Such- und Abrufdiensten sowie lokalem Browser als Ausweichweg verwenden.

Die Erstinstallation ist auf die aktuelle Vorlage beschränkt. Updates behalten den konfigurierten Bereich. Fordert der Nutzer die Entfernung an, entfernt `pluginUninstall` das installierte Plugin und lässt den Projektentwurf bearbeitbar.

## Alte Projekte übernehmen

Alte `PluginAgent`-Worker und ihre Aufzeichnungen bleiben schreibgeschützte Historie: Sie können keine Nachrichten mehr erhalten, nicht fortgesetzt, archiviert oder neu erstellt werden, und die alte Vorlage `agent-plugin` ist ebenfalls stillgelegt. Beim Öffnen einer Vorlage oder ihrer Plugin-Projektliste registriert der Host erkennbare Entwürfe alter Plugin-Projekte als Kopien und bewahrt Quellen, Paketname, Signiermaterial und bestehenden Bereitstellungseintrag, ohne das ursprüngliche Worker-Verzeichnis zu ändern. PresetAgent sucht mit `PluginDev.projectList()` nach Einträgen mit `legacy: true` und öffnet den zu reparierenden Entwurf mit `projectOpen({id})`.

Der Upgrade-Weg muss bei vollständig deaktiviertem Zielplugin funktionieren. Prüfe zuerst Quellen, Paketname, Signatur und Vorlagenbereich des ursprünglichen Projekts; lass das alte Paket deaktiviert und führe niemals seinen alten Einstiegspunkt aus, um es selbst zu migrieren. Bewahre die ursprüngliche Paketidentität und den Signierer; fehlt Signiermaterial, melde den Mangel, statt neu zu signieren oder Rechte auszuweiten. Debugge zuerst mit isolierten Daten, prüfe danach referenzierte Assets und Einstiegspunkte und kontrolliere nach einer Unterbrechung bereits wirksame Schritte, bevor du fortfährst. Siehe [Alte Plugins aktualisieren](packaging.md#alte-plugins-aktualisieren).
