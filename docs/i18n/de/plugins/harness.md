<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · [English](../../en/plugins/harness.md) · [日本語](../../ja/plugins/harness.md) · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

Alle Funktionen geben ein Promise zurück. Optionale Ziel-IDs stammen standardmäßig aus `environment`. Fehlt der erforderliche Kontext, wird der Aufruf abgelehnt. Leseoperationen verwenden `offset` (ab 0) und `limit` (Standard 30, Bereich 1–100). Nachrichten haben die Form `{role,agent,text}`. Zurückgegeben werden nur Nutzer-, Assistenten- und Systemnachrichten mit höchstens 8.192 UTF-16-Codeeinheiten pro Text.

Presets, Rooms und Chats verwenden standardkonforme kleingeschriebene UUIDs, etwa `7844467a-14ae-48eb-8ef7-9c34d21b484d`. Bei einem gewöhnlichen Gespräch haben Room und Chat dieselbe UUID. Im Ensemble besitzen jeder Chat und der Room jeweils eine eigene. Plugins erhalten die tatsächlichen IDs aus der Environment oder einer Listen-API. Die SDK-Funktion `workspaceId(value)` prüft die Form gespeicherter oder extern übergebener Werte. Plugin-Schnittstellen lehnen alte Kurz-IDs ab. Lesbare Namen eignen sich zur Anzeige und zur Auswahl durch Nutzer.

