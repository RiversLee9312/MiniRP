<a id="topic-1"></a>

# Actions, Assets et entrées-sorties de la plateforme

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · **Français** · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

Une extension expose ses points d’appel par des Action URL et ses ressources par des Asset URL. Les outils qu’une Skill fournit au modèle peuvent référencer une Action URL déclarée. Un appel direct de cette URL par une extension suit l’autorisation ordinaire des Actions.

<a id="topic-2"></a>

## Actions

- URL d’un Hook : `minirp://hooks/<packageName>/<id>`.
- URL d’une source d’événements : `minirp://hooks/<packageName>/<id>`. Seul le paquet qui la déclare peut y publier.

MiniRP génère des URL `minirp://`. Les adresses `minichat://` des anciens paquets signés restent utilisables ; les Actions reconnaissent une même source sous les deux formes. L’identité d’un paquet tiers reste son `packageName` et son certificat.
- L’abonné et le destinataire disposent chacun de leurs propres permissions. L’hôte renseigne `event.sender` avec le nom du paquet appelant. `event.url` contient l’URL du Hook ou de la source appelée ; `event.name` vaut respectivement `actions.invoke` ou `actions.publish`.
- Les ressources binaires sont transmises par des références URL nommées dans `event.assets`. À l’ouverture, les droits sont vérifiés selon l’identité du destinataire. Pour les arguments JSON ordinaires des Hooks, utilisez la structure d’événement de l’hôte concerné.

| API | Paramètres et résultat |
| --- | --- |
| `actions.invoke({url, assets?})` | Déclenche un Hook déclaré par cette extension ou une autre. Renvoie `{accepted:true}` après mise en file. Rejet si la cible est indisponible, l’URL invalide, l’accès aux ressources insuffisant ou la file pleine. |
| `actions.publish({url, assets?})` | Publie un événement déclaré par le paquet appelant. Renvoie `{accepted:true, subscribers}` ; le nombre indique combien d’abonnés ont été ajoutés à la file. |
| `actions.publishOutput({text, name?, mime?})` | Publie un résultat texte dans l’Action d’un outil de Skill. Jusqu’à 8192 points de code Unicode, renvoie `{output}` ; au-delà, `{asset_url, size, instruction}`. Le nom de fichier par défaut est `tool-output.txt` et le type est `text/plain`. |
| Paramètre `assets` | Forme `{report:"minirp://assets/com.example.notes/report"}` ; au maximum 16 URL nommées par appel. |
| Action de plateforme | Les réglages intégrés peuvent ouvrir `minirp://hooks/minirp.app/language`, `providers`, `models` et `plugins` ; le client assure le routage. |

La livraison des Actions est asynchrone. Si une réponse est nécessaire, prévoyez dans le protocole un second Hook ou une source d’événements. Publiez d’abord l’Asset de données, puis transmettez son URL. Les transferts imbriqués sont limités à 8 niveaux.

<a id="topic-3"></a>

### Sorties d’outil volumineuses

Passez les pages Web, journaux de commande et rapports générés à `api.actions.publishOutput`. Le résultat peut être accompagné du code de sortie, du titre ou de l’URL source. L’Asset temporaire conserve le texte UTF-8 intégral jusqu’à 128 MiB. Seule la session courante peut le lire ; l’hôte le supprime après sept jours. L’agent peut chercher dans le contenu avec `assets` ou fournir un lien de téléchargement dans sa réponse. Un lien déjà communiqué conserve la version publiée du fichier.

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

Une opération en arrière-plan peut d’abord renvoyer l’Asset URL de sortie autorisée et un `db_key`. Exprimez son état via `running`, `failed` et `success`, et mettez-le à jour après avoir écrit la sortie. L’agent peut suivre cette clé avec `db_watch` et lire l’état courant avec `db_read`. Pour exposer sa progression à l’agent, l’extension déclare un élément de progression dans `stateEntries` de la Skill ; elle obtient ainsi une projection observable dans la base de session.

<a id="topic-4"></a>

## Assets

L’Asset URL a la forme `minirp://assets/<packageName>/<id>`. Chaque entrée du manifeste précise `id`, `type`, `mimeType` et, facultativement, `accessibility`.

