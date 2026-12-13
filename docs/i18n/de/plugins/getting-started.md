<a id="topic-1"></a>

# Einstieg in die Plugin-Entwicklung

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Der erste Entwurf mit PluginAgent

Angenommen, eine Figur soll ihren Schichtstatus melden. Prüfe zuerst, dass der Aufruf mit „ Übergabe abgeschlossen “ den Text „Übergabe abgeschlossen“ zurückgibt. Prüfe den Vertrag, bearbeite den Quellcode und teste diesen Aufruf.

1. **Vertrag nachschlagen.** Aktiviere `library`. Rufe ab der nächsten Anfrage `skills.library.read_manual` über `exec` auf. Verwende etwa `{"topic":"schema","query":"stateEntries","length":1000}` für Manifestfelder und `{"topic":"state","query":"state.library","length":1000}` für Zustandsänderungen. Das zurückgegebene `next_offset` dient beim nächsten Aufruf als `offset`. Behalte zum Weiterlesen `topic` bei und lasse `query` weg. `found:false` bedeutet, dass der Text nicht gefunden wurde. Versuche einen anderen Feldnamen oder ein anderes Thema.
2. **Den zugewiesenen Quellcode öffnen.** `plugin-dev` + `assets` + `library`

   ```js
   const container = await skills["plugin-dev"].getContainer({})
   const fs = skills.containerFS
   const { files } = await fs.entries({container})
   const file = await fs.getFile({container, path:"manifest.library"})
   const url = await fs.open({file})
   const {results:[manifest]} = await skills.library.transaction({url, store:"manifest", operations:[{op:"get",key:"root"}]})
   await fs.close({url})
   return {files,manifest}
   ```

3. **Dienst schreiben.** Deklariere die Schnittstelle in `index.ts`, dokumentiere jede Methode mit JSDoc und registriere die Implementierung.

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

4. **Anleitung schreiben.** Lege `guide.library` mit `containerFS.getFile({container,path:"guide.library",create:true})` an. Öffne die Datei und übergib ihren AssetURL an die folgende Transaktion. Lege den Speicher nur bei einer neuen Datei an. Verwende bei vorhandenen Dokumenten `readwrite` und `put`. Schließe anschließend das Handle.

   ```js
   await skills.library.transaction({
       url, store:"documentation", mode:"versionchange", version:1,
       operations:[{op:"createStore"}, {op:"put", key:"root", value:{
           body:"Melde den Status mit report. Beispielsweise gibt {line:' Übergabe abgeschlossen '} den Wert {line:'Übergabe abgeschlossen'} zurück."
       }}]
   })
   ```

5. **Export und Zugriff deklarieren.** Übernimm die Angaben in `manifest/root` und behalte Identität und Einstiegspunkt bei. Ersetze `example.duty` durch den `packageName` des Entwurfs. Das Beispiel lässt Plugins mit demselben Signaturzertifikat zu. Erlaube ChatAgent mit `"agents":["chat"]` in `access`.

   ```json
   {
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"Schichtstatus melden.",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["same-signer"]}
     }]
   }
   ```

6. **Installiertes Plugin prüfen.** Schließe Projekthandles mit `skills.containerFS.close({container,path:"."})`. Prüfe Kompilierung, Manifest, Dokumentation und Einstiegspunkt mit `plugin_debug({})`. Öffne nach der Veröffentlichung `api.skills.open<Reports>("minirp://skills/example.duty/duty")` aus einem zugelassenen Plugin. Rufe `report` am Stub mit einer gültigen Eingabe und mit Leerzeichen auf. Prüfe mit einem anders signierten Plugin, dass dieses den Skill nicht finden oder aufrufen kann. Siehe [Paketierung und Bereitstellung](packaging.md).

<a id="topic-3"></a>

## Integrierte Referenz nach Aufgabe

Das Thema `skills` in `read_manual` enthält [Export und Zugriff](foundations.md) sowie das [Verzeichnis eingebauter Skills](host-skills.md). `schema` liefert das Manifest-Schema, `sdk-types` TypeScript-Deklarationen und `sdk` die mitgelieferten Hilfen. Methodensignaturen und Typen stehen in der Dokumentations-Library des jeweiligen Skills.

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

PresetAgent startet mit `subagent_spawn` aus `subagents` einen Subagent. Der Pflichtparameter `template` ist der Asset-URL einer SQLite-Library-Vorlage. Eingebaute Agents verwenden dieselben Datensätze. Die Rolle bestimmt die Berechtigungen. Namen und Anweisungen erweitern sie nicht. Copilot hat die Rolle `copilot`. Deklariere öffentliche Assets mit `application/vnd.sqlite3` aus dem eigenen Paket unter `agentTemplates`. `template/root` enthält `role`, `name` und `instructions`. Die eingebaute Entwicklungsvorlage ist `minirp://assets/minirp.base/agent-plugin`.

PresetAgent ruft `skills["preset-editing"].getContainer({})` auf. Lies `catalog/root` in `catalog.library` und trage den gewählten URL in `agentTemplates[role]` im Datensatz `preset/root` von `preset.library` ein. Beim Bearbeiten von `template/root` in `templates/<role>.library` speichert der Host eine Kopie in der aktuellen Vorlage. Beide Agents lesen `read_manual` aus `library`. Der fertige Bericht geht in den Posteingang des übergeordneten Agents.

Sende Folgeanweisungen mit `send_message` und der Subagent-ID als `to`. Veröffentliche Chatnachrichten mit `chat_send`. Beide akzeptieren autorisierte Asset-URLs als `attachments` und gewähren dem Empfänger Lesezugriff.

Erstelle zum Hinzufügen einer Datei ein Asset mit `create_asset`. `skills.containerFS.getFile({container,path,create:true,source})` liefert den FileURL. `open({file})` öffnet einen AssetURL. Schließe ihn danach mit `close({url})`. `remove({file})` entfernt die Entwurfsdatei und erhält das Quell-Asset.

PresetAgent und PluginAgent derselben Vorlage können Asset-URLs weitergeben und `/workspace` teilen. PresetAgent kann empfangene Entwurfs-Assets lesen und Änderungen vorschlagen. Der ursprüngliche PluginAgent bearbeitet und testet das Projekt. Speichere Downloads mit `curl` oder verwende den Skill `search` mit `search` und `open_url` für die eingerichteten Such- und Abrufdienste mit lokalem Browser als Ausweichweg.

Die Erstinstallation ist auf die aktuelle Vorlage beschränkt. Updates behalten den konfigurierten Bereich. `plugin_uninstall` entfernt das installierte Plugin, der Entwurf bleibt bearbeitbar.