| API | Berechtigung | Argumente und Ergebnis |
| --- | --- | --- |
| `harness.listPresets` | `harness.read` | `{offset?,limit?}` → `[{id,name}]`。 |
| `harness.listChats` | `harness.read` | `{preset?,room?,offset?,limit?}` → Chats einer gewöhnlichen Vorlage oder `[{id,name,members}]` innerhalb eines Ensemble-Rooms. `members` enthält Figuren-IDs. |
| `harness.getPreset` | `harness.read` | `{preset?}` → Vorlagenkonfiguration als JSON. |
| `harness.readChat` | `harness.read` | `{preset?,room?,chat?,offset?,limit?}` → `{id,room,preset,name,messages}`. Ensemble-Nachrichten können `participant` und `speaker` enthalten. |
| `harness.listRooms` | `harness.read` | `{preset?,offset?,limit?}` → Rooms der Vorlage als `[{id,name}]`. Room und Chat einer gewöhnlichen Vorlage haben dieselbe ID. |
| `harness.readRoom` | `harness.read` | `{preset?,room?,offset?,limit?}` → `{id,preset,name,chats}`, wobei `chats` die Chats dieses Rooms enthält. |
| `harness.getWorldDate` | `harness.read` | `{preset?,room?}` → `{mode,date}`. `mode` ist `real` oder `plugin`. `date` ist `YYYY-MM-DD`. |
| `harness.setWorldDate` | `harness.write` | `{preset?,room?,date}` → `{queued:true,request}`. Ziel ist der geöffnete Room einer Vorlage im Datumsmodus `plugin`. |
| `harness.readSession` | `harness.read` | `{preset?,room?,chat?,agent?,id?,participant?,offset?,limit?}` → sichtbare Nachrichten im aktuellen Kontext des angegebenen Agenten. Ensemble-Sitzungen von Chat/Search werden über Room und Figuren-ID `participant` ermittelt. Fetch- und temporäre Agenten können eine Aufgaben-ID angeben. Auf temporäre Sitzungen hat nur der Eigentümer Zugriff. |
| `harness.getSessionInfo()` | `harness.read` | Gibt `{model,provider,contextWindow,usedTokens,remainingTokens}` zurück, wenn der aktuelle Callback an eine Modellsitzung gebunden ist, andernfalls `null`, wenn keine Sitzung mit berechnetem Kontext vorliegt. |
| `harness.createChat` | `harness.write` | `{preset?}` → einen Chat in einer gewöhnlichen Vorlage erstellen und auswählen. |
| `harness.createRoom` | `harness.write` | `{preset?}` → einen Ensemble-Room erstellen und Figuren und Chats aus der Vorlage initialisieren. EnvAgent kann Gruppenchats im Room erstellen, ändern und archivieren. |
| `harness.createPreset` | `harness.write` | `{name?}` → einen Vorlagenentwurf mit dem Standardnamen erstellen, falls kein Name angegeben ist. Nach dem Öffnen führt PresetAgent die Einrichtung durch. |
| `harness.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → Nachricht senden und Modellantwort anfordern. Wählbare Agenten sind `chat`, `env` und `preset`. EnvAgent entscheidet anhand der Anfrage und der Vorlagenregeln, ob die Handlung fortschreitet. Ältere Plugins können EnvAgent weiterhin mit `stage:true` um diese Prüfung bitten. Für `chat` im Ensemble ist der Raum anzugeben oder vom Ereignis zu übernehmen. Anhänge müssen für den aktuellen Aufruf freigegeben sein. |
| `harness.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`. Legt die Nachricht im Posteingang des Agenten im aktiven Raum ab. Im Ensemble erhalten sie die anwesenden, aktivierten Figuren des ausgewählten Chats. Ein laufender Modellstream wird unterbrochen. Gestartete Werkzeuge können weiterlaufen. PresetAgent muss bereits eine Antwort generieren. |
| `harness.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → während der Generierung eines gewöhnlichen Agenten eine Systemnachricht einfügen. Ergebnis ist `{accepted:true}`. Im Leerlauf wird die Nachricht zum Schreiben in den Verlauf eingereiht. Bei `chat` im Ensemble mit `participant` eine Figur auswählen oder mit `room` den Raum benachrichtigen. |
| `harness.renameChat` | `harness.write` | `{room?,chat?,name}` → Titel eines gewöhnlichen Chats oder eines angegebenen Chats im Ensemble-Room manuell aktualisieren. |
| `harness.renameRoom` | `harness.write` | `{room?,name}` → Room-Titel manuell aktualisieren. |
| `harness.generateTitle` | `harness.write` | `{chat?}` → EnvAgent benennt den aktuellen Raum mit `set_room_title` aus dem Skill `world-state` um. |
| `harness.setSearchMode` | `harness.write` | `{chat?,enabled}` → die Agentensuche der aktuellen Vorlage ein- oder ausschalten. |
| `harness.setPrompt` | `harness.write` | `{chat?,agent?,text}` → Systemprompt des Agenten mit bis zu 16.000 Zeichen speichern. Ebenfalls unterstützt werden `search`, `fetch` und `title`. |
| `harness.branchChat` | `harness.write` | `{chat?,block}` → von der ID einer Nutzernachricht mit Checkpoint verzweigen und die Nachricht erneut ausführen. |
| `harness.createTemporarySession` | `harness.write` | `{}` → `{id}`. Erzeugt mit dem aktuellen Chat-Modell eine Sitzung im Arbeitsspeicher ohne Eintrag in der Sitzungsliste. Hostweites Limit: 16. |
| `harness.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`. Läuft in der temporären Sitzung des Plugins und behält deren bisherigen Kontext. |
| `harness.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`. Gibt die Sitzung frei. Ihre ID ist anschließend nicht mehr verwendbar. |
| `harness.generate` | `model` | `{text,system?}` → `{text}`. Eigenständige Generierung mit dem Chat-Modell, bis zu 384 Ausgabetokens, ohne Sitzung oder Werkzeuge. |

Schreiboperationen geben normalerweise `{queued:true,request}` zurück. Damit ist die Anfrage im Arbeitsbereich eingereiht. Das zugehörige Host-Ereignis oder ein späterer Lesezugriff bestätigt den Abschluss. Gewöhnliche Nachrichten sind auf 64.000 Zeichen begrenzt. Das Senden einer Nachricht mit Systemrolle startet die Generierung. Das Einfügen einer Systemnachricht im Leerlauf schreibt nur in den Verlauf.

