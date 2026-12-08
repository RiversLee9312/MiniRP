<a id="topic-1"></a>

# Actions, Assets und Plattform-I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · **Deutsch**
<!-- /doc-languages -->

Plugins stellen aufrufbare Einstiege über Action-URLs und Ressourcen über Asset-URLs bereit. Werkzeuge eines Skills können auf eine deklarierte Action-URL verweisen. Ruft ein Plugin die URL direkt auf, gelten die gewöhnlichen Action-Berechtigungen.

<a id="topic-2"></a>

## Actions

- Eine Hook-URL hat die Form `minirp://hooks/<packageName>/<id>`.
- Eine Ereignisquellen-URL hat die Form `minirp://hooks/<packageName>/<id>`. Nur das deklarierende Paket darf dort veröffentlichen.

MiniRP erzeugt `minirp://`-URLs. Adressen mit `minichat://` in älteren signierten Paketen funktionieren weiter. Actions erkennen dieselbe Ereignisquelle in beiden Schreibweisen. Die Identität eines Drittanbieterpakets ergibt sich weiterhin aus `packageName` und Zertifikat.
- Abonnenten und aufgerufene Plugins verwenden ihre eigenen Berechtigungen. Der Host setzt `event.sender` auf den Paketnamen des Aufrufers. `event.url` ist die Hook- oder Ereignisquellen-URL dieses Aufrufs. `event.name` ist entsprechend `actions.invoke` oder `actions.publish`.
- Binärressourcen werden als benannte URL-Verweise in `event.assets` übergeben. Beim Öffnen der URL wird der Zugriff anhand der Identität des Empfängers geprüft. Gewöhnliche JSON-Argumente eines Hooks folgen der jeweiligen Ereignisstruktur des Hosts.

| API | Argumente und Ergebnis |
| --- | --- |
| `actions.invoke({url, assets?})` | Löst einen deklarierten Hook im eigenen oder einem anderen Plugin aus. `{accepted:true}` bestätigt die Einreihung. Nicht verfügbare Ziele, ungültige URLs, fehlender Ressourcenzugriff oder eine volle Warteschlange führen zur Ablehnung. |
| `actions.publish({url, assets?})` | Veröffentlicht ein vom eigenen Plugin deklariertes Ereignis. `{accepted:true, subscribers}` enthält die Zahl der erfolgreich eingereihten Abonnenten. |
| `actions.publishOutput({text, name?, mime?})` | Veröffentlicht das Textergebnis der Action eines Skill-Werkzeugs. Bei bis zu 8.192 Unicode-Codepunkten wird `{output}` zurückgegeben, sonst `{asset_url, size, instruction}`. Standarddateiname ist `tool-output.txt`, Typ `text/plain`. |
| Parameter `assets` | Form: `{report:"minirp://assets/com.example.notes/report"}`. Höchstens 16 benannte URLs pro Aufruf. |
| Plattform-Actions | Integrierte Einstellungen können `minirp://hooks/minirp.app/language`, `providers`, `models` und `plugins` öffnen. Das Routing übernimmt der Client. |

Actions werden asynchron zugestellt. Vereinbare für eine Antwort im Protokoll einen zweiten Hook oder eine Ereignisquelle. Veröffentliche zuerst das Daten-Asset und übergib seine URL dem Empfänger. Verschachtelte Weiterleitungen sind auf acht Ebenen begrenzt.

<a id="topic-3"></a>

### Lange Werkzeugausgaben

Übergib Webseiteninhalte, Befehlsprotokolle und erzeugte Berichte an `api.actions.publishOutput`. Der Rückgabewert lässt sich etwa mit Exitcode, Titel oder Quell-URL kombinieren. Das temporäre Asset enthält den vollständigen UTF-8-Inhalt bis 128 MiB, ist nur in der aktuellen Agentensitzung lesbar und wird nach sieben Tagen vom Host freigegeben. Agenten können es mit `assets` durchsuchen oder eine Antwort mit Downloadlink senden. Bereits geteilte Links behalten die veröffentlichte Dateiversion.

```js
return {
  source: page.url,
  ...await api.actions.publishOutput({
    text: page.markdown,
    name: "webpage.md",
    mime: "text/markdown",
  }),
};
```

