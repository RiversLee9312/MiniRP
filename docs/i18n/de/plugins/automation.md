<a id="topic-1"></a>

# Agenten, Ereignisse und Oberflächen mit Plugins verbinden

<!-- doc-languages -->
[简体中文](../../../plugins/automation.md) · [繁體中文](../../zh-TW/plugins/automation.md) · [English](../../en/plugins/automation.md) · [日本語](../../ja/plugins/automation.md) · [한국어](../../ko/plugins/automation.md) · [Español](../../es/plugins/automation.md) · [Français](../../fr/plugins/automation.md) · **Deutsch**
<!-- /doc-languages -->

Sagt der Nutzer „Das Tor auf der Brücke könnte gleich schließen“, kann ChatAgent in seiner Rolle bleiben und das Risiko über einen Skill melden. EnvAgent entscheidet, ob sich in der Welt etwas ändert. Eine Zustandskarte zeigt das Ergebnis. Das Gespräch ist der Einstieg, Regeln, Zustand und Darstellung haben jeweils eigene Aufgaben.

<a id="topic-2"></a>

## Ein vollständiger Ablauf

Nutze zum Einstieg das [Beispiel für den Terminalstatus](../../../../examples/room-status/plugin/). Es verwaltet den Dienststatus innerhalb eines Raums und zeigt folgenden Ablauf.

1. ChatAgent oder EnvAgent aktiviert `minirp://skills/example.minichat.roomstatus/Status`, um freigegebene Zustände zu lesen, Karten anzuzeigen und Änderungen mit `report` zu melden.
2. Der Agent ruft `report` mit einem kurzen neuen Status auf. Der JavaScript-Handler liest die aktuelle Revision, prüft die Eingabe und ruft `Library.transform` auf.
3. Nach erfolgreichem Speichern plant der Host `state.changed` ein. Der Handler vergleicht vorherigen und aktuellen Ereigniswert und bittet EnvAgent mit `api.Sessions.send` zu prüfen, ob die Welt fortschreiten soll. Die API bestätigt die Einreihung.
4. EnvAgent entscheidet anhand der Weltregeln über die Änderung. Aktiviere in gewöhnlichen Gesprächen `minirp://skills/example.minichat.roomstatus/Notifications` des Beispiel-Plugins und rufe `notifyStatus` auf. Das Plugin sendet ChatAgent mit `api.Sessions.insertSystemMessage` eine Systemnachricht. Im Ensemble benachrichtigst du einen Chat mit `api.Communications.chatSend` aus `Communications`. Mit `api.Communications.sendMessage` aus `Communications` schreibst du einem Agent im selben Room. Das Beispiel verwendet den Room-Scope, sodass mehrere Chats desselben Rooms den gleichen Terminalstatus lesen.
5. Der Agent ruft `api.OpenUI.show({skill: parseURL("minirp://skills/example.minichat.roomstatus/Status", "skill"), id: "station"})` auf und Android zeigt eine OpenUI-Karte. Spätere Änderungen aktualisieren die geöffnete Karte. Beim erneuten Öffnen eines alten Chats liest sie den aktuellen Zustand vom Plugin.

