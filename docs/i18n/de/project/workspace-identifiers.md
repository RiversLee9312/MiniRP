<a id="topic-1"></a>

# Arbeitsbereichskennungen und Migration

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · [English](../../en/project/workspace-identifiers.md) · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · [Español](../../es/project/workspace-identifiers.md) · [Français](../../fr/project/workspace-identifiers.md) · **Deutsch**
<!-- /doc-languages -->

Der Kern vergibt kleingeschriebene UUIDs für Preset, Room und Chat. Im normalen Gespräch teilen sich Room und Chat eine UUID. Im Ensemblemodus erhalten Room und jeder Chat bei der Erstellung eigene UUIDs. Plugins lesen die IDs über die [Harness API](../plugins/harness.md) oder Environment. Namen und Rollenbezeichnungen dienen Anzeige und Suche.

Beim ersten Öffnen eines älteren Arbeitsbereichs migriert der Host diesen vor dem Öffnen von Katalog, Sitzungen und Plugins. Er speichert den Plan in `identity-migration.json` und kennzeichnet den Abschluss. Er verschiebt Sitzungs- und SQLite-Wiederherstellungsdateien, aktualisiert bekannte Verweise in Zweigen, Preset-Sitzungen, Welten, Geltungsbereichen, Karten und Abonnements und erstellt die Listenindizes neu. Das ursprüngliche JSON bleibt unter `identity-backup/` erhalten. Ein Neustart setzt einen unterbrochenen Plan fort.

Der Host migriert die von ihm verwalteten Speicherorte und Felder. Enthalten Plugin-Daten alte IDs, über die Listen-API oder den aktuellen Ereigniskontext die neuen UUIDs ermitteln und die Einträge aktualisieren. Bei gleichen Datenbanknamen oder unklarer Zuordnung bleiben die Originaldateien erhalten, damit der Plugin-Autor die Daten abgleichen kann.
