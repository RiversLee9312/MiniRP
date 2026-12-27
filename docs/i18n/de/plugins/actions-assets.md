<a id="topic-1"></a>

# Actions, Assets und Plattform-I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## Actions & Hooks

Öffentliche Ergebnisse verwenden camelCase. Verwende `nextOffset` aus `api.Text.read` als nächste Startposition, bis der Wert `null` ist. `api.Pdf.renderPage` liefert die ursprünglichen Maße in `sourceWidth` und `sourceHeight`. `api.Actions.publishOutput` gibt für jede Eingabe den vollständigen Text in `output` zurück und wandelt ihn nicht größenabhängig in ein Asset um; nur die `exec`-Projektion zum Modell speichert übermäßig große Ergebnisse als Asset. In Code Mode liefert `api.Skills.inspect` den Wert `displayName`.

Ein dokumentierter Skill stellt einen TypeScript-Dienst bereit. Das gilt auch für reine Plugin-APIs. Der Stub enthält Methoden mit Promise-Rückgabe und schreibgeschützte Hooks als Ereignisquellen. Lokale Handler bleiben privat. Der Host prüft die Rechte bei jedem Aufruf und jeder Zustellung.

Nur der Eigentümer darf Ereignisse veröffentlichen. Abonnenten ordnen die URL in `actions.subscriptions` einem eigenen Handler zu. Eine Benachrichtigung kann bis zu 16 benannte Asset-URLs enthalten. Ergebnisse und Fehler liefert das Promise der Methode.

Binde den Stub über die ActionURL des Dienstes und lies den Hook als schreibgeschütztes Feld am Stub. Die Hook-URL bezeichnet das Abonnementziel. Für Harness und integrierte Plugins gelten dieselben Regeln zur Registrierung und Bindung. Empfänger binden in `actions.subscriptions` eine eigene typisierte Action.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    refresh(): Promise<void>
    readonly ready: HookField<number>
}
const reports = api.Actions.stub<Reports>("minirp://actions/example.reports/reports")
await reports.refresh()
const latest = await reports.ready.current()
const state = api.Hooks.stateFlow(reports.ready)
const events = api.Hooks.sharedFlow(reports.ready)
```

[Skills](skills-settings.md) · [API](README.md) · [SDK](../../../../sdk/javascript/index.d.ts)

Verliert der Absender oder Empfänger den Zugriff auf eine Vorlage, verwirft der Host deren ausstehende Ereignisse. Eine erneute Freigabe stellt diese Ereignisse nicht wieder zu. Agenten müssen die betroffenen Plugin-Hooks erneut abonnieren. Abonnements in anderen freigegebenen Vorlagen bleiben aktiv.

<a id="topic-3"></a>

### Lange Werkzeugausgaben

Gib Seiteninhalte oder Protokolle zusammen mit Titeln, Exitcodes oder Quell-URLs zurück. Code Mode erhält das vollständige Ergebnis und kann es filtern oder zusammenführen. `api.Actions.publishOutput` gibt ebenfalls den vollständigen Text in `{output}` zurück und wandelt ihn nicht größenabhängig in ein Asset um. Überschreitet das endgültige Ergebnis von `exec` das Modellbudget, gibt der Host eine Vorschau zurück; Sitzungen mit Asset-Zugriff erhalten auch eine URL für das vollständige Ergebnis, das sich mit `api.Ripgrep.search` durchsuchen lässt. Diese für das Modell sichtbare Vorschau ist von der dauerhaften `exec`-Ausgabe (exec output) getrennt: geordnetes JSONL (`log.verbose`, `log.err`, `err`, `result`), das 7 Tage in der Sitzungsdatenbank bleibt. Sehr lange Blöcke oder Segmente liefern aus derselben Projektion eine kurze Vorschau und eine schreibgeschützte Asset-URL; den vollständigen Inhalt liest man segmentweise mit schreibgeschütztem `api.Ripgrep.search` oder autorisiertem `api.Assets.openRead`, wobei besitzende Sitzung, bestätigter Bereich, Berechtigungen und Ablauf geprüft werden. Siehe den [Code-Mode-Leitfaden](codemode.md).

```js
return {
  source: page.url,
  output: page.markdown,
};
```

Eine Streaming-Action liefert Fortschritt als `AsyncIterable<T>`; sammle ihn in dieser Ausführung mit `for await`. Eine Standard-Action kann auch direkt einen `StateFlow<T>` oder `SharedFlow<T>` zurückgeben; der Flow ist an die aktuelle Ausführung gebunden und das Beenden des Iterators gibt nur seinen Leser frei. Ein gewöhnliches AsyncIterable ist kein wiederherstellbarer Flow.

<a id="topic-4"></a>

## Assets

Wähle für `api.Ripgrep.search` und `api.Ripgrep.replace` genau eine Quelle. Verwende `string` für Text, `blob` für Bytes, `asset` für eine autorisierte AssetURL oder `path` für die PathURL einer Datei oder eines Verzeichnisses. `before` und `after` zählen Zeilen außerhalb des gesamten Treffers. Übernimm `path`, `version` und den Bereich mit exklusivem Ende in `edits`. Positionen zählen UTF-16-Einheiten oder Bytes. Bei `.library` gehören auch `store`, `key` und `pointer` dazu. Ändere nur freigegebene Datensätze und prüfe die Änderungen mit `dryRun: true`. Jede Datei wird separat gespeichert.

Eine Asset-URL hat die Form `minirp://assets/<packageName>/<id>`. Jeder Manifest-Eintrag enthält `id`, `type`, `mimeType` und optional `accessibility`.