Klappe die Werkzeugspur von `report` aus, um die Meldung und den tatsächlich gespeicherten Wert zu sehen. Zwei schreibgeschützte Karten stellen beides dar. Die ursprünglichen Argumente und Ergebnisse bleiben kopierbar. Jede Karte erhält die Daten dieses Werkzeugaufrufs. Siehe [Darstellung von Werkzeugspuren](skills-settings.md#topic-3).

Baue das Beispielpaket, signiere es und aktiviere es in der Vorlage. Du kannst auch PresetAgent bitten, diese Anleitung zu lesen, einen Entwurf in der aktuellen Vorlage zu öffnen oder anzulegen, das Plugin zu debuggen und es auf deinen Wunsch zu veröffentlichen. Den manuellen Paketbau beschreibt der [Entwicklungsleitfaden](packaging.md).

Das Beispiel stellt über `manifest.library` und dessen `i18n` Einstellungen, Kartentitel und Skill-Texte in vereinfachtem Chinesisch bereit. Zur Laufzeit erzeugt es Fehlermeldungen für ungültige Statuseingaben anhand von `api.environment.locale` des Callbacks. Siehe [Lokalisierung von Manifest und Laufzeit](runtime.md#topic-6).

<a id="topic-3"></a>

## Zustand und Karten deklarieren

Im obersten `manifest.library` deklariert jeder Eintrag unter `stateEntries` die Felder `key`, `scope`, `description`, `initial` und optional `onChange`. `initial` ist ein JSON-Objekt mit anfänglicher Revision 0. Die Beschreibung erklärt dem Agenten Bedeutung und Einsatz des Zustands. Änderungen werden im fachlichen Handler geprüft.

Jeder Eintrag in `cards` deklariert `id`, `title`, `program` sowie optional `state` und `labels`. Trage unter `state` die Zeichenfolge `key` des Zustandseintrags ein. Das OpenUI-Lang-Programm referenziert mit `$line` das Feld `line` im Wert des Eintrags. Das Beispiel stellt über [Kartenlokalisierung](state.md#topic-4) die Werte `$title` und `$labels.current` bereit.

```json
{
  "stateEntries": [
    {"key":"station","scope":"room","description":"最新值班状态","initial":{"line":"尚无变化。"}}
  ],
  "cards": [
    {"id":"station","title":"值班状态","state":"station","program":"root = Col([Title(\"值班状态\", \"md\"), Text($line)])\n$line = \"尚无变化。\""}
  ]
}
```

Nutze vom Renderer unterstützte Komponenten. Formulare und Schaltflächen können die Nutzerauswahl über die OpenUI-Aktion zur Gesprächsfortsetzung dem Agenten übergeben. Dieser ruft das Fachwerkzeug des Plugins auf. Der Renderer verwaltet temporäre Formulardaten, das Plugin bestätigt und speichert dauerhaften Zustand.

`skills[].stateEntries` und `skills[].cards` begrenzen die freigegebenen Einträge und Karten. Nach der Aktivierung liefert `api.Skills.inspect` in Code Mode die schreibgeschützte `stateLibrary` und `cards`. Jeder Eintrag in `state` enthält `value`, `revision`, `scope`, `description`. Aktualisiere den Zustand über die von `skills[].service` exportierten Methoden.

```ts
const info = await api.Skills.inspect({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })
await using db = await api.Library.read(info.stateLibrary)
return await db.get("state", "station")
```

<a id="topic-4"></a>

## Karten im Entwurf debuggen

Nach Aktivierung von `PluginDev` im aktuellen Plugin-Projekt kann PresetAgent unter Android folgenden Ablauf selbstständig durchlaufen.

1. Öffne die schreibgeschützte Library unter `(await api.Skills.inspect("OpenUI")).catalog`. Lies `root` im Speicher `catalog`, prüfe `available` und suche in `text` nach Komponentensignaturen des Android-Renderers.
2. Schreibe die Karte in `manifest.library` des Entwurfs und zeige die deklarierte Karte mit `api.OpenUI.preview({id})` als Vorschau an. Die Vorschau signiert und lädt den Entwurf und liefert OpenUI-Diagnosen, gerenderten Text, Abmessungen, horizontalen Überlauf und Bedienelemente. Mit `width` und `dark` prüfst du verschiedene Layouts und helle oder dunkle Themes.
3. Übergib als `handler` die HookURL des paketinternen Handlers, zum Beispiel `parseURL("minirp://hooks/<owner>/<handler>", "hook")` mit den tatsächlichen Kennungen, und gib `event` an, um zuerst den Entwurfs-Callback mit Testdaten auszuführen. Gewöhnliche Sitzungen verwenden dieselbe virtuelle ID für Chat und Room, `ensemble: true` verwendet unterschiedliche IDs. Jede Vorschau beginnt mit eigenem temporärem Speicher.
4. Entnimm der Vorschau die Beschriftungen der Bedienelemente und spiele mit `steps` bis zu sechs Schritte nach. Ohne `value` wird das Element angeklickt. Native Eingabefelder mit direkter Wertzuweisung akzeptieren auch `value`. Prüfe jede Interaktion, Darstellung und Zustandsänderung. Beim Absenden von Formularen und Öffnen von Links zeichnet die Vorschau Aktion und Argumente zur Prüfung der Nutzdaten auf.
5. Modelle mit Bildeingabe können `screenshot: true` übergeben. Der Host erfasst die Karte nach der Interaktion und hängt das PNG an die nächste Modellanfrage an. Bei langen Karten erfasst er die erste Bildschirmseite. Das Ergebnis enthält `cropped`.
6. Ermittle das aktuelle Plugin-Projekt mit `await api.Storage.getContainer("pluginDraft")`, hole die PathURL des Quelltexts mit `api.ContainerFS.getFile` und nutze bei Bedarf `api.Ripgrep.search` und `api.Ripgrep.replace`, um Stellen zu finden, zu korrigieren und dieselbe Vorschau zu wiederholen. Wird eine Veröffentlichung verlangt, übermittle mit `pluginPublish` einen eigenständig ausführbaren Action-Test. Zeige die Karte über den passenden Skill in einem Chat der Zielvorlage und prüfe eine echte Interaktion. Testrollen und Einstiege stehen unter [Ein bereitgestelltes Plugin prüfen](packaging.md#topic-6).

Die Vorschau verwendet dieselbe Android-WebView und dieselben OpenUI-Komponenten wie der Chat. Sie liefert offline strukturierte Ergebnisse. Entfernte Bilder und Kartenkacheln benötigen im tatsächlichen Einsatz Netzwerkzugriff. Die Desktop-WebUI öffnet die interaktive Vorschau im Browser.

<a id="topic-5"></a>

## Lesen, aktualisieren und abonnieren

- `await api.Storage.getLibrary("state", scope)` → `await api.Library.read(url)` → `await db.get("state", key)` → `{key,value,revision}`
- [`await edit.put("state", {revision,value}, key); await edit.finish()`](state.md)
- Das optionale `onChange` nutzt eine Hook-URL dieses Pakets. Das Ereignis enthält `name:"state.changed"`, `key`, `scope`, `revision`, `value` und `previous`. Es tritt nach erfolgreicher Speicherung ein. Halte wiederholte Aktionen idempotent und unterdrücke doppelte externe Nebenwirkungen anhand der verarbeiteten Revision oder fachlichen ID.
- `current()` liest den letzten Zustand, vor der ersten Ausgabe ist er `undefined`. `next()` wartet auf einen neuen Wert. `api.Hooks.stateFlow(field)` verbindet aktuellen Zustand und zusammengefasste Änderungen. `api.Hooks.sharedFlow(field)` liefert neue Ereignisse einschließlich Duplikaten. Über mehrere Runden hinweg abonniert `api.Communications.subscribeFlow({flow})` einen vom Host unterstützten Flow. Bewahre seine `id` für `unsubscribeFlow({id})` auf. Die Sitzung stellt das Abonnement beim erneuten Öffnen wieder her. Neue Nachrichten fordern einen Agent-Start an, vorbehaltlich Pausen und Zugriffsrechten.
- Agenten fordern Änderungen über die Fachwerkzeuge des Plugins an. Nach Prüfung der Bedingungen schreibt das Plugin in seinen Speicher. Die Projektion in der Sitzungs-DB dient zum Lesen und Abonnieren. Maßgeblich ist der Plugin-Zustand.

<a id="topic-6"></a>

## Den passenden Geltungsbereich wählen

| Scope | Geeignete Daten | Beispiel |
| --- | --- | --- |
| `session` | Privater Arbeitszustand eines Agenten. | Ermittlungshinweise einer Figur. |
| `room` | Gemeinsame Daten aller Chats eines Ensemble-Rooms. Bei gewöhnlichen Gesprächen mit Chat identisch. | Torstatus für den ganzen Raum. |
| `chat` | Daten eines einzelnen Chats. | Ermittlungsnotizen nur für den Chat der Kommandobrücke. |
| `preset` | Gemeinsame Konfiguration oder Unterlagen einer Vorlage. | Liste verfügbarer Karten. |

Im Ensemble ist `api.environment.room` die ID des umgebenden Rooms, `chat` die ID des aktuellen Chats darin und `participant` die aktuelle Figur. In der Raumliste kann `room` ohne `chat` vorliegen. Figuren sprechen mit `api.Communications.chatSend` in ihren Chats. EnvAgent verwaltet Mitgliedschaften über die `chats`-Library.

`current()` liest den letzten Zustand, vor der ersten Ausgabe ist er `undefined`. `next()` wartet auf einen neuen Wert. `api.Hooks.stateFlow(field)` verbindet aktuellen Zustand und zusammengefasste Änderungen. `api.Hooks.sharedFlow(field)` liefert neue Ereignisse einschließlich Duplikaten. Über mehrere Runden hinweg abonniert `api.Communications.subscribeFlow({flow})` einen vom Host unterstützten Flow. Bewahre seine `id` für `unsubscribeFlow({id})` auf. Die Sitzung stellt das Abonnement beim erneuten Öffnen wieder her. Neue Nachrichten fordern einen Agent-Start an, vorbehaltlich Pausen und Zugriffsrechten.

<a id="topic-7"></a>

## Wartbare Integrationen gestalten

Benenne Ereignisse nach ihrer fachlichen Bedeutung, etwa „Übergabe bestätigt“ oder „Hinweis überprüft“. Das auslösende Werkzeug prüft Eingaben und Berechtigungen. Nur EnvAgent bekannte Regeln bleiben auf der Umgebungsebene. Teile einer Figur die für sie relevanten Folgen und deren Ursprung mit. Tausche Ereignisse und Inhalte zwischen Plugins mit `api.Hooks.source<T>(service).ready.emit(value)` und signierten Assets aus. Binde Schaltflächen an vorhandene fachliche Operationen, damit Auswahl, Anzeige und Agentenaufrufe dieselben Regeln verwenden.

Prüfe mindestens eine normale Änderung, doppelte Eingaben, parallele Schreibzugriffe, fehlenden Raumkontext, gleichnamige Schlüssel zweier Chats desselben Rooms, Scope-Entzug und erneutes Öffnen eines bestehenden Chats. Prüfe tatsächlichen Zustand und sichtbares Ergebnis. Die Einreihung bestätigt nur den Eingang in die Warteschlange. Teste Ensemble-Grenzen mit zwei Chats desselben Rooms und mindestens einer Figur, die nur einem davon angehört.

Ensemble-Figuren werden parallel vorbereitet. Solange der Room geöffnet ist, verarbeiten Figuren Nachrichten ihrer Szenen und können auch beim Wechsel oder Verlassen der Szenenansicht Werkzeuge auslösen. Deklariere gemeinsamen Vorbereitungs- und Einstiegszustand im Manifest oder initialisiere ihn idempotent beim ersten nutzenden Werkzeug. `Hooks.onRoomLoaded` wird nach Abschluss der Eröffnung asynchron zugestellt und eignet sich für Vorgänge, die erst dann beginnen sollen. Behandle parallele Änderungen anhand der Revision. Start- und Endereignisse verschiedener Figuren können in unterschiedlicher Reihenfolge eintreffen.
