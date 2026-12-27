<a id="topic-1"></a>

# Actions, Assets et entrées-sorties de la plateforme

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · **Français** · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Actions & Hooks

Les champs publics utilisent camelCase. Utilisez `nextOffset` de `api.Text.read` comme position de départ de la lecture suivante jusqu’à obtenir `null`. `api.Pdf.renderPage` renvoie les dimensions d’origine dans `sourceWidth` et `sourceHeight`. `api.Actions.publishOutput` renvoie le texte intégral dans `output` pour toute entrée sans le convertir en Asset selon sa taille ; seule la projection de `exec` vers le modèle stocke les résultats surdimensionnés en Asset. En Code Mode, `api.Skills.inspect` renvoie `displayName`.

Chaque service TypeScript est exposé par un Skill documenté, même si seuls des plugins y ont accès. Le Stub regroupe des méthodes qui renvoient une Promise et des Hooks en lecture seule qui émettent des événements. Les gestionnaires locaux restent privés. L’hôte vérifie les droits à chaque appel et à chaque livraison.

Seul le propriétaire publie les événements. Les abonnés associent leur URL à un gestionnaire local dans `actions.subscriptions`. Une notification peut contenir jusqu’à 16 URL d’Assets nommées. La Promise de la méthode transmet les résultats et les erreurs.

Liez le Stub avec l’ActionURL du service, puis lisez le Hook dans un champ en lecture seule de ce Stub. L’URL du Hook désigne la cible de l’abonnement. Harness et les extensions intégrées suivent les mêmes règles d’enregistrement et de liaison. Les consommateurs lient leur propre Action typée dans `actions.subscriptions`.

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

Si l’émetteur ou le destinataire perd l’accès à un préréglage, le système annule les événements en attente pour ce préréglage. Le rétablissement de l’accès ne les renvoie pas. Les agents doivent se réabonner aux Hooks concernés. Les abonnements des autres préréglages autorisés restent actifs.

<a id="topic-3"></a>

### Sorties d’outil volumineuses

Renvoyez le texte des pages ou les journaux avec leur titre, code de sortie ou URL source. Code Mode reçoit le résultat intégral et peut le filtrer ou le combiner. `api.Actions.publishOutput` renvoie également le texte intégral dans `{output}` sans le convertir en Asset selon sa taille. Si le résultat final de `exec` dépasse le budget du modèle, l’hôte renvoie un aperçu ; les sessions ayant accès aux Assets reçoivent aussi une URL du résultat complet, consultable avec `api.Ripgrep.search`. Cet aperçu visible par le modèle est distinct de la sortie `exec` persistante (exec output) : un JSONL ordonné par ordre de production (`log.verbose`, `log.err`, `err`, `result`) conservé 7 jours dans la base de données de la session. Les blocs ou segments très longs renvoient un court aperçu et une URL d’Asset en lecture seule issus de la même projection ; le contenu complet se lit segment par segment avec `api.Ripgrep.search` en lecture seule ou `api.Assets.openRead` autorisé, en vérifiant la session propriétaire, la plage validée, les autorisations et l’expiration. Voir le [guide de Code Mode](codemode.md).

```js
return {
  source: page.url,
  output: page.markdown,
};
```

Une Action de flux renvoie la progression sous forme d’`AsyncIterable<T>` ; utilisez `for await` pour la recueillir dans cette exécution. Une Action standard peut aussi renvoyer directement un `StateFlow<T>` ou un `SharedFlow<T>` ; le Flow est lié à l’exécution courant et terminer l’itérateur ne libère que son lecteur. Un AsyncIterable ordinaire n’est pas un Flow restaurable.

<a id="topic-4"></a>

## Assets

Choisissez une seule source pour `api.Ripgrep.search` et `api.Ripgrep.replace`. Utilisez `string` pour le texte, `blob` pour les octets, `asset` pour une AssetURL autorisée ou `path` pour la PathURL d’un fichier ou dossier. `before` et `after` comptent les lignes en dehors de la correspondance complète. Dans `edits`, reprenez `path`, `version` et la plage à borne finale exclue, en unités UTF-16 ou en octets. Pour une `.library`, conservez aussi `store`, `key` et `pointer`. Modifiez uniquement les enregistrements autorisés. Vérifiez avec `dryRun: true`. Chaque fichier est validé séparément.

L’Asset URL a la forme `minirp://assets/<packageName>/<id>`. Chaque entrée du manifeste précise `id`, `type`, `mimeType` et, facultativement, `accessibility`.

