# Mitgeliefertes MiniRP-Plugin-SDK

Jeder länger dauernde Vorgang muss ein Promise für das Endergebnis anbieten. Erfüllen Sie es bei Abschluss und lehnen Sie es bei Fehler oder Abbruch ab. Liefert ein Hintergrundauftrag zuerst eine Startbestätigung, bieten Sie zusätzlich eine Wartemethode mit Auftrags-ID an. Dokumentieren Sie Abbruch, wiederholtes Warten und bereits abgeschlossene Aufträge. Fortschritts-Hooks dienen der Anzeige. Agenten dürfen nicht auf wiederholte Statusabfragen angewiesen sein.

Queued operations return `request`. Use `api.Sessions.watchCommand({request})` to observe progress, `waitCommand({request})` for the terminal result, and `cancelCommand({request})` to request cancellation. Workspace command callbacks cannot wait on their own queue. The command can continue after collection or waiting ends.

Verwende TypeScript in index.ts oder einem index.mts-Modul. Die Plugin-Entwicklungswerkzeuge kompilieren den Entwurf zum Debuggen und Signieren in JavaScript. Verwende .js oder .mjs bei relativen Importen. Die Typprüfung ist ein separater Entwicklungsschritt.

Öffne die Dokumentation über `await api.Skills.inspect("CodeMode")` für gemeinsame SDK-Typen oder mit dem Namen eines autorisierten Skills. Suche den Eintrag in `exportedTypes` oder `importedTypes` mit dem vollständigen Schlüssel `package.Skill.Type`.
- [JavaScript-Hilfsfunktionen](minirp://assets/minirp.library/sdk-runtime)
- [JSON-Schema des Manifests](minirp://assets/minirp.library/schema)
- [Metadaten des lokalen SDK-Pakets](minirp://assets/minirp.library/sdk-package)

Wenn dein Plugin Hilfsfunktionen verwendet, öffne das sdk-runtime-Asset und kopiere seine Bytes über die autorisierten ContainerFS- und Assets-APIs nach lib/minirp-sdk.mjs.
Bei einem .mjs-Einstieg importiere die Hilfsfunktionen aus ./lib/minirp-sdk.mjs. Das mitgelieferte Modul hat keine externen Abhängigkeiten.
Für eine optionale lokale TypeScript-Prüfung kannst du mit api.Assets.openWrite in api.Storage.getContainerAssetURL('workspace', {}) die Dateien index.js, manifest.schema.json und package.json im selben SDK-Verzeichnis deines Projekts speichern. Halte die Dateien zur Typprüfung außerhalb des Plugin-Entwurfs.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · [Français](../../fr/plugins/sdk.md) · **Deutsch**
<!-- /doc-languages -->
