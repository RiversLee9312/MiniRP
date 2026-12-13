# Verzeichnis eingebauter Skills

`api.skills.list()` listet die Skills auf, die das aktuelle Plugin finden kann, einschließlich Beschreibung und Verweis auf die jeweilige Dokumentations-Library. Ein eingebauter Skill hat die URL `minirp://skills/minirp.api/<Name>`. Das SDK bietet gleichnamige Eigenschaften als Kurzform. Beide Zugänge teilen dieselbe Implementierung und Autorisierung.

```ts
const media = await api.skills.open("minirp://skills/minirp.api/media")
const result = await media.ffprobe({args:["-v","error","-show_format","-of","json",url], read_assets:[url]})
```

## Nach Aufgabe suchen

| Skill | Aufgabe | Manifestberechtigungen | Dokumentations-Library |
| --- | --- | --- | --- |
| `skills` | Skills finden und öffnen | Zugriffsregeln der Ressource | [`skills.library`](minirp://assets/minirp.api/skills) |
| `storage` | Speichercontainer finden | Zugriffsregeln der Ressource | [`storage.library`](minirp://assets/minirp.api/storage) |
| `workspace` | Befehle im Linux-Arbeitsbereich ausführen | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `containerFS` | Dateien und Handles verwalten | Zugriffsregeln der Ressource | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `library` | Datenbanken öffnen und Transaktionen ausführen | Zugriffsregeln der Ressource | [`library.library`](minirp://assets/minirp.api/library) |
| `assets` | Ressourcen lesen und schreiben, Zugriff erteilen | Zugriffsregeln der Ressource | [`assets.library`](minirp://assets/minirp.api/assets) |
| `text` | Text kodieren und dekodieren | Zugriffsregeln der Ressource | [`text.library`](minirp://assets/minirp.api/text) |
| `media` | Medien mit FFmpeg auf dem Host verarbeiten | Zugriffsregeln der Ressource | [`media.library`](minirp://assets/minirp.api/media) |
| `network` | Daten mit cURL auf dem Host übertragen | `http` | [`network.library`](minirp://assets/minirp.api/network) |
| `pdf` | PDFs lesen und erstellen | Zugriffsregeln der Ressource | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `hooks` | Zustand ausgeben, Hot Streams lesen und Lebenszyklusereignisse abonnieren | Zugriffsregeln der Ressource | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `actions` | RPC-Stubs nutzen | Zugriffsregeln der Ressource | [`actions.library`](minirp://assets/minirp.api/actions) |
| `attachments` | Anhänge des aktuellen Aufrufs lesen | Zugriffsregeln der Ressource | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `picker` | Dateien oder Medien auswählen | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `secrets` | Zugangsdaten speichern, autorisieren und nutzen | `secrets` und `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `harness` | Autorisierte Sitzungsoperationen ausführen | Je nach Methode `harness.read`, `harness.write` oder `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Methodensignaturen lesen

Im Speicher `methods` findest du unter dem Methodennamen deren Zweck und vollständige Signatur. In Signaturen genannte SDK-Typen stehen in derselben Library im Feld `types` des Datensatzes `root` im Speicher `documentation`. Zum Beispiel listet `types.NativeCommand` die Felder für FFmpeg-Befehle auf.

```ts
const info = (await api.skills.list()).find(s => s.url === "minirp://skills/minirp.api/media")
if (info) {
    const doc = await api.library.open(info.documentation)
    try {
        return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("ffprobe"))
    } finally {
        await doc.close()
    }
}
```

Der eingebaute Skill `hooks` exportiert Host-Ereignisse. Finde seine Dokumentations-Library über `api.skills.list()` und lies Einträge wie `event:chat-loaded` im Speicher `methods`. Ordne mit `actions.subscriptions` die URL eines Host- oder Plugin-Ereignisses einer typisierten, im eigenen Paket deklarierten Action zu. Das ältere Feld `hooks` bleibt für lokale Callbacks auf Host-Ereignisse nutzbar.

Agents können das Verzeichnis über das Thema `api` in `read_manual` nachschlagen und Dokumentationsdatensätze im Code Mode direkt lesen.

```js
return await skills.library.transaction({
    url: "minirp://assets/minirp.api/media", store: "methods",
    operations: [{op: "get", key: "ffprobe"}]
})
```

FFmpeg und cURL laufen ohne Linux-Arbeitsbereich direkt auf dem Host. FFmpeg kann Hardwarebeschleunigung verwenden, sofern Gerät und Format dies unterstützen. Für den Netzwerkzugriff müssen die erlaubten Origins im Manifest stehen.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · [Français](../../fr/plugins/host-skills.md) · **Deutsch**
<!-- /doc-languages -->