- Pour `type: "file"`, indiquez `path` dans le ZIP. L’hôte lit l’entrée dont la signature a été vérifiée. L’URL ne sert pas de chemin de fichier. Les chemins n’acceptent que lettres ASCII, chiffres, points, tirets, traits de soulignement et séparateurs `/` ; aucun segment vide.
- Pour `type: "dynamic"`, indiquez l’URL `handler` d’Actions de ce paquet. Le gestionnaire reçoit `asset.requested`, avec `url`, `request` (arguments de lecture), `sender` (nom du paquet appelant ou `null` de l’hôte) et `attachment` pour les aperçus de pièces jointes. Il renvoie `Uint8Array`, `ReadableStream<Uint8Array>` ou la Promise correspondante.
- `private` est la valeur par défaut : seuls l’extension propriétaire et l’hôte ont accès. `protected` donne également accès aux paquets signés avec le même certificat X.509. `public` autorise la lecture par d’autres extensions. Un même nom de paquet, sujet de certificat ou clé publique ne remplace pas la correspondance d’empreinte du certificat.

<a id="topic-5"></a>

### Suivre les modifications d’un Asset

Dans la déclaration de l’Asset, définissez `listenable: true` et faites pointer `changeEvent` vers une Event URL déclarée dans `actions.events` de ce paquet. Chaque Asset a sa propre source de changements. L’abonné associe cette Event URL à sa propre Hook URL dans `actions.subscriptions`. Le propriétaire peut s’abonner de la même façon.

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

Après validation d’une nouvelle version d’un Asset accessible en écriture, l’hôte livre `asset.changed`. Le propriétaire d’un Asset dynamique peut appeler `await api.assets.notifyChanged(api.assets.url("summary"))` après une mise à jour. Seuls les Assets dynamiques déclarés autorisent une notification manuelle. L’hôte génère les événements de cette source.

Le Hook reçoit `url`, `source`, `sender`, `assets.asset` et `reason`. Une écriture a pour motif `write` et fournit le `size` du nouveau contenu. Une notification dynamique a pour motif `invalidate`. L’événement indique l’URL ; une lecture obtient le contenu actuel du scénario concerné. L’hôte conserve pour la livraison le scénario et la langue au moment du changement. Seuls les abonnés autorisés à y lire l’Asset reçoivent l’événement. La file est bornée : un abonné dont la file est pleine est ignoré. `notifyChanged` renvoie le nombre d’abonnés mis en file.

<a id="topic-6"></a>

### Publier et lire un texte dynamique

Remplacez `com.example.notes` dans l’exemple par le `packageName` du manifeste. Dans `actions.handlers`, déclarez `"summary": "summary"` puis ajoutez la déclaration `assets` suivante.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/com.example.notes/summary"}
```

Enregistrez le gestionnaire dans le point d’entrée. L’hôte lui passe `api` en deuxième argument. Les modules auxiliaires peuvent recevoir `api` en paramètre.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.text.encode("Ready");
    },
};
```

Après publication, le PluginAgent du projet active `assets`, utilise `grep` pour ouvrir `minirp://assets/com.example.notes/summary` et recherche `Ready`. La lecture exécute le gestionnaire installé dans le scénario courant. Le point d’autovérification n’expose que les ressources publiques installées de ce projet.

| API | Paramètres et résultat |
| --- | --- |
| `assets.url(id)` | Génère de manière synchrone l’URL d’une ressource de ce paquet. Lève une erreur si la syntaxe de l’identifiant est invalide. |
| `assets.open(url, options?)` | Renvoie `{mimeType, length, body}`. Une longueur inconnue vaut `null`. `body` est un flux d’octets lisible WHATWG, compatible avec les lecteurs par défaut et BYOB, l’itération asynchrone et l’annulation. L’appelant doit le consommer, le libérer ou l’annuler. |
| `assets.read(url, options?)` | Renvoie `{mimeType, bytes:Uint8Array}`. Pour les petites ressources, lecture limitée à 8 MiB. Pour les plus grandes, utilisez `open`. |

Un agent peut passer des Asset URL autorisées à un outil de Skill. Dans cet appel, `assets.open` et `assets.read` peuvent ouvrir les ressources passées en argument, y compris les pièces jointes de l’espace de travail et les ressources d’autres outils. L’hôte revérifie l’autorisation originale à l’ouverture. Voir la [documentation des compétences](skills-settings.md).

L’agent peut lier un Asset autorisé dans une réponse Markdown ; le clic ouvre la boîte de sauvegarde système. `Link` et `@OpenUrl` dans OpenUI prennent en charge ce téléchargement ; `Image` peut charger des images PNG, JPEG, GIF, WebP, AVIF et autres formats matriciels. La lecture est limitée à la réponse ou à la carte associée. Les fichiers créés en session et les versions partagées sont exportés avec le Room ou la sauvegarde.

