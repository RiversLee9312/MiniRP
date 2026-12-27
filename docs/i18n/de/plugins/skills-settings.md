<a id="topic-1"></a>

# Skills und Einstellungen

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

```js
return (await api.Skills.list()).map(({url, active}) => ({url, active}))
```

Übergib die URL aus `api.Skills.list()` im Array `names` des Modellwerkzeugs. Plugin-Handler verwenden das beim Aufruf übergebene `api` und öffnen freigegebene Skills direkt mit `api.Skills.open(url)`. In beiden Kontexten gibt `api.Skills.inspect(url)` die berechtigten Actions und Hooks nach Namen zurück. Action-Einträge beschreiben Parameter und Ergebnisse, Hook-Einträge den Zustandstyp und die Abonnement-URL. Zum Lesen verwendest du das Hook-Feld am gebundenen Stub mit `current()`, `next()` oder einem Flow-Adapter. Gemeinsame Dokumentation enthält die Mitglieder, die der Aufrufer lesen darf.

Eine eindeutige direkte Eigenschaft wie `api.Ripgrep` verweist auf denselben Stub wie `await api.Skills.open("Ripgrep")` oder der SkillURL. Für einen Skill mit Service liefert auch `api.Actions.stub(service)` diesen Stub. Bei Namenskonflikten verwende die vollständige SkillURL.

Das reflektierte Feld `kind` beschreibt den Aufruf eines Members. Gewöhnliche RPC-Action geben ein Promise zurück, Streaming-Action ein AsyncIterable, und als StateFlow oder SharedFlow deklarierte Member folgen dem jeweiligen Flow-Vertrag. Eine Standard-Action kann auch einen Flow zurückgeben: Ihr Ergebnistyp erfasst `format: "action-flow"` und `resultFlow`, und Skripte erhalten einen an die aktuelle Ausführung gebundenen StateFlow oder SharedFlow; ein gewöhnliches AsyncIterable ist kein Flow. Eine Standard-Action kann auch den einheitlichen Task-Vertrag nutzen: `Task<Controller>` oder `ValueTask<Controller, State>`; alle Aufgaben bieten `task.controller.cancel()`, und nur Aufgaben mit Zustand bieten `task.watch()` und `task.readHistory({cursor?,limit?})`. `kind` ist eine offene registrierte Aufgabenart. Öffentliche Outbox-Operationen sind nur `api.Outbox.listTasks()` und `api.Outbox.getTask({id})`: `listTasks()` liefert das vollständige `Task[]` einschließlich über Erweiterungen registrierter Aufgaben, und `getTask({id})` liefert dieselbe aufrufbare Task-Referenz, ohne Zustand oder Historienarrays einzubetten. Historische `items` und der `SharedFlow` liefern denselben State-Typ. Die generischen States sind `ShellOutput`, `ExecOutput` und `SubagentOutput`. `Workspace.startShell()` gibt `ValueTask<ShellController,ShellOutput>` zurück und öffnet keinen `StateFlow` mehr; die früheren `Communications.outboxStatus`/`cancelCall` und `watchRun`/`cancelRun` in `Subagents` sind nicht mehr öffentlich. Lokale SDK-Helfer wie `Actions.stub` sind synchron. Das SDK kennzeichnet von Rolle, Aktivierung, Anbieter oder Berechtigungen abhängige Fähigkeiten als optional. Prüfe sie vor dem Aufruf über `Skills.open`, `Skills.inspect` oder das Vorhandensein des Members.

Harness und integrierte Plugins registrieren und binden öffentliche Actions und Hooks über deren zuständigen Skill. Erkennung, Dokumentation, Bindung, Ausführung und Abonnements verwenden denselben registrierten Vertrag. Host-Abkürzungen nutzen dieselbe autorisierte Bindung. Siehe [Plugins und Skills](foundations.md).

<a id="skill-description"></a>

Bei standardmäßig aktiven Skills steht die `description` ab der ersten Modellanfrage im System-Prompt. Sichtbare inaktive Skills bieten eine Kurzbeschreibung. Aktiviere sie mit dem separaten Werkzeug `activateSkill` für die nächste Modellanfrage.

Erkläre in einem Satz in `description`, wann der Skill zum Einsatz kommt. Ergänze bei Bedarf wenige kurze Stichpunkte.

- Die wichtigste Aufrufabfolge mit der ersten Action und dem nächsten Schritt.
- Das Verhalten, das am ehesten missverstanden wird, etwa wann eine angenommene Anfrage abgeschlossen ist.
- Einschränkungen, die für die Nutzung entscheidend sind, etwa Geltungsbereich, Seiteneffekte oder Berechtigungen. Nutze `important` für einen besonders wichtigen Hinweis.