Ein Hintergrundvorgang kann zunächst eine freigegebene Ausgabe-Asset-URL und ein `db_key` zurückgeben. Stelle den Status mit `running`, `failed` und `success` dar und aktualisiere ihn nach dem Schreiben der Ausgabe. Der Agent kann den Schlüssel mit `db_watch` abonnieren und mit `db_read` den aktuellen Zustand lesen. Eigene Fortschrittsangaben deklariert das Plugin als Eintrag unter `stateEntries` des Skills. Damit erhält der Agent eine beobachtbare Projektion in der Sitzungs-DB.

<a id="topic-4"></a>

## Assets

Eine Asset-URL hat die Form `minirp://assets/<packageName>/<id>`. Jeder Manifest-Eintrag enthält `id`, `type`, `mimeType` und optional `accessibility`.

- Für `type: "file"` gib `path` innerhalb der ZIP-Datei an. Der Host liest den signaturgeprüften Eintrag. Die URL wird nicht als Dateipfad interpretiert. Zulässig sind ASCII-Buchstaben, Ziffern, Punkt, Bindestrich, Unterstrich und das Verzeichnistrennzeichen `/`. Kein Segment darf leer sein.
- Gib für `type: "dynamic"` eine Actions-`handler`-URL dieses Pakets an. Der Handler erhält `asset.requested` mit `url`, `request` (Leseargumente), `sender` (aufrufender Paketname oder `null` des Hosts) sowie `attachment` bei Anhangvorschauen. Gib `Uint8Array`, `ReadableStream<Uint8Array>` oder ein entsprechendes Promise zurück.
- `private` ist Standard und erlaubt nur dem besitzenden Plugin und dem Host Zugriff. `protected` erlaubt außerdem Pakete mit demselben X.509-Zertifikat. `public` ist für andere Plugins lesbar. Übereinstimmende Paketnamen, Zertifikatsinhaber oder öffentliche Schlüssel ersetzen keinen übereinstimmenden Zertifikatsfingerabdruck.

<a id="topic-5"></a>

### Asset-Änderungen beobachten

Setze `listenable: true` in der Asset-Deklaration und verweise mit `changeEvent` auf eine unter `actions.events` desselben Pakets deklarierte Event-URL. Jedes Asset hat eine eigene Änderungsereignisquelle. Abonnenten binden diese Event-URL in `actions.subscriptions` an ihre eigene deklarierte Hook-URL. Der Eigentümer kann sie ebenso abonnieren.

```json
{
  "actions": {
    "events": ["notes-changed"],
    "handlers": { "refresh": "refresh" },
    "subscriptions": {
      "minirp://hooks/com.example.notes/notes-changed": "minirp://hooks/com.example.notes/refresh"
    }
  },
  "assets": [{
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": "minirp://hooks/com.example.notes/notes-changed"
  }]
}
```

Nach dem Speichern einer neuen Version eines schreibbaren Assets stellt der Host `asset.changed` zu. Eigentümer dynamischer Assets können nach einer Datenänderung `await api.assets.notifyChanged(api.assets.url("summary"))` aufrufen. Eine manuelle Benachrichtigung ist nur für deklarierte dynamische Assets möglich. Der Host erzeugt die Ereignisse dieser Quelle.

Der Hook erhält `url`, `source`, `sender`, `assets.asset` und `reason`. Beim Schreiben ist der Grund `write` und `size` des neuen Inhalts wird mitgeliefert. Dynamische Benachrichtigungen haben den Grund `invalidate`. Das Ereignis enthält die Ressourcen-URL. Beim Lesen erhält man den aktuellen Inhalt der betreffenden Vorlage. Die Zustellung nutzt Vorlage und Sprache zum Änderungszeitpunkt und erreicht nur Abonnenten mit Leserecht für das Asset in dieser Vorlage. Bei voller Ereigniswarteschlange wird der jeweilige Abonnent übersprungen. `notifyChanged` liefert die Anzahl erfolgreich eingereihter Zustellungen.

<a id="topic-6"></a>

### Dynamischen Text veröffentlichen und lesen

Ersetze `com.example.notes` im Beispiel durch `packageName` aus dem Manifest. Deklariere in `actions.handlers` den Eintrag `"summary": "summary"` und füge diese `assets`-Deklaration hinzu.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/com.example.notes/summary"}
```

Registriere den Handler im Einstiegspunkt. Der Host übergibt `api` als zweites Argument des Handlers. Hilfsmodule können `api` als Parameter entgegennehmen.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.text.encode("Ready");
    },
};
```

