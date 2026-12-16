<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · [English](../../en/plugins/harness.md) · [日本語](../../ja/plugins/harness.md) · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

`api.Harness.selfUUID` kennzeichnet die aktuelle Identität über mehrere Ausführungen hinweg. `callerUUID` bezeichnet den direkten Aufrufer. `execution` und `callerExecution` kennzeichnen die jeweilige Ausführung. Verschachtelte Aufrufe erben keine Rechte. `getCaller()` beschreibt den direkten Aufrufer. `getExecution(id)` akzeptiert nur die eigene oder die Ausführungs-ID des direkten Aufrufers und liefert standardmäßig die eigene Ausführung.

## Sessions

Eine Warteschlangenbestätigung bestätigt nur den Eingang. Vor der Ausführung prüft der Host den Zugriff auf die Quell- und Zielvorgabe. Wird eine der Berechtigungen entzogen, verfällt die Anfrage. Nach erneuter Freigabe muss sie neu gesendet werden.

Plugins sehen in `api.Sessions` nur zulässige Methoden. Der Host prüft die Rechte bei jedem Aufruf erneut. Mit `api.Storage.getLibrary("sessions", scope)` liest du freigegebene Ansichten.

Alle Funktionen geben ein Promise zurück. Optionale Ziel-IDs stammen standardmäßig aus `environment`. Fehlt der erforderliche Kontext, wird der Aufruf abgelehnt. Leseoperationen verwenden `offset` (ab 0) und `limit` (Standard 30, Bereich 1–100). Nachrichten haben die Form `{role,agent,text}`. Zurückgegeben werden nur Nutzer-, Assistenten- und Systemnachrichten mit höchstens 8.192 UTF-16-Codeeinheiten pro Text.

Presets, Rooms und Chats verwenden standardkonforme kleingeschriebene UUIDs, etwa `7844467a-14ae-48eb-8ef7-9c34d21b484d`. Bei einem gewöhnlichen Gespräch haben Room und Chat dieselbe UUID. Im Ensemble besitzen jeder Chat und der Room jeweils eine eigene. Plugins erhalten die tatsächlichen IDs aus der Environment oder einer Listen-API. Die SDK-Funktion `workspaceId(value)` prüft die Form gespeicherter oder extern übergebener Werte. Plugin-Schnittstellen lehnen alte Kurz-IDs ab. Lesbare Namen eignen sich zur Anzeige und zur Auswahl durch Nutzer.