- Für `type: "file"` gib `path` innerhalb der ZIP-Datei an. Der Host liest den signaturgeprüften Eintrag. Die URL wird nicht als Dateipfad interpretiert. Zulässig sind ASCII-Buchstaben, Ziffern, Punkt, Bindestrich, Unterstrich und das Verzeichnistrennzeichen `/`. Kein Segment darf leer sein.
- Binde für `type: "dynamic"` einen lokalen Handler mit `handler: {handler: "name"}`. Der Handler erhält `asset.requested` mit `url`, `request` (Leseargumente), `sender` (aufrufender Paketname oder `null` des Hosts) sowie `attachment` bei Anhangvorschauen. Gib `Uint8Array`, `ReadableStream<Uint8Array>` oder ein entsprechendes Promise zurück.
- `private` ist Standard und erlaubt nur dem Besitzer-Plugin und Host Zugriff. `protected` verlangt dieselbe effektive `groupId` und denselben geprüften X.509-Zertifikatsfingerabdruck. `public` erlaubt anderen Plugins das Lesen. Gleiche Paketnamen, Zertifikatssubjekte oder öffentliche Schlüssel ersetzen die Fingerabdruckprüfung nicht.

<a id="topic-5"></a>

### Asset-Änderungen beobachten

Setze in der Asset-Deklaration `listenable: true` und verwende unter `changeEvent` die HookURL eines Standard-Skills des eigenen Pakets. Jedes Asset hat einen eigenen Hook. Binde ihn unter `actions.subscriptions` an eine Action mit Rückgabetyp `Promise<void>` im Skill des abonnierenden Pakets.

```json
{
  "actions": {
    "services": { "notes": { "source": "index.ts", "interface": "Notes" } },
    "subscriptions": [{
      "source": {"type":"hook","href":"minirp://hooks/com.example.notes/notes-changed"},
      "target": {"service": { "type": "action", "href": "minirp://actions/com.example.notes/notes" },"method":"refresh"}
    }]
  },
  "skills": [{
    "name": "Notes",
    "description": "Watch note changes.",
    "access": {"plugins": ["same-signer"]},
    "service": {"type":"action","href":"minirp://actions/com.example.notes/notes"},
    "documentation": {"type":"asset","href":"minirp://assets/com.example.notes/guide"}
  }],
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "mimeType": "application/vnd.sqlite3", "accessibility": "public"
  }, {
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": { "type": "hook", "href": "minirp://hooks/com.example.notes/notes-changed" }
  }]
}
```

