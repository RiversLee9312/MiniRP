<a id="topic-1"></a>

# Arbeitsbereichskennungen und Migration

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · [English](../../en/project/workspace-identifiers.md) · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · [Español](../../es/project/workspace-identifiers.md) · [Français](../../fr/project/workspace-identifiers.md) · **Deutsch**
<!-- /doc-languages -->

Der Kern vergibt kleingeschriebene UUIDs für Preset, Room und Chat. Im normalen Gespräch teilen sich Room und Chat eine UUID. Im Ensemblemodus erhalten Room und jeder Chat bei der Erstellung eigene UUIDs. Plugins lesen die IDs über die [Harness API](../plugins/harness.md) oder Environment. Namen und Rollenbezeichnungen dienen Anzeige und Suche.

Beim ersten Öffnen eines älteren Arbeitsbereichs migriert der Host diesen vor dem Öffnen von Katalog, Sitzungen und Plugins. Er speichert den Plan in `identity-migration.json` und kennzeichnet den Abschluss. Er verschiebt Sitzungs- und SQLite-Wiederherstellungsdateien, aktualisiert bekannte Verweise in Zweigen, Preset-Sitzungen, Welten, Geltungsbereichen, Karten und Abonnements und erstellt die Listenindizes neu. Das ursprüngliche JSON bleibt unter `identity-backup/` erhalten. Ein Neustart setzt einen unterbrochenen Plan fort.

Der Host migriert die von ihm verwalteten Speicherorte und Felder. Enthalten Plugin-Daten alte IDs, über die Listen-API oder den aktuellen Ereigniskontext die neuen UUIDs ermitteln und die Einträge aktualisieren. Bei gleichen Datenbanknamen oder unklarer Zuordnung bleiben die Originaldateien erhalten, damit der Plugin-Autor die Daten abgleichen kann.

## Isolationsgrenzen bei inkompatiblen Upgrades

Die Migration erfolgt je Preset, Plugin-Projekt und Speicherformat. Zuerst werden Version, Eigentümerschaft und Lesbarkeit geprüft, danach wird eine temporäre Kopie geschrieben. Erst nach erneutem Lesen und Prüfen wird umgeschaltet; die alte Quelle bleibt für einen Rückfall erhalten. Ein beschädigtes Preset oder ein beschädigter Arbeitsprozess darf das Öffnen anderer Presets und der Reparaturwerkzeuge nicht verhindern. Während des Upgrades pausiert der normale Chat des betroffenen Presets. Preset-Editor, Modellkonfiguration, Preset-Wechsel und die Fortsetzung einer begonnenen Reparatur bleiben zugänglich.

Die Kompatibilitätsprüfung muss den Ausführungseinstieg, die Rollenvorlagen und referenzierte Plugin-Ressourcen umfassen. Das Upgrade-Programm darf nur eingebaute Fähigkeiten des aktuellen Hosts voraussetzen und nicht verlangen, dass das zu aktualisierende Plugin zuvor geladen wird. Bei einem neuen inkompatiblen Format werden auch Erkennungskriterien, Migrations- und Rückfallpfade, Exportmetadaten und Tests zum erneuten Öffnen aktualisiert. Tests simulieren fehlende Abhängigkeiten, fehlerhafte Eingaben, Stromausfälle, gleichzeitige Zugriffe und wiederholte Ausführung. Sie prüfen, dass nichts doppelt veröffentlicht und kein anderes Preset versehentlich geändert wird.

## Aktive Räume und portable Archive

Aktive Räume liegen unter `conversations/<preset>/<room>.library`. `RoomLibrary` aktualisiert `head`, `blocks`, `messages` und `ruler` in einer SQLite-Transaktion. Die Seiten von `blocks` und `messages` enthalten jeweils bis zu 80 Datensätze. Beim Speichern werden Seiten mit unverändertem Hash übersprungen. Beim Öffnen liest der Kern zunächst den Kopf und die Seitenübersichten. Vor dem Nachladen prüft er die Revision. Das Schreiben oder Exportieren des vollständigen Dokuments kann den gesamten Verlauf einlesen.

Beim ersten Auswählen eines alten JSON-Raums schreibt `Workspace.Select` eine temporäre Datenbank, liest das Dokument zurück und prüft es vor der Umstellung. Der Änderungszeitpunkt bleibt erhalten. Das Original wird im Raumverzeichnis nach `migration/room-v1.json` verschoben. Beim alten Python-Format wird vor der Konvertierung zusätzlich `migration/python-v1.json` gesichert. Bleiben nach einer Unterbrechung beide Dateien bestehen, hat die Datenbank Vorrang. Bei Schäden beide Dateien zur Wiederherstellung behalten, damit neuere Änderungen erhalten bleiben.

Beim Export eines Raums oder eines vollständigen Spielstands bleibt das Hauptdokument des Raums unter `conversations/<preset>/<room>.json`. Der Import erstellt die Datenbank in einem temporären Verzeichnis. Alte Python-Dokumente werden bei der ersten Auswahl konvertiert. Bei identischen Raum-IDs entscheidet der Dokumentinhalt über Konflikte. Die Byteanordnung in SQLite kann trotz identischen Inhalts abweichen.

## Zweigspeicher und Rückfall

Historische Versionen von Räumen und Presets verwenden denselben inhaltsadressierten Speicher. Das Manifest jeder Datei referenziert 32-KiB-Blöcke in Reihenfolge und enthält die ursprüngliche Länge sowie eine Prüfsumme. Identische Blöcke werden versionsübergreifend wiederverwendet; ein Zweig lässt sich unabhängig davon wiederherstellen, ob sein Elternzweig noch existiert. Bei der ersten Verarbeitung einer Originaldatei oder eines gzip-Snapshots wird die Rekonstruktion vor Veröffentlichung des Manifests Byte für Byte geprüft; die Originaldatei bleibt erhalten.

Das Ausführungsprotokoll teilt die Versionsgrenzen der Snapshots. Ein normaler Zweig übernimmt historische Aufrufe und Rückmeldungen; beim Abzweigen noch laufende Aufrufe werden als unterbrochen markiert. Wird nach einer Pause eine Nachricht hinzugefügt, bewahrt der Snapshot vor dem Senden auch vorgemerkte Änderungen, den fortzusetzenden Turn und den Verbrauchsstatus der Benachrichtigungen. Aktive Laufmarkierungen, Abonnements und Sitzungen externer Anbieter des Elternzweigs dürfen nicht übernommen werden. Die temporäre Bibliothek zur Komprimierung hält das Ausführungsprotokoll weiterhin isoliert.

Exporte mit Zweigen verwenden das v2-Format und enthalten jeden Inhaltsblock nur einmal. Beim Import werden Dateibereich, Manifeste, Hashes und entpackte Größe geprüft. Ältere Clients können v2 nicht lesen; vor dem Upgrade sollte daher das ursprüngliche Archiv aufbewahrt werden. Die aktuelle Version kann v1 weiterhin importieren. Während einer Upgrade-Reparatur bleiben alte `PluginAgent`-Worker und ihre Aufzeichnungen schreibgeschützte Historie, die ursprüngliche Arbeitsbibliothek bleibt zum Abgleich erhalten und alte Aufrufe werden nicht automatisch wiederholt. Der Host registriert Kopien erkennbarer alter Entwürfe als Projekte der aktuellen Vorlage. PresetAgent öffnet und repariert den jeweiligen Entwurf mit `PluginDev`. Der ursprüngliche Signierer und der Geltungsbereich bleiben erhalten.