- Pour `type: "file"`, indiquez `path` dans le ZIP. L’hôte lit l’entrée dont la signature a été vérifiée. L’URL ne sert pas de chemin de fichier. Les chemins n’acceptent que lettres ASCII, chiffres, points, tirets, traits de soulignement et séparateurs `/` ; aucun segment vide.
- Pour `type: "dynamic"`, liez un gestionnaire local avec `handler: {handler: "name"}`. Le gestionnaire reçoit `asset.requested`, avec `url`, `request` (arguments de lecture), `sender` (nom du paquet appelant ou `null` de l’hôte) et `attachment` pour les aperçus de pièces jointes. Il renvoie `Uint8Array`, `ReadableStream<Uint8Array>` ou la Promise correspondante.
- `private` est le défaut et limite l’accès au plugin propriétaire et à l’hôte. `protected` exige le même `groupId` effectif et la même empreinte de certificat X.509 vérifiée. `public` autorise la lecture par d’autres plugins. Un nom de paquet, un sujet de certificat ou une clé publique identique ne remplace pas la vérification de l’empreinte.

<a id="topic-5"></a>

### Suivre les modifications d’un Asset

Activez `listenable: true` dans la déclaration de l’Asset et renseignez dans `changeEvent` la HookURL exportée par un Skill standard du paquet. Chaque Asset a son propre Hook. Dans `actions.subscriptions`, associez-le à une Action qui renvoie `Promise<void>` dans le Skill du paquet abonné.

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

Après validation d’une nouvelle version d’un Asset accessible en écriture, l’hôte livre `asset.changed`. Le propriétaire d’un Asset dynamique peut appeler `await api.Assets.notifyChanged(api.Assets.url("summary"))` après une mise à jour. Seuls les Assets dynamiques déclarés autorisent une notification manuelle. L’hôte génère les événements de cette source.

L’Action reçoit `url`, `source`, `sender`, `assets.asset` et `reason`. Une écriture a pour motif `write` et fournit le `size` du nouveau contenu. Une notification dynamique a pour motif `invalidate`. L’événement indique l’URL ; une lecture obtient le contenu actuel du scénario concerné. L’hôte conserve pour la livraison le scénario et la langue au moment du changement. Seuls les abonnés autorisés à y lire l’Asset reçoivent l’événement. Avant la livraison, l’hôte réserve une place dans la file pour chaque abonné statique à prévenir ; si une file est pleine, la publication de la notification échoue au lieu d’ignorer uniquement cet abonné. En cas de succès, `notifyChanged` renvoie le nombre d’abonnés mis en file.

<a id="topic-6"></a>

### Publier et lire un texte dynamique

Remplacez `com.example.notes` dans l’exemple par le `packageName` du manifeste. Dans `actions.handlers`, déclarez `"summary": "summary"` puis ajoutez la déclaration `Assets` suivante.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler": {"handler":"summary"}}
```

Enregistrez le gestionnaire dans le point d’entrée. L’hôte lui passe `api` en deuxième argument. Les modules auxiliaires peuvent recevoir `api` en paramètre.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.Text.encode("Ready");
    },
};
```

Après publication, PresetAgent ouvre `minirp://assets/com.example.notes/summary` avec `api.Ripgrep.search` dans le projet d’extension actif et vérifie `Ready`. La lecture exécute le gestionnaire installé dans le scénario courant. Assets est actif par défaut pour les agents autorisés ; le point d’autovérification du projet n’expose que les ressources publiques installées de ce projet.

| API | Paramètres et résultat |
| --- | --- |
| `api.Assets.url(id)` | Génère de manière synchrone l’URL d’une ressource de ce paquet. Lève une erreur si la syntaxe de l’identifiant est invalide. |
| `api.Assets.openRead(url, options?)` | Renvoie `{name, mimeType, length, body, close}`. Une longueur inconnue vaut `null`. `body` est un flux d’octets lisible WHATWG, compatible avec les lecteurs par défaut et BYOB, l’itération asynchrone et l’annulation. L’appelant doit le consommer, le libérer ou l’annuler. |
| `api.Assets.openWrite(url)` | Renvoie un `WritableStream<Uint8Array>` standard. La fermeture confirme le remplacement atomique et l’annulation le rejette. Prend en charge writer, pipeTo et await using. |
| `api.Assets.read(url, options?)` | Renvoie `{mimeType, bytes:Uint8Array}`. Pour les petites ressources, lecture limitée à 8 MiB. Pour les plus grandes, utilisez `open`. |

Un agent peut passer des Asset URL autorisées à un outil de Skill. Dans cet appel, `api.Assets.openRead` et `api.Assets.read` peuvent ouvrir les ressources passées en argument, y compris les pièces jointes de l’espace de travail et les ressources d’autres outils. L’hôte revérifie l’autorisation originale à l’ouverture. Voir la [documentation des compétences](skills-settings.md).