```ts
interface Notes {
    /** This Asset's committed revision changed. */
    readonly notesChanged: HookField<AssetChangedEvent>;
    /** Refresh the local notes view. */
    refresh(input: { name: string; url: AssetURL; source: HookURL; sender: string;
        reason: string; size?: number; assets: { asset: AssetURL } }): Promise<void>;
}
```

Nach dem Speichern einer neuen Version eines schreibbaren Assets stellt der Host `asset.changed` zu. Eigentümer dynamischer Assets können nach einer Datenänderung `await api.Assets.notifyChanged(api.Assets.url("summary"))` aufrufen. Eine manuelle Benachrichtigung ist nur für deklarierte dynamische Assets möglich. Der Host erzeugt die Ereignisse dieser Quelle.

Die Action erhält `url`, `source`, `sender`, `assets.asset` und `reason`. Beim Schreiben ist der Grund `write` und `size` des neuen Inhalts wird mitgeliefert. Dynamische Benachrichtigungen haben den Grund `invalidate`. Das Ereignis enthält die Ressourcen-URL. Beim Lesen erhält man den aktuellen Inhalt der betreffenden Vorlage. Die Zustellung nutzt Vorlage und Sprache zum Änderungszeitpunkt und erreicht nur Abonnenten mit Leserecht für das Asset in dieser Vorlage. Vor der Zustellung reserviert der Host Warteschlangenplatz für alle zu benachrichtigenden statischen Abonnenten; ist eine Warteschlange voll, schlägt die Veröffentlichung der Benachrichtigung fehl, statt nur diesen Abonnenten zu überspringen. Bei Erfolg liefert `notifyChanged` die Anzahl erfolgreich eingereihter Abonnenten.

<a id="topic-6"></a>

### Dynamischen Text veröffentlichen und lesen

Ersetze `com.example.notes` im Beispiel durch `packageName` aus dem Manifest. Deklariere in `actions.handlers` den Eintrag `"summary": "summary"` und füge diese `Assets`-Deklaration hinzu.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler": {"handler":"summary"}}
```

Registriere den Handler im Einstiegspunkt. Der Host übergibt `api` als zweites Argument des Handlers. Hilfsmodule können `api` als Parameter entgegennehmen.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.Text.encode("Ready");
    },
};
```

Nach der Veröffentlichung öffnet PresetAgent im aktuellen Plugin-Projekt mit `api.Ripgrep.search` die Ressource `minirp://assets/com.example.notes/summary` und prüft auf `Ready`. Beim Lesen wird der installierte Ressourcenhandler in der aktuellen Vorlage ausgeführt. Assets ist für berechtigte Agenten standardmäßig aktiv; der Projekt-Selbsttest stellt nur die installierten öffentlichen Ressourcen des eigenen Projekts bereit.

| API | Argumente und Ergebnis |
| --- | --- |
| `api.Assets.url(id)` | Erzeugt synchron eine URL für eine Ressource dieses Pakets. Ungültige ID-Syntax löst einen Fehler aus. |
| `api.Assets.openRead(url, options?)` | Liefert `{name, mimeType, length, body, close}`. Eine unbekannte Länge wird als `null` angegeben. `body` ist ein lesbarer WHATWG-Bytestrom mit Standard-Reader, BYOB-Reader, asynchroner Iteration und Abbruch. Der Aufrufer muss ihn konsumieren, freigeben oder abbrechen. |
| `api.Assets.openWrite(url)` | Liefert einen Standard-`WritableStream<Uint8Array>`. Schließen bestätigt den atomaren Austausch, Abbruch verwirft ihn. Unterstützt writer, pipeTo und await using. |
| `api.Assets.read(url, options?)` | Liefert `{mimeType, bytes:Uint8Array}`. Für kleine Ressourcen mit bis zu 8 MiB geeignet. Für größere Ressourcen verwende `open`. |

Agenten können eine freigegebene Asset-URL einem Skill-Werkzeug übergeben. In diesem Aufruf öffnen `api.Assets.openRead` und `api.Assets.read` die übergebenen Ressourcen, etwa Arbeitsbereichsanhänge und Ressourcen anderer Werkzeuge. Beim Öffnen prüft der Host die ursprüngliche Freigabe erneut. Siehe [Skills](skills-settings.md) zur Übergabe zwischen Agentenwerkzeugen.

