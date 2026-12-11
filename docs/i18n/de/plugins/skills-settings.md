<a id="topic-1"></a>

# Skills und Einstellungen

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

Skills deklarieren `{name, title?, description, agents, instructions?, tools?, hooks?}`. Ein Skill kann mehrere Werkzeuge oder nur Anweisungen enthalten. Jedes Werkzeug steht in `tools` seines Skills. `agents` darf `chat`, `env`, `preset`, `search`, `fetch` und `temporary` enthalten. Das integrierte Base-Plugin bietet auch Skills für `plugin`. Werkzeuge deklarieren `{name, title?, description, parameters, handler, returnType?, presentation?}`. Dabei ist `parameters` ein JSON-Schema mit `type:"object"` auf oberster Ebene und `handler` eine Hook-URL dieses Pakets. Das Modell sieht den Werkzeugnamen `plugin_<id>_<name>` mit höchstens 64 Zeichen. Werkzeugnamen sind im ganzen Plugin eindeutig.

Skills und Werkzeuge können ein sichtbares `title` bereitstellen. Übersetze Titel in `i18n.locales` mit `/skills/0/title` oder `/skills/0/tools/0/title`. Modellaufrufe, Plugin-Actions und Archive verwenden weiterhin das stabile `name`.

Der Agent sieht zuerst die Skill-Beschreibung. Nach der Aktivierung mit `activate_skill` sind die Werkzeuge ab der nächsten Modellanfrage verfügbar. Der Host ruft beim Werkzeugaufruf die deklarierte Action mit `event.name = "skill.tool"` sowie `skill`, `tool` und `arguments` auf. Plugins können dieselbe Action-URL über `actions.invoke` aufrufen. Dann erhält der Handler ein Ereignis vom Typ `actions.invoke` mit gewöhnlicher Action-Autorisierung. `skills[].hooks` kann `skill.activated`, `turn.started`, `turn.finished`, `tool.started` und `tool.finished` binden. Alle Callbacks verwenden paketinterne Actions-Hook-URLs.

Code Mode ist standardmäßig aktiv. Der Systemprompt enthält Nutzungshinweise und `exec` führt ab der ersten Anfrage JavaScript in einem neuen V8-Isolat aus. Lade mit `activate_skill({names: ["skill-id"]})` die Anleitungen mehrerer Skills und verwende ihre Werkzeuge ab der nächsten Anfrage in `exec`. `skills[skillId][toolName](args)` und `inspect_skill(skillId)` geben Promises zurück. Die integrierte Code-Mode-Bibliothek enthält den vollständigen Leitfaden.

`returnType` ist standardmäßig `"json"`. Bei `"asset-url"` liefert der Handler direkt eine Asset-URL als Zeichenfolge oder ein Array solcher Zeichenfolgen, zum Beispiel `return [api.assets.url("report"), api.assets.url("cover")]`. Der Host prüft den Zugriff des Plugins auf jede Ressource, erteilt der aufrufenden Agentensitzung die Freigabe und prüft Signatur, Sichtbarkeit und Vorlagen-Scope bei jedem Lesen erneut.

Nachrichtenanhänge und Werkzeugressourcen erreichen Agenten als Asset-URLs. Anhang-URIs haben die Form `minirp://assets/minirp.attachments/<id>`. Das Modell kann `assets` aktivieren oder die unveränderte URL einem anderen Skill-Werkzeug übergeben. Dieses liest die übergebene Ressource mit `api.assets.open(url)` oder `api.assets.read(url)`. Die Freigabe von Arbeitsbereichsanhängen und weitergereichten Ressourcen gilt nur für den aktuellen Aufruf. Ein Werkzeug kann `returnType: "asset-url"` deklarieren und eine empfangene URL an denselben Agenten zurückgeben.

Der Host stellt Werkzeuge nach den Fähigkeiten der Sitzung bereit. Werkzeuge mit Asset-URL-Rückgabe erscheinen in Sitzungen mit Asset-Leserecht. Kartenwerkzeuge erscheinen in darstellungsfähigen Chat-, Env- und Preset-Sitzungen. Beim Aufruf wird erneut geprüft, ob das Plugin installiert und für die aktuelle Vorlage verfügbar ist.