L’agent peut lier un Asset autorisé dans une réponse Markdown ; le clic ouvre la boîte de sauvegarde système. `Link` dans OpenUI prend en charge ce téléchargement ; `Image` peut charger des images PNG, JPEG, GIF, WebP, AVIF et autres formats matriciels. La lecture est limitée à la réponse ou à la carte associée. Les fichiers créés en session et les versions partagées sont exportés avec le Room ou la sauvegarde.

`Search` fournit des Asset URL en lecture seule de la caché de recherche gérée pour les pages récupérées et les résultats. Les pages sont en Markdown et les entrées en JSON. La caché réside dans la Library `searchCache` en lecture seule du Room ou du scénario actuel ; l’hôte écrit les enregistrements complets dans des transactions Library standard, et les branches et sauvegardes conservent l’instantané de base de données correspondant. Les adresses historiques `research` et les anciens Assets de recherche restent lisibles. Les ressources en cache sont exportées avec le Room ou la sauvegarde du scénario. L’hôte stocke les corps par hachage de contenu et les vérifie à l’importation.

<a id="topic-7"></a>

## Arrière-plan de conversation du scénario

Déclarez une image, un GIF ou une courte vidéo comme Asset dans l’extension signée du scénario. Le `presetId` du manifeste doit correspondre à l’UUID du scénario et sa portée doit le couvrir. L’agent du scénario utilise `PresetEditing` et son `catalog.library` pour trouver la ressource, puis `appearance.background_url` pour définir le fond. Formats courants : PNG, JPEG, WebP, GIF, MP4 et WebM. Les vidéos bouclent sans son.

Le scénario stocke ces réglages dans `appearance`. `background_url` est l’Asset URL déclarée ; `background_blur` est activé par défaut. `theme_color` accepte `#RRGGBB` pour remplacer la couleur de thème extraite du fond. Pour les animations et vidéos, la couleur vient de l’image d’aperçu et reste stable pendant la lecture. Une chaîne vide pour `background_url` ou `theme_color` efface le réglage correspondant. Le flou d’arrière-plan exige Android 12 ou ultérieur. Le chat ajuste aussi la luminosité au thème clair ou sombre. La ressource est exportée avec son extension.

**HEIF → JPEG** Réservez cet exemple aux extensions qui ne contiennent qu’un arrière-plan. Demandez à PresetAgent de créer un projet ou d’ouvrir le projet prévu à cet effet. Dans ce projet, PresetAgent active FFmpeg, PluginDev, Library et Assets puis insère l’AssetURL de la pièce jointe. Testez avant de publier avec autorisation et vérifiez l’URL installée dans le catalogue du préréglage.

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

Ajoutez `backgroundVariants` à l’Asset principal et utilisez `square`, `landscape` et `portrait` pour référencer les identifiants d’autres Assets de la même extension. Chacun des trois formats est facultatif. L’application choisit selon la zone d’affichage et privilégie le carré lorsque largeur et hauteur sont proches. En l’absence de variante adaptée, elle utilise l’Asset principal. `catalog.library` liste les URL des variantes dans le champ `variants` de l’Asset principal. `background_url` conserve toujours l’URL principale et les variantes référencées sont incluses dans le paquet.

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

- `api.Assets.describe(url)` renvoie le type MIME, la provenance, le nom et la taille connue d’une ressource autorisée.
- `await api.Text.encode(text, {encoding?})` renvoie `Uint8Array` et `await api.Text.decode(bytes, {encoding?})` renvoie une chaîne. Attendez la résolution de la Promise avant d’utiliser une méthode de chaîne comme `.trim()`. UTF-8, UTF-16LE et UTF-16BE sont pris en charge ; limite de 64 KiB par lecture, erreur en cas de séquence invalide. `await api.Text.read(url, {encoding?, offset?, length?})` lit le texte par pages en privilégiant celui extrait par le gestionnaire de pièces jointes. Pour les fichiers, l’encodage peut être choisi selon la marque d’ordre des octets.
- `api.FFmpeg.run(command)` · `api.FFprobe.run(command)` · `api.Curl.run(command)` — Exécutez FFmpeg et ffprobe sur l’hôte sans espace Linux. Utilisez les URL d’Assets autorisées dans les arguments et déclarez les entrées et les sorties.
- `{args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?}` → `{exitCode, stderr?, assetUrl?, writtenAssets, bytes, output?, timedOut?}`
- `api.Pdf.metadata(url)` fournit les informations du document, dont le nombre de pages. `api.Pdf.renderPage(url, {page?})` rend une page en PNG ; la numérotation commence à 1. `api.Pdf.createPage(imageUrl)` crée un PDF d’une page à partir d’une image.