`search` et `search-full` fournissent des Asset URL privées pour les pages récupérées et les résultats de recherche. Les pages sont en Markdown et les entrées en JSON ; `assets` permet de les consulter et de les modifier. La session obtient l’autorisation via les résultats d’outils ; les branches retrouvent la version de leur instantané. Les candidats provisoires ne sont disponibles que pour le tour de recherche ; les ressources mises en cache sont exportées avec le Room ou la sauvegarde du scénario. L’hôte stocke les corps par hachage de contenu et les vérifie à l’importation.

<a id="topic-7"></a>

## Arrière-plan de conversation du scénario

Déclarez une image, un GIF ou une courte vidéo comme Asset dans l’extension signée du scénario. Le `presetId` du manifeste doit correspondre à l’UUID du scénario et sa portée doit le couvrir. L’agent du scénario utilise `preset-editing` et son `list_chat_backgrounds` pour trouver la ressource, puis `configure_chat_appearance` pour définir le fond. Formats courants : PNG, JPEG, WebP, GIF, MP4 et WebM. Les vidéos bouclent sans son.

Le scénario stocke ces réglages dans `appearance`. `background_url` est l’Asset URL déclarée ; `background_blur` est activé par défaut. `theme_color` accepte `#RRGGBB` pour remplacer la couleur de thème extraite du fond. Pour les animations et vidéos, la couleur vient de l’image d’aperçu et reste stable pendant la lecture. Une chaîne vide pour `background_url` ou `theme_color` efface le réglage correspondant. Le flou d’arrière-plan exige Android 12 ou ultérieur. Le chat ajuste aussi la luminosité au thème clair ou sombre. La ressource est exportée avec son extension.

Ajoutez `backgroundVariants` à l’Asset principal et utilisez `square`, `landscape` et `portrait` pour référencer les identifiants d’autres Assets de la même extension. Chacun des trois formats est facultatif. L’application choisit selon la zone d’affichage et privilégie le carré lorsque largeur et hauteur sont proches. En l’absence de variante adaptée, elle utilise l’Asset principal. `list_chat_backgrounds` liste les URL des variantes dans le champ `variants` de l’Asset principal. `background_url` conserve toujours l’URL principale et les variantes référencées sont incluses dans le paquet.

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

## Consulter et convertir des ressources

- `api.assets.describe(url)` renvoie le type MIME, la provenance, le nom et la taille connue d’une ressource autorisée.
- `await api.text.encode(text, {encoding?})` renvoie `Uint8Array` et `await api.text.decode(bytes, {encoding?})` renvoie une chaîne. Attendez la résolution de la Promise avant d’utiliser une méthode de chaîne comme `.trim()`. UTF-8, UTF-16LE et UTF-16BE sont pris en charge ; limite de 64 KiB par lecture, erreur en cas de séquence invalide. `await api.text.read(url, {encoding?, offset?, length?})` lit le texte par pages en privilégiant celui extrait par le gestionnaire de pièces jointes. Pour les fichiers, l’encodage peut être choisi selon la marque d’ordre des octets.
- `api.image.metadata(url)` interroge les dimensions et les informations de format disponibles. `api.image.decode(url)` renvoie `AssetBody` ainsi que `width`, `height` et `pixel_format:"rgba8"`. Le flux contient des octets RGBA ligne par ligne. `api.image.encode(url, {format?, quality?})` encode l’image en PNG, JPEG ou WebP. Le décodage et le réencodage limitent le côté le plus long à 2048 pixels.
- `api.media.videoMetadata(url)` interroge les propriétés vidéo. `api.media.decodeFrame(url, {start_ms?})` produit du PNG. `api.media.decodeAudio(url, {start_ms?, duration_ms?})` extrait un segment audio d’une piste audio ou vidéo en PCM WAV. `api.media.encodeAudio` peut également exporter ce segment en PCM WAV. `api.media.encodeVideo` produit un MP4 H.264/AAC avec les mêmes paramètres temporels. Chaque segment dure 10 secondes par défaut, 30 au maximum.
- `api.pdf.metadata(url)` fournit les informations du document, dont le nombre de pages. `api.pdf.renderPage(url, {page?})` rend une page en PNG ; la numérotation commence à 1. `api.pdf.createPage(imageUrl)` crée un PDF d’une page à partir d’une image.

Le résultat de conversion est un `AssetBody` consommable dans l’appel en cours. Un gestionnaire d’Asset dynamique peut renvoyer `body`, puis l’outil de Skill renvoyer l’URL correspondante via `returnType: "asset-url"`. Android utilise les API système pour images, audio et PDF et Media3 Transformer pour le MP4. Le bureau utilise FFmpeg et Poppler dans le PATH et `img2pdf` pour créer les PDF. Les conversions restent soumises aux limites d’accès aux Assets, de taille, de durée et d’appels d’extension.