Agenten können freigegebene Assets in Markdown-Antworten verlinken. Beim Anklicken öffnet sich der Speicherdialog des Systems. `Link` von OpenUI unterstützt dieselben Downloads. `Image` lädt Rasterbilder wie PNG, JPEG, GIF, WebP oder AVIF. Der Lesezugriff ist auf die zugehörige Antwort oder Karte beschränkt. In der Sitzung erstellte Dateien und geteilte Dateiversionen werden mit dem Room oder Spielstand exportiert.

`Search` liefert schreibgeschützte Asset-URLs des verwalteten Suchcaches für abgerufene Seiten und Sucheinträge. Seiteninhalte sind Markdown, Einträge JSON. Der Cache liegt in der schreibgeschützten `searchCache`-Library des aktuellen Rooms oder der Vorlage; der Host schreibt vollständige Datensätze in Standard-Library-Transaktionen, und Verzweigungen und Spielstände behalten den passenden Datenbank-Snapshot. Alte `research`-Adressen und frühere Recherche-Assets bleiben lesbar. Zwischengespeicherte Ressourcen werden mit dem Room oder Vorlagenspielstand exportiert. Der Host speichert Inhalte nach Hash und prüft sie beim Import.

<a id="topic-7"></a>

## Chat-Hintergründe für Vorlagen

Deklariere ein Bild, GIF oder kurzes Video als Asset in einem signierten Plugin der Vorlage. Das Manifest-Feld `presetId` muss mit der UUID der Vorlage übereinstimmen. Der Plugin-Scope muss sie einschließen. PresetAgent findet die Ressource in `PresetEditing` über `catalog.library` und richtet den Hintergrund mit `appearance.background_url` ein. Gängige Formate sind PNG, JPEG, WebP, GIF, MP4 und WebM. Videos laufen stumm in Schleife.

Die Vorlage speichert die Einstellungen in `appearance`. `background_url` ist die deklarierte Asset-URL. `background_blur` ist standardmäßig aktiviert. Mit `theme_color` und einem Wert `#RRGGBB` lässt sich die aus dem Hintergrund gewonnene Themenfarbe überschreiben. Bei Animationen und Videos wird ein Vorschaubild ausgewertet, damit die Farbe beim Abspielen stabil bleibt. Eine leere Zeichenfolge für `background_url` oder `theme_color` löscht die jeweilige Einstellung. Hintergrundunschärfe ist ab Android 12 verfügbar. Im Chat wird die Helligkeit an den Hell- oder Dunkelmodus angepasst. Die Ressource wird mit dem zugehörigen Plugin exportiert.

**HEIF → JPEG** Verwende dieses Beispiel nur für ein reines Hintergrund-Plugin. Lass PresetAgent dafür ein neues Projekt anlegen oder das vorgesehene Projekt öffnen. In diesem Projekt aktiviert PresetAgent FFmpeg, PluginDev, Library und Assets und setzt die AssetURL des Anhangs ein. Teste das Plugin, lass es erst nach Freigabe veröffentlichen und prüfe die installierte URL im Vorlagenkatalog.

```js
async function installBackgroundFile(src) {
  const fs = api.ContainerFS
  const root = await api.Storage.getContainer("pluginDraft")
  const file = await fs.getFile(root, "postcard.jpg", {create:true, mime:"image/jpeg"})
  const dst = await fs.open(file, ["read","write"])
  try {
    const r = await api.FFmpeg.run({readAssets:[src], assetUrl:dst,
      args:["-nostdin","-y","-v","error","-i",src.href,"-frames:v","1","-c:v","mjpeg","-q:v","2","-f","image2pipe","pipe:1"]})
    if (r.exitCode !== 0) throw new Error(r.stderr)
  } finally { await fs.close(dst) }
  const url = await fs.open(await fs.getFile(root,"manifest.library"), ["read","write"])
  try {
    await using db = await api.Library.transform(url)
    const m = await db.get("manifest","root")
    const asset = {id:"postcard",type:"file",path:"postcard.jpg",mimeType:"image/jpeg",accessibility:"public"}
    m.assets = [...(m.assets || []).filter(a => a.id !== asset.id), asset]
    await db.put("manifest",m,"root")
    await db.finish()
    return {type:"asset", href:"minirp://assets/" + m.packageName + "/" + asset.id}
  } finally { await fs.close(url) }
}
return await installBackgroundFile({type:"asset", href:"REPLACE_WITH_ATTACHMENT_ASSET_URL"})
```