Nach der Veröffentlichung aktiviert der zuständige PluginAgent `assets`, öffnet mit `grep` die Ressource `minirp://assets/com.example.notes/summary` und prüft auf `Ready`. Beim Lesen wird der installierte Ressourcenhandler in der aktuellen Vorlage ausgeführt. Der Projekt-Selbsttest stellt nur die installierten öffentlichen Ressourcen des eigenen Projekts bereit.

| API | Argumente und Ergebnis |
| --- | --- |
| `assets.url(id)` | Erzeugt synchron eine URL für eine Ressource dieses Pakets. Ungültige ID-Syntax löst einen Fehler aus. |
| `assets.open(url, options?)` | Liefert `{mimeType, length, body}`. Eine unbekannte Länge wird als `null` angegeben. `body` ist ein lesbarer WHATWG-Bytestrom mit Standard-Reader, BYOB-Reader, asynchroner Iteration und Abbruch. Der Aufrufer muss ihn konsumieren, freigeben oder abbrechen. |
| `assets.read(url, options?)` | Liefert `{mimeType, bytes:Uint8Array}`. Für kleine Ressourcen mit bis zu 8 MiB geeignet. Für größere Ressourcen verwende `open`. |

Agenten können eine freigegebene Asset-URL einem Skill-Werkzeug übergeben. In diesem Aufruf öffnen `assets.open` und `assets.read` die übergebenen Ressourcen, etwa Arbeitsbereichsanhänge und Ressourcen anderer Werkzeuge. Beim Öffnen prüft der Host die ursprüngliche Freigabe erneut. Siehe [Skills](skills-settings.md) zur Übergabe zwischen Agentenwerkzeugen.

Agenten können freigegebene Assets in Markdown-Antworten verlinken. Beim Anklicken öffnet sich der Speicherdialog des Systems. `Link` und `@OpenUrl` von OpenUI unterstützen dieselben Downloads. `Image` lädt Rasterbilder wie PNG, JPEG, GIF, WebP oder AVIF. Der Lesezugriff ist auf die zugehörige Antwort oder Karte beschränkt. In der Sitzung erstellte Dateien und geteilte Dateiversionen werden mit dem Room oder Spielstand exportiert.

`search` und `search-full` liefern private Asset-URLs für abgerufene Seiten und Sucheinträge. Seiteninhalte sind Markdown, Einträge JSON. Beides lässt sich mit `assets` ansehen und bearbeiten. Werkzeugergebnisse autorisieren die aktuelle Sitzung. Verzweigungen ermitteln die passende Version aus ihrem Snapshot. Vorläufige Kandidaten sind nur in der Rechercherunde verfügbar. Zwischengespeicherte Ressourcen werden mit Room oder Vorlagenspielstand exportiert. Der Host speichert Inhalte nach Hash und prüft sie beim Import.

<a id="topic-7"></a>

## Chat-Hintergründe für Vorlagen

Deklariere ein Bild, GIF oder kurzes Video als Asset in einem signierten Plugin der Vorlage. Das Manifest-Feld `presetId` muss mit der UUID der Vorlage übereinstimmen. Der Plugin-Scope muss sie einschließen. PresetAgent findet die Ressource in `preset-editing` über `list_chat_backgrounds` und richtet den Hintergrund mit `configure_chat_appearance` ein. Gängige Formate sind PNG, JPEG, WebP, GIF, MP4 und WebM. Videos laufen stumm in Schleife.

Die Vorlage speichert die Einstellungen in `appearance`. `background_url` ist die deklarierte Asset-URL. `background_blur` ist standardmäßig aktiviert. Mit `theme_color` und einem Wert `#RRGGBB` lässt sich die aus dem Hintergrund gewonnene Themenfarbe überschreiben. Bei Animationen und Videos wird ein Vorschaubild ausgewertet, damit die Farbe beim Abspielen stabil bleibt. Eine leere Zeichenfolge für `background_url` oder `theme_color` löscht die jeweilige Einstellung. Hintergrundunschärfe ist ab Android 12 verfügbar. Im Chat wird die Helligkeit an den Hell- oder Dunkelmodus angepasst. Die Ressource wird mit dem zugehörigen Plugin exportiert.

