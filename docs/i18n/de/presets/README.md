<a id="topic-1"></a>

# Vorlagen

<!-- doc-languages -->
[简体中文](../../../presets/README.md) · [繁體中文](../../zh-TW/presets/README.md) · [English](../../en/presets/README.md) · [日本語](../../ja/presets/README.md) · [한국어](../../ko/presets/README.md) · [Español](../../es/presets/README.md) · [Français](../../fr/presets/README.md) · **Deutsch**
<!-- /doc-languages -->

Unter „Vorlage erstellen“ fragt PresetAgent zuerst, was du erleben möchtest. Ein Einfall, eine Einstiegsszene oder einige bereits feststehende Regeln genügen. Der Agent klärt mit dir den Gesprächsmodus und die Suchpräferenzen und speichert Namen, Welt, Figuren, anfängliche Chats und Agentenanweisungen in der Vorlage.

- [Gesprächsmodi und Räume](modes.md) vergleicht Einzelfigur, Ensemble und Tischrollenspiel.
- [Websuche](search.md) erläutert den Suchschalter der Vorlage, die einheitliche Recherche und die Perspektive der Figuren.
- [Welt und Plugins verbinden](workflows.md) zeigt, wie Gespräche, Ereignisse, Regeln und Zustandskarten zusammenspielen.

- [Eine Vorlage mit dem Nutzer erstellen](preset-creation.md)

- [Natürlich wirkende Rollenspieldialoge schreiben](roleplay-dialogue.md)

## Importieren und aktualisieren

Prüfe beim Import einer Figurenkarte zuerst Einstieg und Stimme. Übernimm Erzählung, Spielleitungsentscheidungen und verborgene Welt in EnvAgent. Teile bei einem importierten Ensemble mit Copilot Szenen und Kommunikationsbereiche auf mehrere Chats in einem Room auf, damit jede Figur ihre Erinnerungen in allen fortsetzt.

Alte Speicherformate werden beim Start automatisch migriert. Muss eine Vorlage noch geprüft werden, öffne über „Vorlage aktualisieren“ den Vorlageneditor. Das leere Eingabefeld enthält einen bearbeitbaren Hinweis, vorhandene Entwürfe bleiben erhalten. Nach dem Absenden prüft PresetAgent die Vorlagen und Abhängigkeiten und öffnet die betroffenen Plugin-Entwürfe. Bei der Reparatur bleiben Paketidentität, Signierer, Geltungsbereich und Bereitstellungseintrag erhalten. Alte `PluginAgent`-Worker bleiben als schreibgeschützte Historie erhalten. Beginne neue Chats erst nach erfolgreicher Prüfung. Fehlen Assets oder Signiermaterial, bewahre das alte Projekt und die Spielstände, stelle die fehlenden Quelldateien bereit und füge keine Geheimnisse in den Chat ein.
