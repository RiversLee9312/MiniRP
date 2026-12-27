<a id="topic-1"></a>

# Welt und Plugins verbinden

<!-- doc-languages -->
[简体中文](../../../presets/workflows.md) · [繁體中文](../../zh-TW/presets/workflows.md) · [English](../../en/presets/workflows.md) · [日本語](../../ja/presets/workflows.md) · [한국어](../../ko/presets/workflows.md) · [Español](../../es/presets/workflows.md) · [Français](../../fr/presets/workflows.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Einen Einstieg für neue Gespräche festlegen

Beschreibe PresetAgent auf der Vorlagenseite den gewünschten Einstieg, etwa: „Begrüße neu angekommene Spieler zu Beginn eines Gesprächs als Gastwirt und gib ihnen einen Hinweis für ihre nächste Handlung.“ PresetAgent speichert die Anweisung in `chat_agent.greeting_system_message`. Eine leere Zeichenfolge schaltet sie aus. Das Feld fasst bis zu 16.000 Zeichen.

Ist ein Einstieg eingerichtet, erscheint auf der Android-Startseite „Neues Gespräch“. Beim Erstellen erhält ChatAgent die Vorgabe als verborgene Systemnachricht und erzeugt eine sichtbare Begrüßung. Im Ensemble hat jede Figur einen Einstieg pro Room. Sie kann in mehreren ihrer Gruppenchats sprechen oder schweigen. Beim erneuten Öffnen werden ausstehende Einstiege fortgesetzt.

<a id="topic-3"></a>

Für einen einheitlichen Anfangsnamen neuer Gespräche sage PresetAgent etwa: „Jeder neue Raum soll zunächst Hafen heißen.“ PresetAgent speichert ihn in `default_room_name`. Ein leerer Wert belässt die automatische Benennung. EnvAgent kann den Titel des aktuellen Rooms später ändern.

## Datumsquelle wählen

Teile PresetAgent mit, wie das Datum fortschreiten soll, etwa „Folge dem realen Datum“ oder „Beginne am 29. Februar 2032 und lass das Plugin am Ende jedes Akts einen Tag weiterschalten“. Mit `date_mode` speichert PresetAgent die Datumsquelle und das Startdatum für neue Rooms.

- **Reales Datum** folgt dem lokalen Kalender des Geräts. Das ist die Voreinstellung für neue Vorlagen.
- **Vom Plugin gesteuertes Datum:** Jeder Room speichert ein eigenes Datum. Plugins lesen und schreiben es über die Ansicht `worldDate` der Library `sessions`. Beim erneuten Öffnen, Verzweigen, Exportieren und Importieren bleibt die jeweilige Zeitlinie erhalten. Bestehende Vorlagen behalten ihre simulierten Daten.

Um das Datum manuell zu ändern, nenne es EnvAgent. Dieser setzt es im aktuellen Room mit das Feld `sim_date` in der `world`-Library, im Format `YYYY-MM-DD`. Im Modus „Reales Datum“ gilt die Änderung bis zum nächsten lokalen Datumswechsel. EnvAgent kennt das Weltdatum, während `{date}` bei ChatAgent weiterhin das reale Datum meint. Ein Plugin-Skill oder EnvAgent kann der Figur bei Bedarf das Weltdatum mitteilen.

<a id="topic-4"></a>

## Die Welt auf Handlungen reagieren lassen

Figuren können Plugin-Skills aufrufen. Ein Plugin kann einen Zustand ändern, ein Ereignis auslösen oder EnvAgent um eine Aktualisierung der Welt bitten. EnvAgent entscheidet anhand der Regeln, was sich ändert, und informiert betroffene Figuren per Systemnachricht. So lassen sich etwa Schichtübergaben, Ermittlungen in Gruppen, Ressourcenverteilung, Rätsel, Spielanalysen oder gemeinsame Aufgabenlisten umsetzen.

Trenne Regeln, Zustand, Ereignisse und Oberfläche. EnvAgent oder explizite Plugin-Logik kann über die Regeln entscheiden. Der Zustand liegt im persistenten Speicher des Plugins, Zustandskarten lesen aus dieser einen Quelle. Wer einen Zustand fortlaufend beobachten muss, kann dessen DB-Projektion abonnieren. Ein vollständiges Beispiel bietet der [Leitfaden zur Plugin-Integration](../plugins/automation.md).

## Veränderungen für Spieler verständlich machen

Lass EnvAgent zum Beispiel nach dem Fortschritt einer Ermittlung eine OpenUI-Karte im Chat senden, die den neuen Hinweis und die möglichen nächsten Schritte zeigt. Das Plugin liest den Zustand, den der aktuelle Spieler sehen darf, berechnet Unterschiede und verwendet das Layout wieder. Sende nur geänderte Felder, statt jede Runde das ganze Panel neu zu erzeugen. Zeige keine GM-Notizen, private Hinweise anderer Gruppen oder noch unenthüllte Enden.

Lass PresetAgent die Karte zuerst in der Entwurfsvorschau und danach in einem kleinen Testraum mit der installierten Karte prüfen. Achte besonders auf schmale Bildschirme, größere Schrift, Rechts-nach-links-Layouts, barrierefreien Text und den Zustandserhalt nach Sprachwechsel. Prüfe beim Absenden einer Aktion Berechtigungen und aktuelle Version erneut und lass wiederholte Klicks nur einmal wirken. Ist die neue Plugin-Version nicht verfügbar, bitte PresetAgent, den Entwurf desselben Projekts zu öffnen und die Probleme einzeln zu beheben. Behalte das ursprüngliche Projekt, die Signatur und den Geltungsbereich bei. Beziehe keine weiteren Vorlagen ein.
