<a id="topic-1"></a>

# Einstieg in die Plugin-Entwicklung

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Der erste Entwurf mit PluginAgent

Angenommen, eine Figur soll ihren Dienststatus melden können. Wähle ein sichtbares Ergebnis: Nach der Eingabe „Übergabe abgeschlossen“ soll genau das auf der Zustandskarte stehen. Richte Dokumentationssuche, Quelltextänderung und Test an diesem Vorgang aus. Ist ein Feld oder Verhalten unklar, lies die betreffende Originalstelle und probiere eine Eingabe aus.

1. **Vertrag nachschlagen.** Rufe `activate_skill({"name":"plugin-docs"})` auf. Ab der nächsten Modellanfrage steht `plugin_docs` bereit. Verwende etwa `{"topic":"schema","query":"stateEntries","length":1000}` für Manifestfelder und `{"topic":"state","query":"state.set","length":1000}` für Zustandsänderungen. Das zurückgegebene `next_offset` dient beim nächsten Aufruf als `offset`. Behalte zum Weiterlesen `topic` bei und lasse `query` weg. `found:false` bedeutet, dass der Text nicht gefunden wurde. Versuche einen anderen Feldnamen oder ein anderes Thema.
2. **Zugewiesenen Quelltext öffnen.** Aktiviere `plugin-dev` und rufe `plugin_file_list({})` auf. Neue Entwürfe enthalten bereits `manifest.json` und `index.js`. Das Ergebnis nennt für jeden Paketpfad eine Asset-URL. Aktiviere `assets` und lies die Datei mit `grep` unter Angabe des unveränderten `url`, von `pattern:"^"` und eines kleinen `limit`. Ersetze dann mit `text_edit` das gerade gelesene `old_string` durch `new_string`. Erhalte die vom Host zugewiesenen `id`, `packageName` und `presetId`. Debugging und Veröffentlichung lesen jeweils die neuesten Inhalte der verknüpften Assets.
3. **Zunächst eine Action ausführen.** Eine Action ist ein Plugin-Handler mit eigener URL. Es folgen zwei Manifestfelder des Dienststatus-Beispiels. Übernimm sie in `manifest.json` des Entwurfs, ohne Identität und Einstiegspunkt zu ändern. Ersetze `<packageName>` im Beispiel durch den Paketnamen des Projekts. `agents` erlaubt ChatAgent die Aktivierung des Skills, `parameters` beschreibt die zulässigen Werkzeugargumente.

   ```json
   {
     "actions": { "handlers": { "report": "report" } },
     "skills": [{
       "name": "duty",
       "description": "报告值班状态",
       "agents": ["chat"],
       "tools": [{
         "name": "report",
         "description": "提交一条值班状态",
         "parameters": {
           "type": "object",
           "properties": { "line": { "type": "string" } },
           "required": ["line"]
         },
         "handler": "minirp://actions/<packageName>/hooks/report"
       }]
     }]
   }
   ```

   Füge den Handler in `index.js` des neuen Entwurfs nach dem vorhandenen `globalThis.handlers = {};` hinzu.

   ```js
   globalThis.handlers.report = function (event) {
       const line = String(event.arguments?.line ?? "").trim();
       if (!line) throw new Error("请填写值班状态");
       return { line };
   };
   ```

   Aktiviere `plugin-dev` und rufe `plugin_debug` auf. Ersetze `<packageName>` in der folgenden URL durch den soeben gelesenen Paketnamen. `report` entspricht dem Zuordnungsschlüssel im Manifest.

   ```json
   {
     "handler": "minirp://actions/<packageName>/hooks/report",
     "event": { "arguments": { "line": " 已交班 " } }
   }
   ```

   Erwartet wird `{"ok":true,"result":{"line":"已交班"}}`. Eine Eingabe aus einem Leerzeichen sollte „请填写值班状态“ („Dienststatus eingeben“) ergeben. Korrigiere den Code anhand des tatsächlichen Ergebnisses oder Fehlers und teste dieselbe Eingabe erneut. Mit nur `{}` lädt das Werkzeug lediglich das Skript. Den Vertrag für Werkzeugaufrufe im echten Chat findest du mit `topic:"api", query:"skill.tool"`.