Ergänze beim Haupt-Asset `backgroundVariants` und verweise mit `square`, `landscape` und `portrait` auf Asset-IDs desselben Plugins. Die drei Seitenverhältnisse sind optional. Die App wählt anhand der verfügbaren Fläche. Bei ähnlicher Breite und Höhe bevorzugt sie die quadratische Variante. Fehlt eine passende Variante, verwendet sie das Haupt-Asset. `list_chat_backgrounds` führt die Varianten-URLs im Feld `variants` des Haupt-Assets auf. `background_url` speichert stets die Haupt-URL. Die Variantendateien kommen mit ins Plugin-Paket.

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

- `api.assets.describe(url)` liefert MIME-Typ, Herkunft, Namen und bekannte Größe einer freigegebenen Ressource.
- `await api.text.encode(text, {encoding?})` liefert `Uint8Array`, `await api.text.decode(bytes, {encoding?})` eine Zeichenfolge. Warte vor Zeichenfolgenmethoden wie `.trim()` auf das Promise. Unterstützt werden UTF-8, UTF-16LE und UTF-16BE mit bis zu 64 KiB pro Aufruf. Ungültige Zeichenfolgen führen zu einem Fehler. `await api.text.read(url, {encoding?, offset?, length?})` liest Text seitenweise und bevorzugt vom Anhanghandler extrahierten Text. Beim Lesen von Dateien kann die Byte-Reihenfolgemarkierung die Codierung bestimmen.
- `api.image.metadata(url)` liefert Abmessungen und verfügbare Formatinformationen. `api.image.decode(url)` gibt `AssetBody` sowie `width`, `height` und `pixel_format:"rgba8"` zurück. Der Stream enthält RGBA-Bytes in Zeilenreihenfolge. `api.image.encode(url, {format?, quality?})` codiert das Quellbild als PNG, JPEG oder WebP. Beim Decodieren und Neucodieren ist die längste Kante auf 2048 Pixel begrenzt.
- `api.media.videoMetadata(url)` liefert Videoeigenschaften. `api.media.decodeFrame(url, {start_ms?})` erzeugt PNG. `api.media.decodeAudio(url, {start_ms?, duration_ms?})` liest einen Abschnitt einer Audio- oder Videotonspur als PCM WAV. `api.media.encodeAudio` exportiert denselben Ausschnitt ebenfalls als PCM WAV. `api.media.encodeVideo` erzeugt mit denselben Zeitparametern eine H.264/AAC-MP4-Datei. Standardlänge sind 10 Sekunden, höchstens 30.
- `api.pdf.metadata(url)` liefert Seitenzahl und weitere Dokumentinformationen. `api.pdf.renderPage(url, {page?})` rendert eine einzelne Seite als PNG, beginnend mit Seitenzahl 1. `api.pdf.createPage(imageUrl)` erzeugt aus einem Bild ein einseitiges PDF.

Das Ergebnis ist ein im aktuellen Aufruf konsumierbares `AssetBody`. Ein dynamischer Asset-Handler kann `body` zurückgeben. Das Skill-Werkzeug liefert dann die entsprechende URL als `returnType: "asset-url"`. Android verwendet System-APIs für Bild, Audio und PDF sowie Media3 Transformer zur MP4-Transcodierung. Auf dem Desktop kommen FFmpeg, Poppler und zur PDF-Erstellung `img2pdf` aus PATH zum Einsatz. Es gelten weiterhin die Grenzen für Asset-Zugriff, Dateigröße, Zeit und Plugin-Aufrufe.

