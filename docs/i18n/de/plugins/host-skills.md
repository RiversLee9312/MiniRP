# Verzeichnis eingebauter Skills

Mit `api.Skills.list()` findest du verfügbare Skills und ihre Dokumentation. Die Tabelle zeigt SDK-Eigenschaften und URL-Endungen. Hänge für `api.Skills.open()` die Endung an `minirp://skills/minirp.api/` an. Beachte die Groß- und Kleinschreibung.

```ts
const probe = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.api/FFprobe" })
const result = await probe.run({args:["-v","error","-show_format","-of","json",url.href], readAssets:[url]})
```

## Nach Aufgabe suchen

| SDK | URL | Aufgabe | Manifestberechtigungen | Dokumentations-Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | Eigene Identität, direkten Aufrufer und Ausführungen abfragen | Zugriffsregeln der Ressource | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | Text, Binärdaten und freigegebene Ressourcen durchsuchen und bearbeiten | Zugriffsregeln der Ressource | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `Skills` | Skills finden und öffnen | Zugriffsregeln der Ressource | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `Storage` | Speichercontainer finden | Zugriffsregeln der Ressource | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `Workspace` | Befehle im Linux-Arbeitsbereich ausführen | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `ContainerFS` | Dateien und Handles verwalten | Zugriffsregeln der Ressource | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `Library` | Datenbanken öffnen und Transaktionen ausführen | Zugriffsregeln der Ressource | [`Library.library`](minirp://assets/minirp.api/Library) |
| `api.Assets` | `Assets` | Ressourcen lesen und schreiben, Zugriff erteilen | Zugriffsregeln der Ressource | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `Text` | Text kodieren und dekodieren | Zugriffsregeln der Ressource | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `FFmpeg` | Medien mit FFmpeg auf dem Host verarbeiten | Zugriffsregeln der Ressource | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `FFprobe` | Streams, Codecs und Dauer prüfen | Zugriffsregeln der Ressource | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `Curl` | Daten mit cURL auf dem Host übertragen | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `Pdf` | PDFs lesen und erstellen | Zugriffsregeln der Ressource | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `Hooks` | Zustand ausgeben, Hot Streams lesen und Lebenszyklusereignisse abonnieren | Zugriffsregeln der Ressource | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `CodeMode` | `CodeMode` | `SdkModule`, `ScriptGlobals` | — | `api.Skills.inspect("CodeMode")` |
| `api.Attachments` | `Attachments` | Anhänge des aktuellen Aufrufs lesen | Zugriffsregeln der Ressource | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `Picker` | Dateien oder Medien auswählen | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `Secrets` | Zugangsdaten speichern, autorisieren und nutzen | `secrets` und `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `Sessions` | Autorisierte Sitzungsoperationen ausführen | Je nach Methode `harness.read`, `harness.write` oder `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Methodensignaturen lesen

Öffne die Dokumentation über `await api.Skills.inspect("CodeMode")` für gemeinsame SDK-Typen oder mit dem Namen eines autorisierten Skills. Suche den Eintrag in `exportedTypes` oder `importedTypes` mit dem vollständigen Schlüssel `package.Skill.Type`.

```ts
const info = (await api.Skills.list()).find(s => s.url.href === "minirp://skills/minirp.api/FFprobe")
if (info) {
    await using doc = await api.Library.read(info.documentation)
    return (await Selector.where(Selector.key().eq("run")).select(doc.tables.actions).result())[0]
}
```

`hooks/onChatLoaded` → `(await api.Skills.inspect("Hooks")).hooks.onChatLoaded.url` → `actions.subscriptions[].source`

Beim Upgrade eines älteren Pakets kann der Packager unterstützte alte Deklarationen im obersten Feld `hooks` umwandeln. Eine beibehaltene Bindung verbindet ein registriertes Lebenszyklusereignis des Hosts mit einem Callback desselben Pakets. Nutzen ein Standardabonnement und ein lokaler Callback dasselbe Ereignis, stellt der Host es dem Standardabonnement zu.

Agents können das Verzeichnis über das Thema `api` in `api.Storage.getLibraryAssetURL("manual", {})` nachschlagen und Dokumentationsdatensätze im Code Mode direkt lesen.

```js
await using db = await api.Library.read({type:"asset", href:"minirp://assets/minirp.api/ffprobe"})
return (await Selector.where(Selector.key().eq("run")).select(db.tables.actions).result())[0]
```

FFmpeg und cURL laufen ohne Linux-Arbeitsbereich direkt auf dem Host. FFmpeg kann Hardwarebeschleunigung verwenden, sofern Gerät und Format dies unterstützen. Für den Netzwerkzugriff müssen die erlaubten Origins im Manifest stehen.

Geschützte Host-Skills mit `@agentSkill` sind nur während eines Aufrufs des zugehörigen integrierten Skills verfügbar. Der Host prüft die Herkunft des Aufrufs beim Auflisten von Skills, Öffnen der Dokumentation und Ausführen von Methoden. Die Handler für Entwicklung und Unteragenten verwenden die vom Host geprüfte Aktion und deren Argumente und können keine andere Aktion auswählen.

Debuggen, Veröffentlichen und Prüfen in PluginDev sowie OpenUI.preview verwenden eine HookURL als optionalen `handler`. Sie verweist auf einen im zugewiesenen Projekt deklarierten Handler. Siehe [PluginDev](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · **Deutsch**
<!-- /doc-languages -->
