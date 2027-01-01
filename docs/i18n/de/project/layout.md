<a id="topic-1"></a>

# Repository-Aufbau

<!-- doc-languages -->
[简体中文](../../../project/layout.md) · [繁體中文](../../zh-TW/project/layout.md) · [English](../../en/project/layout.md) · [日本語](../../ja/project/layout.md) · [한국어](../../ko/project/layout.md) · [Español](../../es/project/layout.md) · [Français](../../fr/project/layout.md) · **Deutsch**
<!-- /doc-languages -->

| Verzeichnis | Inhalt |
| --- | --- |
| `src/MiniRP.Core` | HarnessCore in C# mit NativeAOT. Agenten, Modellprotokolle, versionierte Sitzungen, SQLite-Gedächtnis, Manifestprüfung, Actions, Assets und Ereigniswarteschlangen. |
| `src/MiniRP.Protocol` | Gemeinsames Protokoll und JSON-Darstellungen. |
| `src/MiniRP.Desktop` | Desktop-Host für die integrierte ASP.NET-Core-WebUI mit Plattformadaptern. ClearScript stellt V8 bereit. Die Plattform erledigt HTTP, Browser-, Datei- und Werkzeugzugriffe. |
| `apps/desktop-web` | React-Desktopoberfläche mit gemeinsamen Arbeitsbereichsbefehlen und Streaming-Ereignissen. Liest beim Build Sprach- und Symbolressourcen von Android. |
| `apps/android` | Android-Studio-Projekt mit Kotlin, Compose, Paging 3, JNI, Javet V8, OkHttp, Systemauswahl und WebView. |
| `tests/MiniRP.Core.Tests` | Tests für HarnessCore, Modellprotokolle und Plugin-End-to-End-Abläufe. |
| `apps/android/app/src/androidTest` | Integrationstests für Compose UI, Paging und JNI. |
| `sdk/javascript` | TypeScript-Deklarationen, URL-Hilfen und Manifestschema für Plugin-Autoren. |
| `sdk/MiniRP.Plugin.Tool` | Zertifikaterstellung, Paketierung, Signatur und Prüfung. |
| `examples/stream-assets` | Signierbares, ausführbares Beispiel-Plugin. |
| `eng` | Build-Einstiegspunkte für NativeAOT, Desktop und Android. |
| `assets/branding` | Markenbilder und Herkunftsnachweise für Symbole. |

Pflege die Typdeklarationen in `sdk/javascript/declarations/` und ordne jeden Typ in `skill-types.mjs` einem Skill zu. Führe nach Änderungen an einem eingebauten Vertrag im Stammverzeichnis des Repositorys `npm run generate --prefix sdk/javascript` aus, um `index.d.ts`, die nach Skill gruppierten Einträge in `skill-types.json` und die C#-Projektionen zu aktualisieren. Prüfe die Verträge mit `npm run check --prefix sdk/javascript` und den Core-Regressionstests.

Agenten teilen die Sitzungs- und Werkzeuglaufzeit von HarnessCore. Die UI tauscht JSON-Befehle und Ereignisse über die C-ABI aus. Große Ressourcen nutzen einen separaten Bytekanal. Der Kern liest Plugin-Deklarationen. Android und Desktop stellen V8 und Plattform-I/O bereit.

Unter Android hält ein ViewModel den UI-Zustand, den Compose lebenszyklusbewusst beobachtet. Stabile Nachrichten- und Markdown-Blockschlüssel verankern die Liste. Paging 3 lädt den Drawer schrittweise aus SQLite. Navigation Compose nutzt typisierte Routen. AndroidX und Material 3 verarbeiten Zurück-Gesten.

[.gitignore](../../../../.gitignore) schließt lokale Daten, Anhänge, Plugin-Pakete, Zertifikate und Build-Produkte aus. SDK- und Beispielquellen, Abhängigkeitssperren und Build-Konfiguration sind versioniert.

Die [Migration des Arbeitsbereichs](workspace-identifiers.md) beschreibt Raumdateien, die Konvertierung alter JSON-Dateien und Sicherungskopien. Die [Laufzeitpfade](runtime.md) erläutern das automatische Nachladen älterer Nachrichten in Android und WebUI.