`image.preview`, `media.decodeFrame` und `pdf.renderPage` akzeptieren optional `viewport` und liefern Quell- und tatsächliche Ausgabeabmessungen. Android decodiert Bildbereiche und rendert PDF-Ausschnitte. Auf dem Desktop übernimmt FFmpeg den Zuschnitt und Poppler das Rendering. [Android-Bereichsdecodierung](https://developer.android.com/reference/android/graphics/BitmapRegionDecoder) · [PDF-Ausschnitte unter Android](https://developer.android.com/reference/android/graphics/pdf/PdfRenderer.Page) · [FFmpeg-Crop-Filter](https://ffmpeg.org/ffmpeg-filters.html#crop)

Über die Sprachgrenze überträgt der Host pro Aufruf höchstens 64 KiB Rohbytes. Der Ansichtsbereich eines TypedArray bleibt erhalten. Dynamische Ausgaben sind auf 128 MiB begrenzt, serialisiertes `options` auf 8 KiB, offene Streams auf 16 pro Aufruf und verschachtelte Assets auf acht Ebenen. Fünf Minuten nach dem Öffnen schließen Handles automatisch und geben ihren Platz frei, auch ohne Lesezugriff. Beim Aktualisieren oder Deinstallieren des besitzenden Plugins widerruft der Host alte, von der App geöffnete Handles.
<a id="topic-9"></a>

## HTTP, Dateiauswahl und Anhänge

| API | Berechtigung | Argumente und Ergebnis |
| --- | --- | --- |
| `http.request` | `http` | `{url,method?,headers?,body?,timeout_ms?}` → `{status,headers,body}`. Erlaubt sind GET, HEAD, POST, PUT, PATCH und DELETE, standardmäßig GET. Anfragetexte sind auf 256 Ki Zeichen begrenzt, UTF-8-Antworten auf 1 MiB. Zeitlimit 1–30 Sekunden, Standard 15. 3xx-Antworten werden regulär zurückgegeben. |
| `picker.media` | `picker` | `{type?}` mit Typ `image`, `video` oder `both`. Android nutzt die Fotoauswahl des Systems. |
| `picker.file` | `picker` | `{mimeTypes?}` unterstützt konkrete MIME-Typen und Platzhalter. Android nutzt die Dokumentauswahl des Systems, der interaktive Desktop eine Dateiauswahl. |
| `attachments.open` | Dateifreigabe im aktuellen Aufruf | `{id}` → dieselbe Stream-Struktur wie `assets.open`. Nur durch Nutzerauswahl oder Anhangereignis freigegebene Dateien können geöffnet werden. MIME-Metadaten des Streams stammen aus der Auswahl oder dem Anhangereignis. |

Die Auswahl liefert `{files:[{id,name,mime}]}`. Bei Abbruch durch den Nutzer ist `files` leer. Im stdio-Modus der CLI gibt es keine interaktive Auswahl. Datei-IDs sind Host-Verweise und nur in einem dafür autorisierten Aufruf verwendbar.

Anhangtypen deklarieren `{id,name,mimeTypes,handler,thumbnail?}`. Der Handler bezieht die Datei aus `event.attachment` und liefert `{text}` für das Modell mit höchstens 64.000 Zeichen. Umgewandelte Anhänge erscheinen in der Modellanfrage als Text. Die Originaldatei bleibt im Gespräch gespeichert. `thumbnail` ist die private Asset-ID eines Bilds vom MIME-Typ PNG, JPEG oder WebP. Der Host bindet den Anhangverweis an eine dynamische Ressource, ruft sie bei Bedarf über die Asset-URL ab und zeigt sie gesondert an.

## Wissensbibliotheken

Signierte Plugins deklarieren Bibliotheken in `libraries`. `asset` und `entries` verweisen auf öffentliche Assets. `access.read` und `access.write` bestimmen die Agent-Rollen. `"*"` erlaubt alle Rollen, eine leere Liste gewährt keinen Zugriff. Fehlt die Leseliste, dürfen alle lesen. Fehlt die Schreibliste, bleibt die Bibliothek schreibgeschützt. Zum Bearbeiten sind auch Lesezugriff, ein im Preset aktives Plugin und `"writable": true` am Asset erforderlich. `search_library` zeigt an, was bearbeitet werden kann. Verwende `read_library_entry` zum Lesen und `write_library_entry` zum Ändern. Lange Texte lassen sich mit `grep` in `assets` lesen. `cache_library_research` speichert Webseiten und Suchergebnisse im bisherigen Bereich. Weltfakten bleiben beim Room oder Zweig. EnvAgent kann diese Fakten und das Preset-Wissen bearbeiten.

Mit `send_message` gehen weitere Anweisungen an die Agenten-ID in `to`. `chat_send` veröffentlicht Nachrichten im Chat. Beide Werkzeuge akzeptieren autorisierte Asset-URLs in `attachments` und erteilen Leserechte.