| API | Berechtigung | Argumente und Ergebnis |
| --- | --- | --- |
| `api.Sessions.waitForCommand` | `harness.write` | `{request}` → `{request,status}` mit `completed`, `failed` oder `cancelled`. Nur die aktuelle Plugin-Installation und die ursprüngliche Vorlage können den Beleg lesen. Warte in einem separaten Plugin-Aufruf außerhalb des Arbeitsbereichsbefehls und seiner Tool-Callbacks. Das Abbrechen des Wartens beendet den Befehl nicht. |
| `api.Sessions.getSessionInfo()` | `harness.read` | Gibt `{model,provider,contextWindow,usedTokens,remainingTokens}` zurück, wenn der aktuelle Callback an eine Modellsitzung gebunden ist, andernfalls `null`, wenn keine Sitzung mit berechnetem Kontext vorliegt. |
| `api.Sessions.createChat` | `harness.write` | `{preset?}` → einen Chat in einer gewöhnlichen Vorlage erstellen und auswählen. |
| `api.Sessions.createRoom` | `harness.write` | `{preset?}` → einen Ensemble-Room erstellen und Figuren und Chats aus der Vorlage initialisieren. EnvAgent kann Gruppenchats im Room erstellen, ändern und archivieren. |
| `api.Sessions.createPreset` | `harness.write` | `{name?}` → einen Vorlagenentwurf mit dem Standardnamen erstellen, falls kein Name angegeben ist. Nach dem Öffnen führt PresetAgent die Einrichtung durch. |
| `api.Sessions.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → Nachricht senden und Modellantwort anfordern. Wählbare Agenten sind `chat`, `env` und `preset`. EnvAgent entscheidet anhand der Anfrage und der Vorlagenregeln, ob die Handlung fortschreitet. Ältere Plugins können EnvAgent weiterhin mit `stage:true` um diese Prüfung bitten. Für `chat` im Ensemble ist der Raum anzugeben oder vom Ereignis zu übernehmen. Anhänge müssen für den aktuellen Aufruf freigegeben sein. |
| `api.Sessions.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`. Legt die Nachricht im Posteingang des Agenten im aktiven Raum ab. Im Ensemble erhalten sie die anwesenden, aktivierten Figuren des ausgewählten Chats. Ein laufender Modellstream wird unterbrochen. Gestartete Werkzeuge können weiterlaufen. PresetAgent muss bereits eine Antwort generieren. |
| `api.Sessions.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → während der Generierung eines gewöhnlichen Agenten eine Systemnachricht einfügen. Ergebnis ist `{accepted:true}`. Im Leerlauf wird die Nachricht zum Schreiben in den Verlauf eingereiht. Bei `chat` im Ensemble mit `participant` eine Figur auswählen oder mit `room` den Raum benachrichtigen. |
| `api.Sessions.generateTitle` | `harness.write` | `{chat?}` → Fordert einen Titel für das aktive Gespräch an. In einem normalen Chat liest TitleAgent nur die ChatAgent-Sitzung und verwendet das erste verfügbare Modell in der Reihenfolge Titel, Chat, Welt. Im Ensemble ändert EnvAgent den Room-Titel über das Feld `title` in der `world`-Library. |
| `api.Sessions.branchChat` | `harness.write` | `{chat?,block}` → von der ID einer Nutzernachricht mit Checkpoint verzweigen und die Nachricht erneut ausführen. |
| `api.Sessions.createTemporarySession` | `harness.write` | `{}` → `{id}`. Erzeugt mit dem aktuellen Chat-Modell eine Sitzung im Arbeitsspeicher ohne Eintrag in der Sitzungsliste. Hostweites Limit: 16. |
| `api.Sessions.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`. Läuft in der temporären Sitzung des Plugins und behält deren bisherigen Kontext. |
| `api.Sessions.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`. Gibt die Sitzung frei. Ihre ID ist anschließend nicht mehr verwendbar. |
| `api.Sessions.generate` | `model` | `{text,system?}` → `{text}`. Eigenständige Generierung mit dem Chat-Modell, bis zu 384 Ausgabetokens, ohne Sitzung oder Werkzeuge. |

Schreiboperationen geben normalerweise `{queued:true,request}` zurück. Damit ist die Anfrage im Arbeitsbereich eingereiht. Das zugehörige Host-Ereignis oder ein späterer Lesezugriff bestätigt den Abschluss. Gewöhnliche Nachrichten sind auf 64.000 Zeichen begrenzt. Das Senden einer Nachricht mit Systemrolle startet die Generierung. Das Einfügen einer Systemnachricht im Leerlauf schreibt nur in den Verlauf.

<a id="topic-3"></a>

### Ein Ensemble-Szenario voranbringen

Sende EnvAgent bei einem Handlungsereignis im Ensemble-Room mit `api.Sessions.send` eine Anweisung zur Fortsetzung. EnvAgent kann Gruppenchats und Mitglieder prüfen, Gruppen erstellen, Mitglieder ersetzen oder ausgeschiedene Chats archivieren. Beschreibe die bereits eingetretenen Ereignisse und die gewünschten Gruppenänderungen. Prüfe das Ergebnis mit `api.Storage.getLibrary("sessions", {view: "chats"})`. Archivierte Chats bleiben im Room-Spielstand. Die Aktivliste und gewöhnliche Lesezugriffe verwenden die derzeit aktiven Chats.