4. **Eigentliche Funktion anbinden.** Nun sollen Zustand gespeichert und Karte angezeigt werden. Suche mit `topic:"automation", query:"声明状态和卡片"` nach Deklarationen und Rendering-Beispielen. Ermittle mit `plugin_card_catalog` die Komponenten und übergib dem Android-Werkzeug `plugin_card_preview` die Karten-`id`, das Test-`handler` und `event`. Prüfe, ob der gerenderte Text den gespeicherten Wert enthält. Spiele bei interaktiven Karten einen Schritt mit dem zurückgegebenen Namen des Bedienelements nach und prüfe Aktionsparameter und Ergebnis. Siehe [Karten im Entwurf debuggen](automation.md#topic-4).
5. **Nach der Bereitstellung erneut prüfen.** Ist die Bereitstellung beauftragt, übergib in `plugin_publish` die geprüften Werte `handler` und `event` sowie `expected_result_json: "{\"line\":\"已交班\"}"`. Der Host prüft signierten Entwurf und installierte Version mit derselben Eingabe. Prüfe den Rückgabewert `verification`, Aktivierungszustand und Scope, dann den echten Einstieg. Nenne PresetAgent die Testrolle oder Ansicht, die Eingabe und das erwartete Ergebnis. Siehe [Ein bereitgestelltes Plugin prüfen](packaging.md#topic-6).

<a id="topic-3"></a>

### Integrierte Dokumentation nach Aufgabe lesen

- `development` enthält diesen Leitfaden und Anweisungen zu Paketierung, Installation und Debugging. Suche in `api` nach Methoden- oder Ereignisnamen für Berechtigungen, Argumente und Ergebnisse. `schema` ist das mitgelieferte JSON-Schema des Manifests.
- In `assets` kannst du mit `query:"## Assets"` Ressourcendeklarationen, Berechtigungen und Lesezugriffe direkt nachschlagen.
- `state` erklärt Zustands-Scopes, Revisionen und Karten. `automation` zeigt das Zusammenspiel von Skills, Ereignissen, Zustand und Karten mehrerer Agenten, einschließlich der Android-Kartenvorschau.
- Eignen sich strukturierte Werkzeugargumente oder Ergebnisse zur visuellen Darstellung, suche mit `topic:"api", query:"工具轨迹展示"` nach schreibgeschützten Kartendeklarationen und der Prüfung der Rohdaten-Ersatzansicht.
- `preset` erläutert Rollenverteilung, Suche und Arbeitsabläufe innerhalb einer Vorlage. Für Ensemble-Räume oder Agentensuche allein schlage entsprechend `rooms` oder `search` nach.

<a id="topic-4"></a>

## JavaScript mit mehreren Dateien

Setze in `manifest.json` den Wert `"entry": "index.mjs"` und importiere Paketdateien über relative Pfade. Das Beispiel deklariert in `actions.handlers` den Eintrag `"report": "report"`. Der Einstiegspunkt registriert die gleichnamige Funktion in `globalThis.handlers`.

`index.mjs`

```javascript
import { formatStatus } from "./lib/status.js";

globalThis.handlers = {
    report(event) {
        return formatStatus(event.arguments?.line);
    },
};
```

`lib/status.js`

```javascript
export function formatStatus(line) {
    return { line: String(line ?? "").trim() };
}
```

PluginAgent erstellt beide Quelldateien mit `create_asset`, wählt `text/javascript` und verknüpft sie mit `plugin_file_add` jeweils mit `index.mjs` und `lib/status.js`. Rufe nach Änderung des Manifest-Einstiegs `plugin_debug` mit `handler: "minirp://actions/<packageName>/hooks/report"` und `event: {"arguments":{"line":" 已交班 "}}` auf und prüfe, dass `line` den Wert `已交班` hat. Löse beim Migrieren älterer Entwürfe die alte Dateizuordnung erst nach erfolgreicher Prüfung des neuen Einstiegs. Prüfe nach der Veröffentlichung mit derselben Eingabe `verification`.

Löse Importpfade relativ zur Datei mit `import` auf. Verwende `./` oder `../`, exakte Groß- und Kleinschreibung und die Endung `.js` oder `.mjs`. Alle Module müssen im selben signierten Paket liegen. Für ältere MiniRP-Versionen veröffentliche weiterhin einen einzelnen `.js`-Einstieg.

<a id="topic-5"></a>

## Ein Plugin lokal entwickeln

Zum Signieren und Paketieren ist das [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0) erforderlich. Die Version steht in [global.json](../../../../global.json). Für reine JavaScript-Plugins genügen Editor und SDK. Für TypeScript oder Drittmodule installiere zusätzlich [Node.js LTS](https://nodejs.org/) und einen Bundler deiner Wahl. Android-Plugins benötigen mindestens Android 10. Die interaktive Desktop-App verwendet denselben V8-API-Vertrag.

Aktiviere die JavaScript-Typprüfung im Editor oder binde das [JavaScript-SDK](../../../../sdk/javascript/) als Arbeitsbereichsabhängigkeit ein. Das SDK enthält TypeScript-Deklarationen, URL-Hilfen, [Lokalisierungshelfer für die Laufzeit](runtime.md#topic-7) und das Manifest-Schema. Ins Paket gehören Manifest, Einstiegspunkt, interne Module und deklarierte Ressourcen. TypeScript, npm-Konfiguration und Abhängigkeitsverzeichnisse bleiben außerhalb.

<a id="topic-6"></a>

## Mit einem Beispiel beginnen

Das [Beispiel Stream assets](../../../../examples/stream-assets/plugin/) enthält einen paketierbaren Einstiegspunkt, eine dynamische Ressource, Ereignisquelle, Abonnenten und eine ressourcengesteuerte Einstellungsseite. Der Einstieg registriert Funktionen am globalen Objekt. Der Host ermittelt die Deklaration zur Actions-URL und ruft den dort gebundenen Exportnamen auf.

    globalThis.handlers = {
        async run(event, api) {
            const resource = await api.assets.open(api.assets.url("sample"));
            let size = 0;
            for await (const chunk of resource.body) size += chunk.byteLength;
            return { size };
        }
    };

Für die statische Typprüfung per SDK kannst du den folgenden JSDoc an den Anfang der Quelldatei setzen. Ersetze den relativen Beispielpfad durch den tatsächlichen SDK-Pfad deines Projekts.

    /** @typedef {import("../../../sdk/javascript/index.js").MiniRPApi} MiniRPApi */
    /** @type {import("../../../sdk/javascript/index.js").Handler} */
    async function run(event, api) {
        return { chat: api.environment.chat ?? null };
    }
    globalThis.handlers = { run };

Für TypeScript oder npm-Abhängigkeiten wähle ECMAScript 2022, das Ausgabeformat IIFE und weise den Einstiegspunkt `globalThis.handlers` zu. Führe beispielsweise im Plugin-Arbeitsverzeichnis mit installiertem esbuild folgenden Befehl aus.

    npx esbuild src/index.ts --bundle --format=iife --target=es2022 --outfile=plugin/index.js

Der Host lädt nur den im Manifest angegebenen JavaScript-Einstieg. Nutze für Modelle, Netzwerk, Dateien oder persistente Daten des Hosts die entsprechende [Plugin-API](README.md).

<a id="topic-7"></a>

## Plugin-Entwicklung in einer Vorlage delegieren

Beschreibe im Vorlagengespräch den gewünschten Einstieg, das sichtbare Ergebnis und ob das Plugin bereitgestellt werden soll. Mit `subagent` delegiert PresetAgent Aufgaben, verfolgt bestehende Projekte weiter, wartet auf Ergebnisse und archiviert sie. Ein eigener PluginAgent liest je Projekt die Dokumentation, bearbeitet Quelltext, debuggt und stellt bereit. Quelldateien, Signaturidentität, Gespräch und Erinnerungen bleiben mit der Vorlage erhalten und sind nach Archivierung wiederherstellbar. Für Rollenverteilung, Suche oder Ensemble-Räume kann PresetAgent `preset-docs` aktivieren und `preset_docs` aufrufen.

`subagent_wait` liefert den momentanen Stand. Wird PluginAgent später fertig oder schlägt die Aufgabe fehl, erreicht das Ergebnis oder der Fehler den zuständigen PresetAgent als Systemnachricht. Während einer laufenden Runde unterbricht sie per steer die Modellanfrage und setzt dieselbe Runde fort. Ist die Runde beendet, startet die aktuelle Vorlage automatisch eine Folgerunde. Bei geöffneter anderer Vorlage wartet die Meldung auf das erneute Öffnen der ursprünglichen. Bereits von `subagent_wait` zurückgelieferte und verarbeitete Ergebnisse werden dedupliziert.

Bei längerer Unterbrechung der Modellverbindung erreicht die Aufgabe den Zustand `interrupted`. Nach Wiederherstellung kann PresetAgent mit `subagent_send` Folgeanweisungen an dieselbe PluginAgent-ID senden. Entwurf, Sitzung und Aufzeichnungen abgeschlossener Werkzeugaufrufe bleiben erhalten.

Aktiviere zum Hinzufügen einer Datei `assets` und schreibe neue Inhalte mit `create_asset` und `text`, oder kopiere eine vorhandene Ressource mit `source_url`. Verknüpfe das zurückgegebene `url` anschließend per `plugin_file_add` mit dem paketrelativen Pfad `path`. So werden aus temporären Ressourcen persistente Dateien. Um eine Zuordnung zu lösen, übergib `plugin_file_remove` sowohl `url` als auch `path`. Das ursprüngliche Asset bleibt erhalten.

PresetAgent und PluginAgent derselben Vorlage können Asset-URLs austauschen und das Containerverzeichnis `/workspace` gemeinsam nutzen. PresetAgent kann empfangene Entwurfs-Assets lesen und aus dem tatsächlichen Einsatz Änderungen vorschlagen. Der ursprüngliche PluginAgent aktualisiert verknüpfte Quellen und testet erneut. Mit dem Host-Skill `curl` kann er Downloads als Assets speichern oder über den Skill `search` die Werkzeuge `search` und `open_url` mit den konfigurierten Such- und Abrufdiensten sowie lokalem Browser-Fallback aufrufen.

Die erste Bereitstellung gilt nur für die aktuelle Vorlage. Updates behalten den eingestellten Geltungsbereich. Bei einem Deinstallationsauftrag entfernt `plugin_uninstall` das installierte Plugin. Der Projektentwurf bleibt zur Bearbeitung erhalten.

## Mit dem integrierten SDK entwickeln

In der App dient `plugin-dev` zum Bearbeiten, Debuggen und Veröffentlichen von JavaScript-Plugins. Das Thema `sdk` in `plugin_docs` enthält Typdeklarationen, JavaScript-Hilfsfunktionen und das Manifest-Schema. Verknüpfe `minirp://assets/minirp.library/sdk-runtime` per `plugin_file_add` mit `lib/minirp-sdk.mjs` und importiere es im `.mjs`-Einstiegspunkt. Für die Typprüfung im Entwicklungscontainer kopierst du die SDK-Dateien mit `export_asset` ins Entwicklungsverzeichnis.
