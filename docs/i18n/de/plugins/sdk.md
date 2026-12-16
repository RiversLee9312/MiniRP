# Mitgeliefertes MiniRP-Plugin-SDK

Jeder länger dauernde Vorgang muss ein Promise für das Endergebnis anbieten. Erfüllen Sie es bei Abschluss und lehnen Sie es bei Fehler oder Abbruch ab. Liefert ein Hintergrundauftrag zuerst eine Startbestätigung, bieten Sie zusätzlich eine Wartemethode mit Auftrags-ID an. Dokumentieren Sie Abbruch, wiederholtes Warten und bereits abgeschlossene Aufträge. Fortschritts-Hooks dienen der Anzeige. Agenten dürfen nicht auf wiederholte Statusabfragen angewiesen sein.

Ein eingereihter Vorgang liefert `request`. Lies in einem eigenen Plugin-Aufruf das Feld `commandStatus` des Sessions-Service-Stubs. Sammle Zustände mit `stateFlow` oder lies den aktuellen Stand mit `current()`. Wähle den Beleg nach `request` aus. Ein Arbeitsbereichsbefehl und seine Tool-Callbacks können nicht auf ihre eigene Warteschlange warten. Der Befehl läuft nach dem Schließen des Kollektors weiter.

Verwende TypeScript in index.ts oder einem index.mts-Modul. Die Plugin-Entwicklungswerkzeuge kompilieren den Entwurf zum Debuggen und Signieren in JavaScript. Verwende .js oder .mjs bei relativen Importen. Die Typprüfung ist ein separater Entwicklungsschritt.

Die laufende App stellt diese Dateien für Typen, eine Manifestvorlage und SDK-Hilfsfunktionen bereit.
- [TypeScript-Deklarationen](minirp://assets/minirp.library/sdk-types)
- [JavaScript-Hilfsfunktionen](minirp://assets/minirp.library/sdk-runtime)
- [JSON-Schema des Manifests](minirp://assets/minirp.library/schema)
- [Metadaten des lokalen SDK-Pakets](minirp://assets/minirp.library/sdk-package)

Wenn dein Plugin Hilfsfunktionen verwendet, öffne das sdk-runtime-Asset und kopiere seine Bytes über die autorisierten ContainerFS- und Assets-APIs nach lib/minirp-sdk.mjs.
Bei einem .mjs-Einstieg importiere die Hilfsfunktionen aus ./lib/minirp-sdk.mjs. Das mitgelieferte Modul hat keine externen Abhängigkeiten.
Für eine optionale lokale TypeScript-Prüfung kannst du mit api.Assets.write in api.Storage.getContainer('workspace') die Dateien index.d.ts, index.js, manifest.schema.json und package.json im selben SDK-Verzeichnis deines Projekts speichern. Halte die Dateien zur Typprüfung außerhalb des Plugin-Entwurfs.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · [Français](../../fr/plugins/sdk.md) · **Deutsch**
<!-- /doc-languages -->