<a id="topic-3"></a>

### Ein Ensemble-Szenario voranbringen

Sende EnvAgent bei einem Handlungsereignis im Ensemble-Room mit `harness.send` eine Anweisung zur Fortsetzung. EnvAgent kann Gruppenchats und Mitglieder prüfen, Gruppen erstellen, Mitglieder ersetzen oder ausgeschiedene Chats archivieren. Beschreibe die bereits eingetretenen Ereignisse und die gewünschten Gruppenänderungen. Prüfe das Ergebnis mit `harness.listChats`. Archivierte Chats bleiben im Room-Spielstand. Die Aktivliste und gewöhnliche Lesezugriffe verwenden die derzeit aktiven Chats.

```js
async function closeStation(event, api) {
  return api.harness.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

Soll eine Figur pausieren oder wieder mitmachen, steuert das Plugin EnvAgent über dasselbe `harness.send`. Der vorhandene Skill `ensemble-management` bietet `disable_chat_agent({ participant })` und `enable_chat_agent({ participant, message? })`. Die Werkzeuge geben asynchron `accepted`, `requested` und den aktuellen Wert `lifecycle` zurück. Deaktivieren erfordert `enabled`, Aktivieren erfordert `disabled`. Doppelte Anfragen, Anfragen während eines Übergangs und andere ungültige Zustände liefern sofort einen Werkzeugfehler. Prüfe mit `inspect_chats` den Wert `lifecycle` der Figur (`enabled`, `stopping`, `disabled` oder `starting`). Der Room speichert diesen Zustand. Handlungsbedingungen, Auslösezeitpunkt und Nutzerinteraktionen implementiert das Plugin.

- Bei einer Deaktivierungsanfrage nimmt der Host keine neuen Antwortaufgaben mehr an. Er fasst laufende und ausstehende Nachrichten in einem Systemhinweis zusammen, den er bei einer laufenden Runde per steer zustellt. Die Figur entscheidet, welche Nachrichten sie bearbeitet oder zurückstellt. Erst ihre Bestätigung über `confirm_chat_agent_stopped` des temporären Skills `chat-agent-lifecycle` schließt die Deaktivierung ab. Die Sichtbarkeitsgrenzen privater und öffentlicher Chats gelten weiterhin.
- Zur Aktivierung bestätigt die Figur mit `confirm_chat_agent_enabled` desselben Skills. Danach wird die Runde beendet und der temporäre Skill entfernt. Der Host schreibt den Aktivierungshinweis in die Figurensitzung, ergänzt optional `message` von EnvAgent und nimmt mit leerer Antwortwarteschlange neue Nachrichten an. Mitgliedschaften, private Chats und Verlauf bleiben erhalten.

`getSessionInfo()` erwartet kein Zielargument. Es liefert einen Snapshot der Sitzung, die den Callback ausgelöst hat, etwa über einen Hook für Werkzeugaufrufe oder Modellrunden. `model` ist die Modell-ID, `provider` die im Host konfigurierte Anbieter-ID. `contextWindow` ist das gesamte Modellfenster. `usedTokens` verwendet die Schätzung aus der Kontextkomprimierung und berücksichtigt gemeldeten Eingabeverbrauch des Anbieters zur Kalibrierung. `remainingTokens` ist die Fenstergröße abzüglich aktuellem Verbrauch, mindestens null, vor Abzug einer Reserve für die Ausgabe.

Das Datum wird je Room gespeichert. Lies vor der Datumsänderung für ein Handlungsereignis zunächst das aktuelle Datum und übermittle dann die Aktualisierung. Die wirksamen Änderungen zeigen `world.changed` und dessen Felder `calendar` und `request`.

```js
async function finishScene({ nextDate }, api) {
  const { mode, date } = await api.harness.getWorldDate();
  if (mode === "plugin" && date !== nextDate) {
    return api.harness.setWorldDate({ date: nextDate });
  }
  return { date };
}
```
