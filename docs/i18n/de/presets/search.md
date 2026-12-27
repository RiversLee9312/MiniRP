<a id="topic-1"></a>

# Websuche

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · [Français](../../fr/presets/search.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## So funktioniert die Websuche

Der boolesche Wert `search_enabled` ist der einzige Websuche-Schalter der gesamten Vorlage und standardmäßig aktiviert. Ist er aktiv, können Chat-Figuren, EnvAgent und PresetAgent den einheitlichen Skill `Search` verwenden, um echte Webseiten abzufragen. Sie teilen sich dieselbe Such- und Abrufkonfiguration und denselben Cache, statt an einen eigenen Suchagenten zu delegieren. Ist er deaktiviert, stehen der Skill `Search`, `search` und `openUrl` nicht zur Verfügung; vorhandene Suchcaches bleiben für den Room bzw. die Vorlage lesbar und lassen sich nach dem Reaktivieren weiterverwenden.

Die Suche fragt nur die konfigurierte Such-API (DeepSeek, Tavily, Exa oder Brave Search) ab und versucht bei fehlender Konfiguration oder Fehlern Mwmbls schlüssellose Such-API. Der Host schreibt die Abfrage nicht um und steuert nie Suchmaschinen über den lokalen Browser. `search({query, limit?})` liefert vollständige Trefferdatensätze; `limit` ist die maximale Anzahl der Treffer (1–50, Standard 8), und es können weniger zurückkommen – Tavily und Brave Search liefern höchstens 20 Ergebnisse pro Anfrage. Ergebnisse und Seiteninhalte werden in die schreibgeschützte Library `searchCache` und verwaltete Assets geschrieben; Agents und Plugins können den Cache nicht direkt schreiben.

`openUrl({url, backend?})` liest das Markdown einer Seite. Der Standardwert `auto` nutzt zuerst den Cache und folgt dann der Abrufrichtlinie des Hosts, indem er die konfigurierte Abruf-API (DeepSeek, Tavily oder Exa) aufruft; nur wenn die API scheitert, leeren Text liefert oder ausdrücklich Kürzung meldet, fällt er auf den modellfreien lokalen Browser zurück. `backend` wählt ausdrücklich `api`, `local` oder `api_then_local`. Der lokale Browser führt Seiten-JavaScript aus und erfasst den gesamten Inhalt; kein Modell klickt, scrollt, bedient eine Suchmaschine oder erfindet Seitentext. Der lokale Abruf wartet begrenzt, bis sich das Body-DOM und eingebettete Frames gleicher Herkunft stabilisiert haben; nicht lesbare Frames werden als `partial` markiert, Zeitüberschreitungen als `unknown`, niemals als `complete`. Die Desktop-App verwendet isolierte Browserprofile für den lokalen Seitenabruf; Android bietet derzeit kein isoliertes Browserprofil, daher nutzt der automatische Abruf nur die API und lehnt ausdrückliches `local` ab. Der lokale Desktop-Abruf nutzt Defuddle 0.19.13, entfernt Vorlagenrauschen und erhält GFM-Tabellen, absolute Links sowie vollständige lange Artikel; der Text eingebetteter Frames gleicher Herkunft wird an das Ergebnis angehängt.

Beim Erstellen einer Vorlage fragt PresetAgent, ob Websuche erlaubt ist, und speichert die Wahl im booleschen Feld `search_enabled` von `preset.library`. Bestehende ausdrückliche Entscheidungen oder Bevollmächtigungen werden übernommen; sonst fragt er nach. Ältere `agentic_search`-Vorlagen erlaubten die Suche sowohl bei true als auch bei false; beim Lesen werden sie daher zu `search_enabled = true` migriert und die Originaldatei gesichert.

<a id="topic-3"></a>

### Geltungsbereich und Konfiguration

- `templates/chat.library → template → root → instructions` definiert Verhalten, Stimme, Entscheidungen und Grenzen der Figur oder des Spielleiters gegenüber dem Spieler.
- Suchergebnisse und Seiten sind externe Belege. Halte die Welt in `world.summary`, `world.rules`, `canon` und Phasenrichtlinien fest. Schreibe Chatanweisungen aus Sicht der Figur und bewahre Hintergrundwissen in der Welt- und Vorlagenkonfiguration auf.
- `search_enabled` ist der einzige Websuche-Schalter und gilt für die gesamte Vorlage, nicht getrennt für Rollen oder Spielmodi. Beim Ausschalten bleiben vorhandene Caches lesbar; beim Einschalten ist die Suche wieder verfügbar.
