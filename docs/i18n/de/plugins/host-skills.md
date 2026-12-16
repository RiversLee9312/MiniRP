# Verzeichnis eingebauter Skills

Mit `api.Skills.list()` findest du verfügbare Skills und ihre Dokumentation. Die Tabelle zeigt SDK-Eigenschaften und URL-Endungen. Hänge für `api.Skills.open()` die Endung an `minirp://skills/minirp.api/` an. Beachte die Groß- und Kleinschreibung.

```ts
const probe = await api.Skills.open("minirp://skills/minirp.api/ffprobe")
const result = await probe.run({args:["-v","error","-show_format","-of","json",url], readAssets:[url]})
```

## Nach Aufgabe suchen

| SDK | URL | Aufgabe | Manifestberechtigungen | Dokumentations-Library |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | Eigene Identität, direkten Aufrufer und Ausführungen abfragen | Zugriffsregeln der Ressource | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | Text, Binärdaten und freigegebene Ressourcen durchsuchen und bearbeiten | Zugriffsregeln der Ressource | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `skills` | Skills finden und öffnen | Zugriffsregeln der Ressource | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `storage` | Speichercontainer finden | Zugriffsregeln der Ressource | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `workspace` | Befehle im Linux-Arbeitsbereich ausführen | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `containerFS` | Dateien und Handles verwalten | Zugriffsregeln der Ressource | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `library` | Datenbanken öffnen und Transaktionen ausführen | Zugriffsregeln der Ressource | [`library.library`](minirp://assets/minirp.api/library) |
| `api.Assets` | `assets` | Ressourcen lesen und schreiben, Zugriff erteilen | Zugriffsregeln der Ressource | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `text` | Text kodieren und dekodieren | Zugriffsregeln der Ressource | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `ffmpeg` | Medien mit FFmpeg auf dem Host verarbeiten | Zugriffsregeln der Ressource | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `ffprobe` | Streams, Codecs und Dauer prüfen | Zugriffsregeln der Ressource | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `curl` | Daten mit cURL auf dem Host übertragen | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `pdf` | PDFs lesen und erstellen | Zugriffsregeln der Ressource | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `hooks` | Zustand ausgeben, Hot Streams lesen und Lebenszyklusereignisse abonnieren | Zugriffsregeln der Ressource | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `actions` | RPC-Stubs nutzen | Zugriffsregeln der Ressource | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `attachments` | Anhänge des aktuellen Aufrufs lesen | Zugriffsregeln der Ressource | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `picker` | Dateien oder Medien auswählen | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `secrets` | Zugangsdaten speichern, autorisieren und nutzen | `secrets` und `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `harness` | Autorisierte Sitzungsoperationen ausführen | Je nach Methode `harness.read`, `harness.write` oder `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Methodensignaturen lesen

Im Speicher `methods` findest du unter dem Methodennamen deren Zweck und vollständige Signatur. In Signaturen genannte SDK-Typen stehen in derselben Library im Feld `types` des Datensatzes `root` im Speicher `documentation`. Zum Beispiel listet `types.NativeCommand` die Felder für FFmpeg-Befehle auf.

```ts
const info = (await api.Skills.list()).find(s => s.url === "minirp://skills/minirp.api/ffprobe")
if (info) {
    const doc = await api.Library.openDB(info.documentation)
    try {
        const tx = doc.transaction("methods", "readonly")
        const result = await tx.store.get("run")
        await tx.done
        return result
    } finally {
        await doc.close()
    }
}
```

Der eingebaute Skill `hooks` exportiert Host-Ereignisse. Finde seine Dokumentations-Library über `api.Skills.list()` und lies Einträge wie `event:chat-loaded` im Speicher `methods`. Ordne mit `actions.subscriptions` die URL eines Host- oder Plugin-Ereignisses einer typisierten, im eigenen Paket deklarierten Action zu. Das ältere Feld `hooks` bleibt für lokale Callbacks auf Host-Ereignisse nutzbar.

Agents können das Verzeichnis über das Thema `api` in `api.Storage.getLibrary("manual")` nachschlagen und Dokumentationsdatensätze im Code Mode direkt lesen.

```js
const db = await api.Library.openDB("minirp://assets/minirp.api/ffprobe")
const tx = db.transaction("methods")
const method = await tx.store.get("run")
await tx.done; await db.close()
return method
```

FFmpeg und cURL laufen ohne Linux-Arbeitsbereich direkt auf dem Host. FFmpeg kann Hardwarebeschleunigung verwenden, sofern Gerät und Format dies unterstützen. Für den Netzwerkzugriff müssen die erlaubten Origins im Manifest stehen.

Geschützte Hostdienste mit `@agentSkill` sind nur während eines Aufrufs des zugehörigen integrierten Skills verfügbar. Der Host prüft die Herkunft des Aufrufs beim Auflisten von Diensten, Öffnen der Dokumentation und Ausführen von Methoden. Die Handler für Entwicklung und Unteragenten verwenden die vom Host geprüfte Aktion und deren Argumente und können keine andere Aktion auswählen.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · **Deutsch**
<!-- /doc-languages -->