L’hôte transfère jusqu’à 64 KiB d’octets bruts à chaque passage entre langages, en respectant les bornes de la vue TypedArray. La génération dynamique est limitée à 128 MiB ; la taille sérialisée de `options` à 8 KiB ; chaque appel à 16 flux ouverts ; l’imbrication d’Assets à 8 niveaux. Les handles se ferment automatiquement après 5 minutes et libèrent leur place, même sans lecture. À la mise à jour ou à la désinstallation de l’extension propriétaire, l’hôte révoque les anciens handles ouverts par l’application.
<a id="topic-9"></a>

## HTTP, sélecteurs et pièces jointes

| API | Permission | Paramètres et résultat |
| --- | --- | --- |
| `api.Curl.run` | `http` | Une origine HTTP(S) déclarée par requête. Les redirections automatiques, les proxys et les chemins locaux sont interdits. Utilisez Secrets pour les identifiants. |
| `api.Picker.media` | `picker` | `{type?}`, de type `image`, `video` ou `both`. Android utilise le sélecteur de photos système. |
| `api.Picker.file` | `picker` | `{mimeTypes?}`, avec type MIME précis ou générique. Android utilise le sélecteur de documents système et le bureau interactif, le sélecteur de fichiers. |
| `api.Attachments.open` | Autorisation de fichier de l’appel courant | `{id}` → même structure de flux que `api.Assets.openRead`. Seuls peuvent s’ouvrir les fichiers autorisés par le choix utilisateur ou par l’événement d’attachement. Le type MIME du flux provient du sélecteur ou de l’événement. |

Le sélecteur renvoie `{files:[{id,name,mime}]}`. Si l’utilisateur annule, `files` est vide. Un identifiant de fichier est une référence de l’hôte, ouvrable uniquement dans un appel disposant de l’autorisation correspondante.

Un type de pièce jointe déclare `{id,name,mimeTypes,handler,thumbnail?}`. Le gestionnaire obtient le fichier depuis `event.attachment` et renvoie `{text}` au modèle, jusqu’à 64 000 caractères. Une pièce convertie est représentée par du texte dans la requête au modèle ; l’original est conservé avec la conversation. `thumbnail` est l’identifiant d’un Asset image privé au format MIME PNG, JPEG ou WebP. L’hôte associe la référence de pièce jointe à la ressource dynamique ; l’interface la charge par Asset URL à la demande et l’affiche séparément.

## Bibliothèques de connaissances

Les plugins signés peuvent déclarer des Libraries et des entrées publiques. `access.read` et `access.write` autorisent des rôles Agent ; `"*"` désigne tous les rôles et une liste vide les refuse tous. Sans liste de lecture, la lecture est permise ; sans liste d’écriture, la Library est en lecture seule. Pour écrire, le plugin doit être actif pour le preset et l’Asset doit déclarer `"writable": true`. Découvrez les entrées autorisées avec `api.Storage.getLibrary("catalog")`.

Le catalogue public de connaissances obtenu avec `getLibrary("catalog")` utilise des objets AssetURL comme clés dans le store `entries`. Chaque enregistrement contient `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` et `writable`. Passez directement l’objet `assetUrl` de l’entrée pour lire, rechercher ou modifier le contenu autorisé. Le champ `library` identifie l’Asset d’index de la Library à laquelle appartient l’entrée.

`searchCache` conserve la portée Room ou preset de la recherche et reste en lecture seule pour les Agents et les plugins. Ouvrez-le avec `await api.Library.read(await api.Storage.getLibrary("searchCache"))` ; `queries` stocke les enregistrements complets des résultats par texte de requête et `pages` les enregistrements complets des pages par WebURL. L’`assetUrl` de chaque enregistrement identifie son Asset de recherche. L’ancienne adresse `research` reste disponible comme alias en lecture seule. L’hôte écrit les nouveaux résultats dans des transactions Library standard.

Envoyez les instructions complémentaires via `api.Communications.sendMessage` en indiquant l’identifiant du sous-agent dans `to`. Publiez dans le chat via le `chatSend` actuellement autorisé. Le paramètre facultatif `attachments` de `chatSend` et `sendMessage` est un tableau `AssetURL[]` autorisé, par exemple `[assetUrl]`, où chaque élément est un objet `{type:"asset",href:...}` et accorde un accès en lecture aux destinataires. Le corps `text` reste textuel. Utilisez `assetUrl.href` pour un lien Markdown dans ce corps.

La migration convertit les chaînes `asset_urls` dans les anciennes archives Room. Les API publiques de messages utilisent des objets AssetURL pour les pièces jointes.
