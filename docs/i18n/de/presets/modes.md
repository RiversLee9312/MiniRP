<a id="topic-1"></a>

# Gesprächsmodi und Räume

<!-- doc-languages -->
[简体中文](../../../presets/modes.md) · [繁體中文](../../zh-TW/presets/modes.md) · [English](../../en/presets/modes.md) · [日本語](../../ja/presets/modes.md) · [한국어](../../ko/presets/modes.md) · [Español](../../es/presets/modes.md) · [Français](../../fr/presets/modes.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Einen Gesprächsmodus wählen

| Modus | Was du siehst | Aufgaben der Agenten |
| --- | --- | --- |
| Einzelfigur mit fortlaufender Welt | Du sprichst mit einer Figur, während sich die Welt um sie herum verändert. | ChatAgent spielt die Figur. EnvAgent verwaltet bestätigte Fakten und Änderungen. Nachforschungen bleiben auf das Wissen beschränkt, das der Figur zugänglich ist. |
| Ensemble mit fortlaufender Welt | Du öffnest einen Raum und wählst darin einen Chat. Eine Figur kann mehreren Chats desselben Raums angehören. | Jede Figur hat eine eigene Sitzung, eigene Erinnerungen und eine eigene Suchsitzung. EnvAgent verwaltet Chats und Mitglieder im Raum. Mitglieder erhalten die Nachrichten eines Chats als Systemnachrichten mit Herkunftsangabe. |
| Spielleitung für Tischrollenspiele | Du entscheidest, was du tust. Die Spielleitung beschreibt Szenen, erklärt Regeln und bestimmt die Folgen deiner Handlungen. | ChatAgent übernimmt die Spielleitung, EnvAgent verwaltet die Welt. Für Würfe kann die Spielleitung ein aktiviertes Regel-Plugin aufrufen oder den Spieler um das Ergebnis bitten. Bei der Suche haben Regeln und Hintergrundmaterial Vorrang, Originalregeln und Varianten werden unterschieden. |

Ensemble-Vorlagen haben eine andere Gesprächsstruktur als gewöhnliche Vorlagen. Lege nach der Wahl des Typs eine neue Vorlage an, wenn du die Struktur wechseln möchtest. Einzelfigur und Tischrollenspiel verwenden beide die gewöhnliche Struktur.

<a id="topic-3"></a>

## Figuren und Zustand in Ensemble-Vorlagen

Ein Ensemble-Raum benötigt mindestens zwei Figuren und einen Chat. PresetAgent gibt jeder Figur eine stabile `id`, einen Anzeigenamen, ein persönliches Motiv und eine Perspektive. Für jeden Chat legt er die Mitglieds-IDs fest. Die App vergibt eigene UUIDs für den neuen Room und jeden Chat. Standardmäßig gibt es wenige, nach Szenen gegliederte gemeinsame Chats. Eine Figur kann in mehreren Szenen auftreten. Eine Nachtgaststätte könnte etwa Küche und Gastraum haben. Der Wirt gehört beiden an, die Gäste unterhalten sich im Gastraum.

**Jede Figur in einem Room hat einen eigenen ChatAgent.** Der Raum bereitet alle Figuren und ihre optionalen SearchAgents parallel vor. Während sich der Nutzer im Room befindet, erhalten die Figuren weiterhin Nachrichten ihrer Szenen und entscheiden eigenständig, ob sie handeln, sprechen oder warten. Beim Szenenwechsel und in der Raumübersicht arbeiten sie weiter. Über `chat_send` sprechen Figuren in einem Chat, dem sie angehören. EnvAgent verwaltet Welt und Mitgliedschaften und informiert die betreffenden Figuren per Chat oder Privatnachricht.

Gespräch, Erinnerungen und Skill-Zustand einer Figur werden über **Room und Figuren-ID** zugeordnet. Beim erneuten Öffnen setzt jede Figur ihre gespeicherte Sitzung fort. Ein neuer Room beginnt mit den Anfangsdefinitionen der Vorlage. Chatnachrichten bewahren Quelle und Absender und erreichen die berechtigten Figuren. Eine Figur kann ihre Beobachtungen später weitererzählen. Die Vorlage sollte mit ihren Regeln festlegen, ob dies erlaubt ist und welche Folgen es hat.

Ein neuer Room öffnet sich, sobald alle Figuren vorbereitet sind und ihre Eröffnung abgeschlossen haben. Sie melden mit `room_progress` ihren Fortschritt und bestätigen mit `room_ready` das Verständnis ihrer Rolle und der Regeln. Liegen Einstiegsvorgaben vor, führt jede Figur einmal pro Raum ihre Eröffnung aus. Mit `my_chats` prüft sie ihre Gruppenchats, mit `chat_send` kann sie in keinem, einem oder mehreren davon sprechen. Spätere Nachrichten geben ihre Quelle an. Die Figuren entscheiden weiterhin, wo sie sprechen. Plugins können im Manifest je Rolle einen Höchstwert für den Vorbereitungsfortschritt angeben. [Fortschritt im Plugin deklarieren](../plugins/runtime.md#topic-5)

EnvAgent erstellt Gruppenchats mit `create_ensemble_chat`, ändert ihre Mitglieder mit `set_chat_members` und archiviert mit `delete_ensemble_chat` Chats, die aus der Handlung ausscheiden. Das Archiv bewahrt Nachrichten und Ausführungsspuren. Der Chat verschwindet aus der aktiven Liste, von ihm ausgelöste ausstehende Antworten werden gestoppt. Wer den Chat bei der Archivierung geöffnet hat, kehrt zur Raumübersicht zurück. [EnvAgent mit Plugins anleiten](../plugins/harness.md#topic-3)

In der Raumübersicht von WebUI oder Android findest du unter Mehr → Archivierte Gruppenchats den Verlauf zum Lesen. Zurück führt wieder zur Archivliste.

Die Szenenansicht zeigt öffentliche Beiträge und welche Figuren gerade nachdenken. Wähle unten rechts im Raum unter Privatnachrichten eine Figur für ein Einzelgespräch. Im privaten Chat kannst du auch ihre detaillierte Ausführungsspur ansehen.

PresetAgent kann über `configure_experience` den Wert `ensemble.direct_messages_in_story` setzen. Bei `true` gehören Privatnachrichten zur Handlung. Bei `false` zeigt der Einstieg einen OOC-Hinweis für Kommunikation außerhalb der Rolle, und private Chats akzeptieren nur Systemnachrichten. Ältere Vorlagen ohne dieses Feld behalten die Kommunikation innerhalb der Handlung bei.

Über `configure_experience` und dessen Feld `ensemble.loading_messages` hinterlegt PresetAgent 3–6 abwechselnd angezeigte Zeilen in der Sprache des Nutzers. Jede Zeile beschreibt einen kurzen Eindruck von Orten, Alltagsbildern, Geräuschen oder Gegenständen der Welt. Geheimnisse, zukünftige Ereignisse und erfundene Fortschrittsangaben bleiben außen vor. Auf einer Raumstation etwa: „Vor dem Aussichtsfenster gleitet eine Reihe Signallichter vorbei.“ „An der Tafel vor dem Frachtraum hängt noch der Dienstplan von gestern Abend.“ Den tatsächlichen Vorbereitungsfortschritt zeigt die Oberfläche an.

Beim Entwurf eines Ensembles sollte PresetAgent für jeden Zustandswert zuerst festhalten, wem er gehört, wer ihn sehen oder ändern darf und wie er synchronisiert wird.

- **Room-Zustand** erfasst gemeinsame Fakten, Aufgabenphasen und öffentliche Ereignisse. Die maßgebliche Quelle ist der `room`-Zustand des Vorlagen-Plugins. Berechtigte Figuren bestätigen und ändern ihn mit den Fachwerkzeugen des Plugins. Lege Anfangswerte für neue Rooms und Bedingungen für den Szenenfortschritt fest.
- **Chat-Zustand und Nachrichten** dienen den Absprachen, örtlichen Hinweisen und Mitteilungen innerhalb eines Chats. Strukturiert auszulesende Daten gehören in den `chat`-Zustand des Plugins. Figuren senden mit `chat_send` Nachrichten an ihre Chats. EnvAgent veröffentlicht gezielt mit `notify_chat`. Stabile Chat-IDs unterscheiden gleichnamige Kanäle.
- **Private Informationen einer Figur** gehören in deren Sitzung, in Privatnachrichten oder in einen ausdrücklich auf die Figur beschränkten Plugin-Zustand. Geheimnisse eines Chats bleiben in dessen Geltungsbereich. Der Preset-Scope eignet sich für gemeinsame Regeln und Startvorlagen mehrerer Rooms.
- **Synchronisierung:** Das Plugin prüft und speichert zuerst eine neue Revision und veröffentlicht dann eine Chatnachricht mit Quellenangabe für die betroffenen Figuren. Empfänger können den strukturierten Zustand per Plugin-Skill lesen und abonnieren und wichtige Fakten vor der nächsten Handlung mit der aktuellen Revision abgleichen. Wiederholbaren Ereignissen gibst du stabile IDs. Revisionsnummern zeigen parallele Änderungen an. Lies bei einem Konflikt vor der nächsten Entscheidung erneut.

Gib dem zuständigen PluginAgent für gemeinsamen Zustand die Felder, Geltungsbereiche, Lese- und Schreibrechte, Ereignisse und Testszenarien. Prüfe in einem Room mit mindestens zwei Chats, dass gemeinsame Mitglieder an den Zustand anknüpfen, Nichtmitglieder keine lokalen Informationen erhalten und mehrfach zugestellte Ereignisse nur einmal gespeichert werden. Prüfe außerdem die Wiederherstellung beim erneuten Öffnen und die Trennung zwischen Rooms. Siehe [Leitfaden zur Plugin-Integration](../plugins/automation.md).
