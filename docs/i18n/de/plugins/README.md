<a id="topic-1"></a>

# Plugin-Entwicklung

<!-- doc-languages -->
[简体中文](../../../plugins/README.md) · [繁體中文](../../zh-TW/plugins/README.md) · [English](../../en/plugins/README.md) · [日本語](../../ja/plugins/README.md) · [한국어](../../ko/plugins/README.md) · [Español](../../es/plugins/README.md) · [Français](../../fr/plugins/README.md) · **Deutsch**
<!-- /doc-languages -->

Beginne mit [Plugins und Skills](foundations.md), um Skills zu deklarieren und zu finden sowie den Zugriff festzulegen. [Libraries und Containerdateien](library.md) erläutert Speicher, Rechte, Transaktionen und Indizes.

Jede öffentliche Action, jeder Hook und jedes Ereignis wird über einen Skill exportiert, auch bei reiner Plugin-Kommunikation. Lokale Handler bleiben privat. Der Host prüft die Zugriffsrechte beim Auflisten, Aufrufen und Zustellen von Ereignissen.

Beschreibe im Vorlagengespräch, welches Plugin du erstellen oder ändern möchtest. PresetAgent verwaltet den Entwurf mit `PluginDev`. Beginne mit [In einem Plugin-Projekt der Vorlage entwickeln](getting-started.md#topic-2) und schlage anhand eines Schichtstatus-Beispiels Dokumentation nach, bearbeite Dateien und teste eine Action. Für die Arbeit im eigenen Editor beginne mit [Lokale Umgebung und Beispiele](getting-started.md#topic-5).

Für mehrere Agenten, Zustand und Karten siehe das [vollständige Integrationsbeispiel](automation.md). Liegt schon Quellcode vor, hilft [Paketierung, Installation und Debugging](packaging.md). Prüfe das Plugin nach dem Veröffentlichen [am tatsächlichen Einstieg](packaging.md#topic-6).

## Integrierte Skills

Das [Verzeichnis eingebauter Skills](host-skills.md) führt Zweck, Berechtigungen und Dokumentations-Library jeder API auf. In der App findest du es unter `skills` in `api.Storage.getLibraryAssetURL("manual", {})`.

<a id="topic-2"></a>

## API-Referenz

- [Laufzeit, Manifest und Ereignisse](runtime.md) beschreibt Ausführungsreihenfolge, Berechtigungen und Host-Ereignisse.
- [Lokalisierung](runtime.md#topic-6) behandelt Manifestübersetzungen, Aufrufsprache und Laufzeittexte.
- [Actions, Assets und Plattform-I/O](actions-assets.md) beschreibt pluginübergreifende Ereignisse, blockweise Ressourcenverarbeitung, Netzwerk und Dateiauswahl.
- [Harness API](harness.md) beschreibt Vorlagen, Chats, Räume, Figurensitzungen und Modellanfragen.
- [Datenbank und strukturierter Zustand](state.md) erläutert Geltungsbereiche, Revisionen, schreibgeschützte Projektionen und OpenUI-Karten.
- [Skills und Einstellungen](skills-settings.md) beschreibt Agentenwerkzeuge, Asset-Rückgabewerte und Einstellungsdeklarationen.

[SDK-Typen](../../../../sdk/javascript/index.d.ts) · [Manifest-Schema](../../../../sdk/javascript/manifest.schema.json) · [Vorlagen entwerfen](../presets/README.md)

- [Code Mode ausführen](codemode.md)

- [Mitgeliefertes MiniRP-Plugin-SDK](sdk.md)