Hinterlege die AssetURL der öffentlichen Dokumentations-Library unter `documentation`. Der Host stellt sie mit dem aktiven Skill bereit. Dokumentiere jede Action, jeden Hook und jede lokale Eigenschaft unter `actions/<actionName>`, `hooks/<fieldName>` und `properties/<propertyName>` mit `description`, optional `usage` und `examples`; die Anleitung steht in `documentation/root`. Beschreibe Mitglieder im TypeScript-JSDoc. Bei der Veröffentlichung ergänzt der Packager die Vertragsfelder aus dem TypeScript-Dienst und lehnt fehlende, zusätzliche oder abweichende Einträge ab.

```json
{
  "name": "Reports",
  "description": "Record a shift handoff.\n- Submit it with report.\n- Read ready for the saved status. It starts empty.",
  "important": "Keep credentials out of reports.",
  "access": {"agents":["chat"]},
  "service": { "type": "action", "href": "minirp://actions/example.reports/reports" },
  "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" }
}
```

Rufe im Code Mode des Agenten `activateSkill` mit `{"names":[{"type":"skill","href":"minirp://skills/example.reports/Reports"}]}` auf. Lies den benötigten Eintrag im nächsten `exec`.

```js
const skill = { type: "skill", href: "minirp://skills/example.reports/Reports" }
const {documentation: url} = await api.Skills.inspect(skill)
await using db = await api.Library.read(url)
return await db.get("actions", "report")
```


[TypeScript → Skill](getting-started.md) · [SDK](README.md)

<a id="topic-3"></a>

## Darstellung von Werkzeugspuren

Ergänze `presentation` in `skills[].display.<method>`, um in Android- und WebUI-Werkzeugspuren schreibgeschützte OpenUI-Karten anzuzeigen. `arguments` und `result` bestimmen die Karten für Argumente und Ergebnis. Eine von beiden genügt. Ihre Werte sind die `id` aus `cards` auf oberster Ebene desselben signierten Manifests. Sie können getrennt von Antwortkarten deklariert werden. Karten für Spuren lassen das Feld `state` aus.

