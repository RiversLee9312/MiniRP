<a id="topic-1"></a>

# Datenbank und strukturierter Zustand

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## DB

SQLite übernimmt die Persistenz. Ein Plugin kann nur seine eigenen Partitionen `session`, `room`, `chat` oder `preset` öffnen. Standard ist `session`. Alle Methoden benötigen die Berechtigung `db`. Schlüssel sind Zeichenfolgen mit 1–500 Zeichen. Für Schreib- und Ersetzungstext gilt ein Limit von 256 Ki UTF-16-Codeeinheiten. `revision` verhindert das Überschreiben bereits gespeicherter Änderungen anderer Aufrufe.

| API | Argumente und Ergebnis |
| --- | --- |
| `db.get` | `{scope?,key,start?,length?}` → bei fehlendem Eintrag `{missing:true}`, sonst `{key,revision,content,total_chars,start,next_offset}`. `length` ist standardmäßig 12000, höchstens 64000. `next_offset:null` kennzeichnet das Ende. |
| `db.put` | `{scope?,key,content,expected_revision?}` → `{key,revision,total_chars}`. Bestehende Schlüssel erfordern die aktuelle Revision. Bei Neuanlage ist `0` möglich. |
| `db.patch` | `{scope?,key,old_string,new_string,replace_all?,expected_revision?}` → `{key,revision,total_chars}`. Standardmäßig muss `old_string` eindeutig sein. Kein Treffer oder eine konkurrierende Änderung führt zur Ablehnung. |
| `db.delete` | `{scope?,key,expected_revision}` → `{deleted:true,key}`。 |
| `db.list` | `{scope?,prefix?,after?,limit?,notes_only?}` → `{entries,next_after}`. `entries` enthält `key,revision,chars,snippet`. Übergib `next_after` der vorherigen Seite als `after` für die nächste Seite. |
| `db.search` | `{scope?,query,match?,prefix?,offset?,limit?,newest_first?,notes_only?}` → `{matches,next_offset,algorithm}`. Setze `match` auf `all`, `keys` oder `content` für die SQLite-FTS5-Trigrammsuche oder die wörtliche Suche. |

Bei `db.list` und `db.search` beträgt der Standardwert von `limit` 30, zulässig sind 1–200. Mit `notes_only` lassen sich Einträge ausblenden, deren Schlüssel mit einem Unterstrich beginnen.
<a id="topic-3"></a>

## Strukturierter Zustand und Karten

`api.environment` kann `session`, `chat`, `room`, `preset`, `agent` und im Ensemble `participant` bereitstellen. Fehlt das Objekt im aktuellen Ereignis, kann das Feld fehlen oder `null` sein. Sowohl DB-API als auch strukturierter Zustand unterstützen `session`, `room`, `chat` und `preset`. In gewöhnlichen Gesprächen bezeichnen `room` und `chat` denselben Speicherbereich. Im Ensemble umfasst der Room-Scope alle Chats des Raums. Der Host trennt Chat-Scopes nach Room und Chat.

| API | Argumente und Ergebnis |
| --- | --- |
| `state.get` | `{key}` → `{key,scope,value,revision}`. Liest nur Einträge, die das eigene Plugin deklariert hat und für die der aktuelle Kontext vorhanden ist. |
| `state.set` | `{key,value,expected_revision}` → wie oben. Die Revision muss übereinstimmen. `value` ist ein JSON-Objekt mit höchstens 32.768 Zeichen. |
| `stateEntries[].onChange` | Sendet nach dem Speichern eines neuen Werts `{name:"state.changed",key,scope,value,previous,revision}` an einen Hook dieses Pakets. Ein unveränderter Wert behält die Revision. |
| `skills[].stateEntries` | Erlaubt ausgewählten Rollen, deklarierte Einträge des Plugins zu lesen. Das erzeugte Lesewerkzeug liefert `db_key` für `db_read` und `db_watch`. Änderungen nehmen die Fachwerkzeuge des Plugins vor. |
| `skills[].cards` | Erlaubt ausgewählten Rollen, deklarierte Karten dieses Plugins zu referenzieren. Der gebundene Zustand wird aus dem aktuellen Scope gelesen. |

Bei Einträgen mit `onChange` reserviert der Host vor dem Schreiben in SQLite einen Platz in der Benachrichtigungswarteschlange. Ist sie voll, meldet `state.set` einen Fehler. Wert und Revision bleiben erhalten. Der Aufrufer kann den Vorgang später mit der aktuellen Revision wiederholen.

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