`image.preview`, `media.decodeFrame` et `pdf.renderPage` acceptent le paramètre facultatif `viewport` et renvoient les dimensions de la source et du résultat effectif. Android décode par région et rend des portions de PDF. Sur ordinateur, FFmpeg recadre et Poppler effectue le rendu. [Décodage régional Android](https://developer.android.com/reference/android/graphics/BitmapRegionDecoder) · [Rendu partiel de PDF Android](https://developer.android.com/reference/android/graphics/pdf/PdfRenderer.Page) · [Filtre crop de FFmpeg](https://ffmpeg.org/ffmpeg-filters.html#crop)

L’hôte transfère jusqu’à 64 KiB d’octets bruts à chaque passage entre langages, en respectant les bornes de la vue TypedArray. La génération dynamique est limitée à 128 MiB ; la taille sérialisée de `options` à 8 KiB ; chaque appel à 16 flux ouverts ; l’imbrication d’Assets à 8 niveaux. Les handles se ferment automatiquement après 5 minutes et libèrent leur place, même sans lecture. À la mise à jour ou à la désinstallation de l’extension propriétaire, l’hôte révoque les anciens handles ouverts par l’application.
<a id="topic-9"></a>

## HTTP, sélecteurs et pièces jointes

| API | Permission | Paramètres et résultat |
| --- | --- | --- |
| `http.request` | `http` | `{url,method?,headers?,body?,timeout_ms?}` → `{status,headers,body}`. Méthodes admises : GET, HEAD, POST, PUT, PATCH et DELETE ; GET par défaut. Corps de requête limité à 256 Ki caractères, réponse UTF-8 à 1 MiB. Délai de 1 à 30 secondes, 15 par défaut. Les réponses 3xx sont renvoyées normalement. |
| `picker.media` | `picker` | `{type?}`, de type `image`, `video` ou `both`. Android utilise le sélecteur de photos système. |
| `picker.file` | `picker` | `{mimeTypes?}`, avec type MIME précis ou générique. Android utilise le sélecteur de documents système et le bureau interactif, le sélecteur de fichiers. |
| `attachments.open` | Autorisation de fichier de l’appel courant | `{id}` → même structure de flux que `assets.open`. Seuls peuvent s’ouvrir les fichiers autorisés par le choix utilisateur ou par l’événement d’attachement. Le type MIME du flux provient du sélecteur ou de l’événement. |

Le sélecteur renvoie `{files:[{id,name,mime}]}`. Si l’utilisateur annule, `files` est vide. Le mode CLI stdio ne propose pas de sélecteur interactif. Un identifiant de fichier est une référence de l’hôte, ouvrable uniquement dans un appel disposant de l’autorisation correspondante.

Un type de pièce jointe déclare `{id,name,mimeTypes,handler,thumbnail?}`. Le gestionnaire obtient le fichier depuis `event.attachment` et renvoie `{text}` au modèle, jusqu’à 64 000 caractères. Une pièce convertie est représentée par du texte dans la requête au modèle ; l’original est conservé avec la conversation. `thumbnail` est l’identifiant d’un Asset image privé au format MIME PNG, JPEG ou WebP. L’hôte associe la référence de pièce jointe à la ressource dynamique ; l’interface la charge par Asset URL à la demande et l’affiche séparément.

## Bibliothèques de connaissances

Les plugins signés déclarent leurs bibliothèques dans `libraries`. `asset` et `entries` désignent des Assets publics. Les rôles Agent autorisés figurent dans `access.read` et `access.write`. `"*"` couvre tous les rôles et un tableau vide ne donne aucun accès. Sans déclaration de lecture, tous les rôles peuvent lire. Sans déclaration d’écriture, la bibliothèque est en lecture seule. La modification exige aussi la lecture, un plugin actif dans le périmètre et `"writable": true` sur l’Asset. `search_library` indique les entrées modifiables. Utilisez `read_library_entry` pour lire et `write_library_entry` pour modifier. Pour un texte long, utilisez `grep` dans `assets`. `cache_library_research` conserve les pages et recherches dans leur périmètre. Les faits du monde appartiennent au Room ou à la branche. EnvAgent peut modifier ces faits et les connaissances du preset.

Envoyez les instructions avec `send_message` en indiquant l’identifiant dans `to`. Publiez dans la conversation avec `chat_send`. Ces deux outils acceptent dans `attachments` une liste d’URL d’Assets autorisés et accordent un accès en lecture.