- `view_url_metadata` liefert Paketnamen, Ressourcen-ID, Herkunft, MIME-Typ, bekannte Bytegröße und Beobachtbarkeit der URL.
- `watch_asset({url})` abonniert ein für die Sitzung lesbares Asset mit Deklaration `listenable: true`. Das Werkzeug liefert die deklarierte Ereignisquelle. `unwatch_asset({url})` beendet das Abonnement.
- `grep` durchsucht Rohtext oder vom Anhanghandler extrahierten Text. `pattern` verwendet standardmäßig reguläre Ausdrücke von ripgrep. `literal: true` sucht wörtlich. Ergebnisse enthalten Zeilennummern, Spalten und Kontext. `from_line` beginnt bei 1. Mit `next_line` lässt sich die Suche fortsetzen.
- `raw_grep` durchsucht Rohbytes. Jede Zeile zeigt bis zu 32 durch Leerzeichen getrennte Bytes, nach je acht Bytes mit ` | ` gruppiert. Regex durchsucht einzelne dargestellte HEX-Zeilen. `literal: true` behandelt Eingaben wie `50 4B 03 04` als zusammenhängende Bytes auch über Zeilen und Stream-Blöcke hinweg. `from_offset`, `next_offset` und `match_offset` zählen Rohbytes ab null.
- `view_image` zeigt Bilder. `view_video` und `view_audio` verarbeiten vollständige Audio- und Videoinhalte. Vollständiges Video wird über die Medieneingabe von Gemini gesendet.
- `view_video_frame` extrahiert mit `start_ms` ein Videobild. `view_video_audio_clip` entnimmt mit `start_ms` und `duration_ms` einen Ausschnitt der Videotonspur, standardmäßig 10 Sekunden ab Anfang und höchstens 30 Sekunden pro Aufruf. `view_pdf_page` rendert die angegebene `page`, Seitenzahlen beginnen bei 1.
- `view_pdf_metadata`, `view_image_metadata` und `view_video_metadata` liefern Eigenschaften von PDF-Dateien, Bildern und Videos. Die Felder hängen von Plattform und vorhandenen Dateieigenschaften ab.

Beide Suchwerkzeuge akzeptieren `context` für bis zu fünf Zeilen vor und nach dem Treffer. `limit` liefert standardmäßig 20 Trefferzeilen. Auch die Ausgabelänge begrenzt Ergebnisse. Mit `pattern: "^"` kannst du Text oder HEX fortlaufend durchsehen.

Bei Bildern, Videoframes, PDF-Seiten und OpenUI-Screenshots beträgt die maximale Kantenlänge 4096 Pixel. Ansichtswerkzeuge akzeptieren optional `viewport: {x, y, width, height}` mit Ursprung links oben. Für Bilder, Frames und Karten gelten Quellpixel, für PDFs Seitenpunkte. Zuerst wird der Bereich zugeschnitten oder direkt gerendert, dann die Ausgabegröße begrenzt. `source_width` und `source_height` geben die Grenzen vor dem Zuschneiden an. Ganze PDF-Seiten behalten die 1400-Pixel-Vorschau, Ausschnitte sind mit bis zu 4096 Pixeln möglich. Standard-Kartenscreenshots verwenden weiter die kleinere Vorschaugröße.

`assets` kann schreibbare Assets mit Freigabe für die aktuelle Sitzung bearbeiten. Drittanbieter-Plugins deklarieren `writable: true` im signierten Manifest. Änderungen gehen in die Ressourcenkopie der aktuellen Vorlage. Bei Recherche-Assets wird die Version der aktuellen Verzweigung aktualisiert.

