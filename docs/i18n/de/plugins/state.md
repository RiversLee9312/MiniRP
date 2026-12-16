<a id="topic-1"></a>

# Datenbank und strukturierter Zustand

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Library

```ts
const volume = await api.Storage.getContainer("plugin")
const file = await api.ContainerFS.getFile(volume, "settings.library")
const asset = await api.ContainerFS.open(file, ["read"])
try {
    const db = await api.Library.openDB(asset)
    try {
        const tx = db.transaction("settings", "readonly")
        const flag = await tx.store.get("flag")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(asset) }
```

Nach einem Update mit derselben Paketidentität und Signaturzertifikat migriert `api.Storage.getContainer("plugin", scope)` die Daten der alten `db`-API beim ersten Zugriff. Öffne `data.library` über `api.ContainerFS`. Der Store `entries` behält die ursprünglichen Schlüssel und speichert je Datensatz `content`, `revision` und `updatedAt`. Die Bibliothek ist beschreibbar. Der Host prüft die Migration und behält die alte Datenbank als Sicherung.

<a id="topic-3"></a>

## Strukturierter Zustand und Karten

`api.environment` kann `session`, `chat`, `room`, `preset`, `agent` und im Ensemble `participant` bereitstellen. Fehlt das Objekt im aktuellen Ereignis, kann das Feld fehlen oder `null` sein. Sowohl DB-API als auch strukturierter Zustand unterstützen `session`, `room`, `chat` und `preset`. In gewöhnlichen Gesprächen bezeichnen `room` und `chat` denselben Speicherbereich. Im Ensemble umfasst der Room-Scope alle Chats des Raums. Der Host trennt Chat-Scopes nach Room und Chat.

| API | Argumente und Ergebnis |
| --- | --- |
| `db.transaction("state", "readonly").store.get(key)` | `{key,value,revision}` |
| `const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | Sendet nach dem Speichern eines neuen Werts `{name:"state.changed",key,scope,value,previous,revision}` an einen Hook dieses Pakets. Ein unveränderter Wert behält die Revision. |
| `skills[].stateEntries` | Den Zustand über die schreibgeschützte Library des autorisierten Skills lesen. Änderungen erfolgen über Plugin-Aktionen. `api.Skills.inspect(skillUrl)` → `stateLibrary` → `state` → `db_key` → `api.Hooks.watch({key})`. |
| `skills[].cards` | Erlaubt ausgewählten Rollen, deklarierte Karten dieses Plugins zu referenzieren. Der gebundene Zustand wird aus dem aktuellen Scope gelesen. |

Bei Einträgen mit `onChange` reserviert der Host vor dem Schreiben in SQLite einen Platz in der Benachrichtigungswarteschlange. Ist sie voll, meldet `tx.done` einen Fehler. Wert und Revision bleiben erhalten. Der Aufrufer kann den Vorgang später mit der aktuellen Revision wiederholen.

```js
const container = await api.Storage.getContainer("plugin", "room")
const file = await api.ContainerFS.getFile(container, "state.library")
const url = await api.ContainerFS.open(file, ["read", "write"])
try {
    const db = await api.Library.openDB(url)
    try {
        const tx = db.transaction("state", "readwrite")
        const {revision} = await tx.store.get("station")
        await tx.store.put({revision, value: {line: "Ready"}}, "station")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(url) }
```

Alle Felder, Beispielprogramme, das Verhalten von Abonnements und die Erkennung doppelter Ereignisse beschreibt der [Leitfaden zur Plugin-Integration](automation.md).

<a id="topic-4"></a>

### Karten lokalisieren

Deklariere zu übersetzende Texte in `cards[].labels`. Pro Karte sind 1–48 Textschlüssel möglich. Schlüssel beginnen mit einem lateinischen Buchstaben (A–Z, a–z), sind höchstens 48 Zeichen lang und dürfen außerdem Ziffern und Unterstriche enthalten. Jeder Text darf bis zu 240 Zeichen umfassen.

```json
{
  "cards": [{
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
  }],
  "i18n": {
    "locales": {
      "zh-Hans": {
        "/cards/0/title": "值班状态",
        "/cards/0/labels/current": "最新上报"
      },
      "zh-Hant": {
        "/cards/0/title": "值班狀態",
        "/cards/0/labels/current": "最新回報"
      }
    }
  }
}
```

Karten mit `labels` erhalten automatisch `$labels`, `$title` und `$locale`. Verwende diese drei Schlüssel nicht im gebundenen Zustand. Beim Öffnen einer Karte oder Wechsel der Oberflächensprache ermittelt der Host ihre Texte erneut gemäß den [Lokalisierungsregeln des Manifests](runtime.md#topic-6). Gespeicherter Zustand und signiertes Programm bleiben erhalten. Zustandsfelder wie Nutzereingaben und Berichte behalten ihren Originaltext. Auch [Karten für Werkzeugspuren](skills-settings.md#topic-3) unterstützen diese Deklaration.

Handler können mit `defineI18n` aus dem SDK sprachabhängige Inhalte erzeugen. Ein Werkzeug kann seinem Ergebnis eine Übersetzung beifügen, auf die die Ergebniskarte über `$data` zugreift. Ermittle den Text bei jedem Callback anhand der aktuellen Sprache. Eigenständige Feldbeschriftungen, die unmittelbar der Oberflächensprache folgen sollen, gehören in `cards[].labels`.