```js
async function closeStation(event, api) {
  return api.Sessions.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

Soll eine Figur pausieren oder wieder mitmachen, steuert das Plugin EnvAgent über dasselbe `api.Sessions.send`. Der vorhandene Skill `EnsembleManagement` bietet `api.EnsembleManagement.disableChatAgent({ participant })` und `api.EnsembleManagement.enableChatAgent({ participant, message? })`. Die Werkzeuge geben asynchron `accepted`, `requested` und den aktuellen Wert `lifecycle` zurück. Deaktivieren erfordert `enabled`, Aktivieren erfordert `disabled`. Doppelte Anfragen, Anfragen während eines Übergangs und andere ungültige Zustände liefern sofort einen Werkzeugfehler. Prüfe mit `directory.agents` in der `chats`-Library den Wert `lifecycle` der Figur (`enabled`, `stopping`, `disabled` oder `starting`). Der Room speichert diesen Zustand. Handlungsbedingungen, Auslösezeitpunkt und Nutzerinteraktionen implementiert das Plugin.

- Bei einer Deaktivierungsanfrage nimmt der Host keine neuen Antwortaufgaben mehr an. Er fasst laufende und ausstehende Nachrichten in einem Systemhinweis zusammen, den er bei einer laufenden Runde per steer zustellt. Die Figur entscheidet, welche Nachrichten sie bearbeitet oder zurückstellt. Erst ihre Bestätigung über `confirmChatAgentStopped` des temporären Skills `ChatAgentLifecycle` schließt die Deaktivierung ab. Die Sichtbarkeitsgrenzen privater und öffentlicher Chats gelten weiterhin.
- Zur Aktivierung bestätigt die Figur mit `confirmChatAgentEnabled` desselben Skills. Danach wird die Runde beendet und der temporäre Skill entfernt. Der Host schreibt den Aktivierungshinweis in die Figurensitzung, ergänzt optional `message` von EnvAgent und nimmt mit leerer Antwortwarteschlange neue Nachrichten an. Mitgliedschaften, private Chats und Verlauf bleiben erhalten.

`getSessionInfo()` erwartet kein Zielargument. Es liefert einen Snapshot der Sitzung, die den Callback ausgelöst hat, etwa über einen Hook für Werkzeugaufrufe oder Modellrunden. `model` ist die Modell-ID, `provider` die im Host konfigurierte Anbieter-ID. `contextWindow` ist das gesamte Modellfenster. `usedTokens` verwendet die Schätzung aus der Kontextkomprimierung und berücksichtigt gemeldeten Eingabeverbrauch des Anbieters zur Kalibrierung. `remainingTokens` ist die Fenstergröße abzüglich aktuellem Verbrauch, mindestens null, vor Abzug einer Reserve für die Ausgabe.

Das Datum wird je Room gespeichert. Lies vor der Datumsänderung für ein Handlungsereignis zunächst das aktuelle Datum und übermittle dann die Aktualisierung. Die wirksamen Änderungen zeigen `world.changed` und dessen Felder `calendar` und `request`.

Öffnen Sie mit `api.Storage.getLibrary("sessions", {view, ...target, offset, limit})` eine nach Scope und Berechtigung gefilterte Seite und mit `api.Library.openDB` den Store `records`. Die Ansichten heißen `presets`, `rooms`, `chats`, `room`, `chat`, `worldDate` und `session`. Verwenden Sie `getAll()` für Listen und `get("value")` für Einzelwerte. Eine Seite enthält höchstens 100 Einträge. Nur `name` und das Datum `date` sind änderbar; der Host stellt die Änderung in die Warteschlange und prüft sie vor der Ausführung erneut. Veraltete Seiten werden abgewiesen. Mit reiner Schreibberechtigung ermöglicht `writeOnly: true` das Schreiben ohne Lesen des bisherigen Werts. Datenbank und Asset schließen.

```js
async function finishScene({ nextDate }, api) {
  const url = await api.Storage.getLibrary("sessions", { view: "worldDate" });
  try {
    const db = await api.Library.openDB(url);
    try {
      const tx = db.transaction("records", "readwrite");
      const store = tx.objectStore("records");
      const clock = await store.get("value");
      if (clock.mode === "plugin" && clock.date !== nextDate) {
        clock.date = nextDate;
        await store.put(clock, "value");
      }
      await tx.done;
    } finally { await db.close(); }
  } finally { await api.ContainerFS.close(url); }
}
```