Alle Sitzungen mit `assets` können Ressourcen abonnieren, auch temporäre. Abonnements werden je Sitzung gespeichert. Änderungen verwenden [Asset-Änderungsereignisse](actions-assets.md#topic-5) und ergänzen vor der nächsten Modellanfrage dieser Sitzung einen Hinweis. Mehrere Änderungen zwischen zwei Anfragen werden zur jüngsten zusammengefasst. Bei Zustellung prüft der Host Freigabe und Vorlagen-Scope erneut. Leerlaufende Sitzungen erhalten die Meldung bei der nächsten Anfrage.

`search` bietet `search` und `open_url` für ChatAgent bei delegierter Suche sowie für EnvAgent, PresetAgent und PluginAgent. `search-full` bietet zusätzlich `real_search`, `real_fetch`, `virtual_search`, `cache_page` und `cache_search_results` für ChatAgent ohne delegierte Suche, SearchAgent und BrowserAgent. Pro Runde wird nur einer der beiden Skills zugewiesen. SearchAgent übermittelt Ergebnisse mit `search-workflow` an den Aufrufer. Ein selbst recherchierender ChatAgent kann Ergebnisse zwischenspeichern und dann antworten.

BrowserAgent nutzt `browser` für Navigation, Accessibility-Baum, Seiteninteraktion und Markdown-Erfassung. Abrufaufgaben verwenden `browser-fetch-workflow` und dessen `finish_fetch`. Aufgaben auf Ergebnisseiten verwenden `browser-search-workflow` und dessen `finish_search`. Beide Abläufe bieten `fail_request`.

Persistente Sitzungen können nach Aktivierung von `assets` ihre eigenen Dateien verwalten. Erstelle mit `create_asset`, Dateinamen und optionalem MIME-Typ eine schreibbare Datei aus UTF-8-Text, einer freigegebenen Asset-URL oder leerem Inhalt. Verwalte Sitzungsdateien mit `list_assets`, `rename_asset` und `delete_asset`. Ändere Inhalte mit `text_edit`, `bin_patch` oder `container.import_asset`. In der Antwort kannst du die tatsächlich vom Erstellungswerkzeug gelieferte URL mit `[下载报告](minirp://assets/minirp.agent/<uuid>)` teilen. Antwortlinks behalten Dateinamen und Version zum Veröffentlichungszeitpunkt.

`text_edit` ersetzt anhand exakter Übereinstimmung mit `old_string`. Bei mehreren Treffern sind mehr Kontext oder explizites `replace_all` nötig. `bin_patch` prüft an `offset` zunächst `old_hex` und schreibt dann `new_hex` im Format von `raw_grep` mit Leerzeichen und `|` zur Gruppierung. Die jeweiligen Versionen beider schreibbarer Asset-Typen lassen sich aus dem Spielstand wiederherstellen.

Jedes Ansichtswerkzeug akzeptiert `url`. Kompatible Modelle erhalten die Medieninhalte. Das zurückgegebene `sample_url` bleibt als Werkzeugargument nutzbar. Der Host berücksichtigt deklarierte Eingabemodalitäten und Protokollgrenzen. Ohne Angaben des Modells gelten die vom Protokoll unterstützten Typen. Android verwendet Systemkomponenten für die Extraktion. Der Desktop nutzt Popplers `pdftoppm` und `pdfinfo` sowie FFmpegs `ffmpeg` und `ffprobe` aus PATH für Ausschnitte und Metadaten.

Fehlt dem aktuellen Modell Bild- oder Audioeingabe und ist in den Einstellungen ein entsprechendes Beschreibungsmodell ausgewählt, liefert das Ansichtswerkzeug `source_url` und eine textuelle `description`.

<a id="topic-3"></a>

## Darstellung von Werkzeugspuren

Ergänze `presentation` in `skills[].tools[]`, um in Android- und WebUI-Werkzeugspuren schreibgeschützte OpenUI-Karten anzuzeigen. `arguments` und `result` bestimmen die Karten für Argumente und Ergebnis. Eine von beiden genügt. Ihre Werte sind die `id` aus `cards` auf oberster Ebene desselben signierten Manifests. Sie können getrennt von Antwortkarten deklariert werden. Karten für Spuren lassen das Feld `state` aus.

Ein Werkzeug `report` deklariert beispielsweise `"presentation": {"arguments":"report-input", "result":"report-output"}`. Die zugehörigen Karten werden im selben Manifest deklariert.

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` enthält Argumente oder Ergebnis dieses Werkzeugaufrufs. Nach JSON-Parsing wird ein Objekt, Array, eine Zahl, ein boolescher Wert, eine Zeichenfolge oder `null` übergeben. Bei reinem Textergebnis erhält die Karte eine Zeichenfolge. Im Beispiel enthalten die Argumente `line` und das Ergebnis `value.line`.
- `$tool` ist der vom Host gelieferte vollständige Werkzeugname, etwa `plugin_room-status_report`. `$phase` ist `arguments` oder `result`.
- `$title` ist der lokalisierte Kartentitel zur direkten Anzeige. `$locale` ist die Sprachkennung der aktuellen Darstellungsanfrage oder eine leere Zeichenfolge, falls keine angegeben wurde.
- Deklariert die Karte `labels`, liest du übersetzte Feldtitel und Hinweise über `$labels.<key>`. Normale Antwortkarten verwenden denselben [Vertrag zur Kartenlokalisierung](state.md#topic-4).
- Zu den Komponenten für Spuren gehören `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title` und `ToolFacts`. Schreibgeschützte Seiten deaktivieren Aktionen. Die Inhaltssicherheitsrichtlinie blockiert Netzwerk-, Bild- und Asset-Zugriffe sowie Worker. Reine Ausdrücke können Anzeigewerte berechnen. Übergib Argumente und Ergebnisse als Kartendaten und halte das signierte OpenUI-Programm unverändert.
- Das Modell erhält die ursprüngliche Werkzeugdefinition und den Rückgabewert. Der Rohtext von Argumenten und Ergebnis lässt sich aus der Spur kopieren. Ohne Darstellungsdeklaration, bei fehlender Karte, Render- oder Werkzeugfehlern oder überschrittenem Datenlimit zeigt der Host den ursprünglichen Text oder das JSON.

Rufe das Werkzeug in einem echten Chat auf. Klappe die Spur aus und prüfe Argumente, Ergebnis und Kopieren der Rohdaten. Löse einen Fehler aus oder verwende eine nicht darstellbare Karte und prüfe die Les- und Kopierbarkeit des Rohtexts. Prüfe lange Felder am Telefon oder in einem schmalen Fenster. Ein vollständiges Manifest bietet das [Beispiel zum Terminalstatus](../../../../examples/room-status/plugin/manifest.json).

`ToolFacts(rows, status, note, more, less)` dient schreibgeschützten Spuren. Übergib bis zu 18 Felder der Form `{label, value, mono?}`. Titel und Werte sind reine Zeichenfolgen, `mono` stellt den Wert nichtproportional dar. Text ist auswählbar. Lange Felder klappen einzeln auf. Leere `status` und `note` werden ausgeblendet. `more` und `less` beschriften das Auf- und Zuklappen. Übersetzungen können über `$labels` der Karte bereitgestellt werden.

<a id="topic-4"></a>

## Einstellungen

`settings.get({key})` benötigt die Berechtigung `settings`. Es liest einen deklarierten werthaltigen Knoten des Pakets und liefert eine Zeichenfolge, einen booleschen Wert oder standardmäßig `null`. Nutzereingaben speichert der Host. Änderungen lösen `settings.changed` des Pakets aus.

<a id="topic-5"></a>

### Secret Storage

Deklariere im signierten Manifest unter `permissions` die Berechtigung `secrets`. Speichere Schlüssel-IDs in gewöhnlichen Einstellungen und lies den geheimen Text zur Laufzeit über `api.secretStorage`. IDs bestehen aus 1–128 ASCII-Kleinbuchstaben, Ziffern oder Bindestrichen.

- `getSecret(id)` liefert eine Zeichenfolge oder bei fehlender ID `null`.
- `setSecret(id, secret)` schreibt oder ersetzt eine Zeichenfolge mit höchstens 16 KiB UTF-8.
- `listSecrets()` listet die Schlüssel des Plugins nach ID sortiert auf.
- `deleteSecret(id)` löscht den angegebenen Schlüssel. Wiederholtes Löschen ist zulässig.

Aufrufe sind asynchron. Geheimnisse sind nach Arbeitsbereich, Paketname und Signaturidentität getrennt und unterliegen dem Vorlagen-Scope. Entwurfsvorschauen können Geheimnisse installierter Plugins nicht lesen. Sie bleiben lokal und werden aus Vorlagen- und Gesprächsexporten ausgeschlossen. Lies sie nur für nötige Authentifizierung. Werkzeug- und Action-Ergebnisse sowie gewöhnliche Protokolle sollten nur erforderliche, nicht sensible Angaben enthalten.

```js
const id = await api.settings.get({ key: "credential" });
const token = typeof id === "string" && id ? await api.secretStorage.getSecret(id) : null;
```

Die Such- und Webabrufeinstellungen von Base verwenden denselben Speicher mit Dienstnamen als Schlüssel-IDs. Windows nutzt die DPAPI des aktuellen Nutzers, Android den Android Keystore und Linux einen Schlüssel im privaten Konfigurationsverzeichnis des Nutzers zur Verschlüsselung.

Android und Desktop verwenden dieselbe in HarnessCore integrierte Einstellungsdeklaration `minirp.base`. Sie liefert Gruppen, Seitenreihenfolge, Abrufoptionen und Open-Source-Lizenzen. Links der Deklaration öffnen Host-Editoren für Modelle, Anbieter und plattformspezifische Einstellungen.

| Knoten `type` | Felder und Verhalten |
| --- | --- |
| `group` | Deklariert mit `items` untergeordnete Knoten unter einem gemeinsamen Titel. |
| `page` | Deklariert mit `items` eine eigenständig zu öffnende Unterseite. |
| `boolean` | `default` ist ein boolescher Wert mit Schalterdarstellung. |
| `choice` | `options:[{value,title}]` mit 1–20 Einträgen. `default` kann den voreingestellten Optionswert festlegen. |
| `text` | `default` ist eine Zeichenfolge. `multiline:true` aktiviert mehrzeilige Eingaben mit bis zu 16.000 Zeichen. |
| `link` | `url` ist eine Actions-Hook-URL. Anklicken stellt die entsprechende Action zu. |
| `markdown` | `content` verweist auf eine Asset-ID mit MIME-Typ `text/markdown`. Alternativ enthält `markdown` eingebetteten Text. Android lädt pro Seite höchstens 256 KiB. |
| `openui` | `assetUrl` verweist auf ein in diesem Paket deklariertes `text/plain`-Asset. Der Host liest die statische oder dynamische Ressource und rendert OpenUI direkt im Listeneintrag. Im Manifest steht nur die Ressourcenadresse. |

Knoten verwenden ein paketweit eindeutiges `key` und benötigen außer bei Markdown ein `title`. Übersetze Titel, Beschreibungen, eingebettetes Markdown und Optionstitel per [Manifestlokalisierung](runtime.md#topic-6). Bestehende Sprachzuordnungen über `titles` bleiben nutzbar. Pro Gruppe sind 50 Einträge bei höchstens fünf Ebenen zulässig. Interne Einstellungsbindungen des Hosts sind integrierten Plugins vorbehalten.

Android zeigt mit dem optionalen Feld `icon` ein Einstellungssymbol an, etwa `"icon": "minirp://assets/example.minichat.roomstatus/settings-icon"`. Die URL verweist auf eine unter `assets` im eigenen Paket deklarierte PNG-, JPEG- oder WebP-Ressource. Private Assets sind zulässig. Statische Dateien und dynamische Assets durchlaufen Asset-Stream und Scope-Prüfung des Hosts. Android liest bis zu 256 KiB.

OpenUI-Einstellungseinträge übernehmen Vorlagen-Scope und Sichtbarkeit des Assets. Der Host stellt der Karte die Zeichenfolgen `$appPlatform` und `$appVersion` für die Anzeige von App-Plattform und Version bereit.