Ergänze beim Haupt-Asset `backgroundVariants` und verweise mit `square`, `landscape` und `portrait` auf Asset-IDs desselben Plugins. Die drei Seitenverhältnisse sind optional. Die App wählt anhand der verfügbaren Fläche. Bei ähnlicher Breite und Höhe bevorzugt sie die quadratische Variante. Fehlt eine passende Variante, verwendet sie das Haupt-Asset. `catalog.library` führt die Varianten-URLs im Feld `variants` des Haupt-Assets auf. `background_url` speichert stets die Haupt-URL. Die Variantendateien kommen mit ins Plugin-Paket.

```json
{
  "assets": [
    {
      "id": "harbor",
      "type": "file",
      "path": "harbor-square.webp",
      "mimeType": "image/webp",
      "backgroundVariants": {
        "square": "harbor",
        "landscape": "harbor-wide",
        "portrait": "harbor-tall"
      }
    },
    {"id": "harbor-wide", "type": "file", "path": "harbor-wide.webp", "mimeType": "image/webp"},
    {"id": "harbor-tall", "type": "file", "path": "harbor-tall.webp", "mimeType": "image/webp"}
  ]
}
```

<a id="topic-8"></a>

## Ressourcen untersuchen und umwandeln

- `api.Assets.describe(url)` liefert MIME-Typ, Herkunft, Namen und bekannte Größe einer freigegebenen Ressource.
- `await api.Text.encode(text, {encoding?})` liefert `Uint8Array`, `await api.Text.decode(bytes, {encoding?})` eine Zeichenfolge. Warte vor Zeichenfolgenmethoden wie `.trim()` auf das Promise. Unterstützt werden UTF-8, UTF-16LE und UTF-16BE mit bis zu 64 KiB pro Aufruf. Ungültige Zeichenfolgen führen zu einem Fehler. `await api.Text.read(url, {encoding?, offset?, length?})` liest Text seitenweise und bevorzugt vom Anhanghandler extrahierten Text. Beim Lesen von Dateien kann die Byte-Reihenfolgemarkierung die Codierung bestimmen.
- `api.FFmpeg.run(command)` · `api.FFprobe.run(command)` · `api.Curl.run(command)` — FFmpeg und ffprobe laufen direkt auf dem Host ohne Linux-Arbeitsbereich. Autorisierte Asset-URLs als Argumente verwenden und Ein- und Ausgaben angeben.
- `{args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?}` → `{exitCode, stderr?, assetUrl?, writtenAssets, bytes, output?, timedOut?}`
- `api.Pdf.metadata(url)` liefert Seitenzahl und weitere Dokumentinformationen. `api.Pdf.renderPage(url, {page?})` rendert eine einzelne Seite als PNG, beginnend mit Seitenzahl 1. `api.Pdf.createPage(imageUrl)` erzeugt aus einem Bild ein einseitiges PDF.

Über die Sprachgrenze überträgt der Host pro Aufruf höchstens 64 KiB Rohbytes. Der Ansichtsbereich eines TypedArray bleibt erhalten. Dynamische Ausgaben sind auf 128 MiB begrenzt, serialisiertes `options` auf 8 KiB, offene Streams auf 16 pro Aufruf und verschachtelte Assets auf acht Ebenen. Fünf Minuten nach dem Öffnen schließen Handles automatisch und geben ihren Platz frei, auch ohne Lesezugriff. Beim Aktualisieren oder Deinstallieren des besitzenden Plugins widerruft der Host alte, von der App geöffnete Handles.
<a id="topic-9"></a>

## HTTP, Dateiauswahl und Anhänge