Ein Werkzeug `report` deklariert beispielsweise `"presentation": {"arguments":"report-input", "result":"report-output"}`. Die zugehörigen Karten werden im selben Manifest deklariert.

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` enthält Argumente oder Ergebnis dieses Werkzeugaufrufs. Nach JSON-Parsing wird ein Objekt, Array, eine Zahl, ein boolescher Wert, eine Zeichenfolge oder `null` übergeben. Bei reinem Textergebnis erhält die Karte eine Zeichenfolge. Im Beispiel enthalten die Argumente `line` und das Ergebnis `value.line`.
- `$tool` ist der vom Host gelieferte vollständige Werkzeugname, etwa `report`. `$phase` ist `arguments` oder `result`.
- `$title` ist der lokalisierte Kartentitel zur direkten Anzeige. `$locale` ist die Sprachkennung der aktuellen Darstellungsanfrage oder eine leere Zeichenfolge, falls keine angegeben wurde.
- Deklariert die Karte `labels`, liest du übersetzte Feldtitel und Hinweise über `$labels.<key>`. Normale Antwortkarten verwenden denselben [Vertrag zur Kartenlokalisierung](state.md#topic-4).
- Zu den Komponenten für Spuren gehören `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title` und `ToolFacts`. Schreibgeschützte Seiten deaktivieren Aktionen. Die Inhaltssicherheitsrichtlinie blockiert Netzwerk-, Bild- und Asset-Zugriffe sowie Worker. Reine Ausdrücke können Anzeigewerte berechnen. Übergib Argumente und Ergebnisse als Kartendaten und halte das signierte OpenUI-Programm unverändert.
- Das Modell erhält die ursprüngliche Werkzeugdefinition und den Rückgabewert. Der Rohtext von Argumenten und Ergebnis lässt sich aus der Spur kopieren. Ohne Darstellungsdeklaration, bei fehlender Karte, Render- oder Werkzeugfehlern oder überschrittenem Datenlimit zeigt der Host den ursprünglichen Text oder das JSON.

Rufe das Werkzeug in einem echten Chat auf. Klappe die Spur aus und prüfe Argumente, Ergebnis und Kopieren der Rohdaten. Löse einen Fehler aus oder verwende eine nicht darstellbare Karte und prüfe die Les- und Kopierbarkeit des Rohtexts. Prüfe lange Felder am Telefon oder in einem schmalen Fenster. Ein vollständiges Manifest bietet das [Beispiel zum Terminalstatus](../../../../examples/room-status/plugin/manifest.jsonl).

`ToolFacts(rows, status, note, more, less)` dient schreibgeschützten Spuren. Übergib bis zu 18 Felder der Form `{label, value, mono?}`. Titel und Werte sind reine Zeichenfolgen, `mono` stellt den Wert nichtproportional dar. Text ist auswählbar. Lange Felder klappen einzeln auf. Leere `status` und `note` werden ausgeblendet. `more` und `less` beschriften das Auf- und Zuklappen. Übersetzungen können über `$labels` der Karte bereitgestellt werden.

<a id="topic-4"></a>

## Einstellungen

[`api.Storage.getContainer("plugin")` → `settings.library` → `settings`](state.md) · `settings.changed`

<a id="topic-5"></a>

### Secrets API

Konfigurieren Sie ID, vertrauenswürdige HTTPS-Ressource und HTTP-Methode in den Plugin-Details. Deklarieren Sie secrets, http und alle Ursprünge. Der Host bindet die Schlüssel an Paket und Signatur. Plugins können keine Schlüssel lesen oder setzen und das Ziel nicht ändern. Verwenden Sie keine Dienste, die Anfrageheader zurückgeben.

```ts
const id = "reports"
const status = await api.Secrets.status({ id })
if (status.authorized) {
  const { status, body } = await api.Secrets.request({ id })
}
```

[OAuth 2.0 Device Authorization Grant](https://www.rfc-editor.org/rfc/rfc8628) · `api.Secrets.authorize({id})` → `{ verificationUri, userCode, interval, expiresIn }` → `await api.Secrets.waitForAuthorization({id})` → `{ authorized: true }` · `api.Secrets.poll({id})` → `{ authorized, interval? }` · [`api.Secrets.refresh({id})`](https://www.rfc-editor.org/rfc/rfc6749#section-6) · [`api.Secrets.revoke({id})`](https://www.rfc-editor.org/rfc/rfc7009)

Die Such- und Webabrufeinstellungen von Base verwenden denselben Speicher mit Dienstnamen als Schlüssel-IDs. Windows nutzt die DPAPI des aktuellen Nutzers, Android den Android Keystore und Linux einen Schlüssel im privaten Konfigurationsverzeichnis des Nutzers zur Verschlüsselung.

Android und Desktop verwenden dieselbe in HarnessCore integrierte Einstellungsdeklaration `minirp.base`. Sie liefert Gruppen, Seitenreihenfolge, Abrufoptionen und Open-Source-Lizenzen. Links der Deklaration öffnen Host-Editoren für Modelle, Anbieter und plattformspezifische Einstellungen.

| Knoten `type` | Felder und Verhalten |
| --- | --- |
| `group` | Deklariert mit `items` untergeordnete Knoten unter einem gemeinsamen Titel. |
| `page` | Deklariert mit `items` eine eigenständig zu öffnende Unterseite. |
| `boolean` | `default` ist ein boolescher Wert mit Schalterdarstellung. |
| `choice` | `options:[{value,title}]` mit 1–20 Einträgen. `default` kann den voreingestellten Optionswert festlegen. |
| `text` | `default` ist eine Zeichenfolge. `multiline:true` aktiviert mehrzeilige Eingaben mit bis zu 16.000 Zeichen. |
| `link` | `url: {handler:"open-report"}` bindet einen Handler, der in `actions.handlers` dieses Pakets registriert ist. Beim Anklicken sendet der Client Plugin-ID und Einstellungsschlüssel `key`. Der Host prüft die Berechtigung und ruft den Handler auf. |
| `markdown` | `content` verweist auf eine Asset-ID mit MIME-Typ `text/markdown`. Alternativ enthält `markdown` eingebetteten Text. Android lädt pro Seite höchstens 256 KiB. |
| `openui` | `assetUrl` ist ein AssetURL-Objekt für ein `text/plain`-Asset aus diesem Paket. Der Host liest die statische oder dynamische Ressource und zeigt OpenUI direkt in der Liste an. |

Callback-Bindungen aus Drittanbieter-Plugins bleiben in ihrem Paket. Der Client erhält die zur Interaktion nötigen Kennungen. Der Host stellt integrierte Einstellungslinks als HookURLs bereit. Bei der Migration erkennt der Packager ältere Textfelder `icon` und `assetUrl` sowie ältere Links und schreibt das aktuelle Format ins neue signierte Manifest.

Knoten verwenden ein paketweit eindeutiges `key` und benötigen außer bei Markdown ein `title`. Übersetze Titel, Beschreibungen, eingebettetes Markdown und Optionstitel per [Manifestlokalisierung](runtime.md#topic-6). Bestehende Sprachzuordnungen über `titles` bleiben nutzbar. Pro Gruppe sind 50 Einträge bei höchstens fünf Ebenen zulässig. Interne Einstellungsbindungen des Hosts sind integrierten Plugins vorbehalten.

Android zeigt mit dem optionalen Feld `icon` ein Einstellungssymbol an, etwa `"icon": {"type":"asset", "href":"minirp://assets/example.minichat.roomstatus/settings-icon"}`. Die URL verweist auf eine unter `Assets` im eigenen Paket deklarierte PNG-, JPEG- oder WebP-Ressource. Private Assets sind zulässig. Statische Dateien und dynamische Assets durchlaufen Asset-Stream und Scope-Prüfung des Hosts. Android liest bis zu 256 KiB.

OpenUI-Einstellungseinträge übernehmen Vorlagen-Scope und Sichtbarkeit des Assets. Der Host stellt der Karte die Zeichenfolgen `$appPlatform` und `$appVersion` für die Anzeige von App-Plattform und Version bereit.