| API | Berechtigung | Argumente und Ergebnis |
| --- | --- | --- |
| `api.Curl.run` | `http` | Nur ein deklarierter HTTP(S)-Ursprung pro Anfrage. Keine automatischen Weiterleitungen, Proxys oder lokalen Pfade. Zugangsdaten über Secrets verwenden. |
| `api.Picker.media` | `picker` | `{type?}` mit Typ `image`, `video` oder `both`. Android nutzt die Fotoauswahl des Systems. |
| `api.Picker.file` | `picker` | `{mimeTypes?}` unterstützt konkrete MIME-Typen und Platzhalter. Android nutzt die Dokumentauswahl des Systems, der interaktive Desktop eine Dateiauswahl. |
| `api.Attachments.open` | Dateifreigabe im aktuellen Aufruf | `{id}` → dieselbe Stream-Struktur wie `api.Assets.openRead`. Nur durch Nutzerauswahl oder Anhangereignis freigegebene Dateien können geöffnet werden. MIME-Metadaten des Streams stammen aus der Auswahl oder dem Anhangereignis. |

Die Auswahl liefert `{files:[{id,name,mime}]}`. Bei Abbruch durch den Nutzer ist `files` leer. Datei-IDs sind Host-Verweise und nur in einem dafür autorisierten Aufruf verwendbar.

Anhangtypen deklarieren `{id,name,mimeTypes,handler,thumbnail?}`. Der Handler bezieht die Datei aus `event.attachment` und liefert `{text}` für das Modell mit höchstens 64.000 Zeichen. Umgewandelte Anhänge erscheinen in der Modellanfrage als Text. Die Originaldatei bleibt im Gespräch gespeichert. `thumbnail` ist die private Asset-ID eines Bilds vom MIME-Typ PNG, JPEG oder WebP. Der Host bindet den Anhangverweis an eine dynamische Ressource, ruft sie bei Bedarf über die Asset-URL ab und zeigt sie gesondert an.

## Wissensbibliotheken

Signierte Plugins können öffentliche Libraries und Einträge deklarieren. `access.read` und `access.write` berechtigen Agent-Rollen; `"*"` bezeichnet alle Rollen, eine leere Liste verweigert alle. Ohne Leseliste ist Lesen erlaubt, ohne Schreibliste ist die Library schreibgeschützt. Zum Schreiben muss das Plugin für das aktuelle Preset aktiviert sein und das Asset `"writable": true` deklarieren. Berechtigte Einträge findest du mit `api.Storage.getLibrary("catalog")`.

Im öffentlichen Wissenskatalog aus `getLibrary("catalog")` verwendet der Store `entries` AssetURL-Objekte als Schlüssel. Jeder Datensatz enthält `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` und `writable`. Übergib das Objekt `assetUrl` des Eintrags direkt zum Lesen, Suchen oder zum autorisierten Bearbeiten. Das Feld `library` verweist auf das Index-Asset der zugehörigen Library.

`searchCache` behält den Room- oder Preset-Bereich der Suche und ist für Agents und Plugins schreibgeschützt. Öffne ihn mit `await api.Library.read(await api.Storage.getLibrary("searchCache"))`; `queries` enthält vollständige Ergebnissätze je Suchtext und `pages` vollständige Seitensätze je WebURL. Die `assetUrl` jedes Satzes verweist auf das zugehörige Recherche-Asset. Die alte Adresse `research` bleibt als schreibgeschützter Alias nutzbar. Der Host schreibt neue Suchergebnisse in Standard-Library-Transaktionen.

Sende Folgeanweisungen mit `api.Communications.sendMessage` und der Subagent-ID als `to`. Veröffentliche Chatnachrichten mit der aktuell erlaubten Funktion `chatSend`. Der optionale Parameter `attachments` von `chatSend` und `sendMessage` ist ein berechtigtes `AssetURL[]`, zum Beispiel `[assetUrl]`. Jeder Eintrag ist ein Objekt `{type:"asset",href:...}` und gewährt dem Empfänger Lesezugriff. Der Nachrichtentext `text` bleibt Text. Verwende darin `assetUrl.href` für einen Markdown-Link.

Bei der Migration alter Room-Archive werden Zeichenfolgen in `asset_urls` umgewandelt. Die öffentlichen Nachrichten-APIs verwenden AssetURL-Objekte für Anhänge.
