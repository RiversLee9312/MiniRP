<a id="topic-1"></a>

# Compétences et réglages

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · **Français** · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

Une compétence déclare `{name, title?, description, agents, instructions?, tools?, hooks?}`. Elle peut fournir plusieurs outils ou uniquement des instructions. Chaque outil figure dans le `tools` de sa compétence. `agents` peut contenir `chat`, `env`, `preset`, `search`, `fetch` et `temporary`. L’extension base intégrée fournit aussi des compétences au rôle `plugin`. Un outil déclare `{name, title?, description, parameters, handler, returnType?, presentation?}` : `parameters` est un JSON Schema avec `type:"object"` au premier niveau et `handler` est une Hook URL du paquet. Le modèle voit le nom `plugin_<id>_<name>`, limité à 64 caractères. Les noms d’outils sont uniques dans toute l’extension.

Compétences et outils acceptent un `title` visible par l’utilisateur. Dans `i18n.locales`, traduisez les titres avec `/skills/0/title` ou `/skills/0/tools/0/title`. Les appels du modèle, les Actions et les archives continuent d’utiliser le `name` stable.

L’agent voit d’abord la description des compétences. Après activation avec `activate_skill`, les outils sont disponibles à la requête suivante. Lors d’un appel d’outil, l’hôte invoque l’Action déclarée et fournit `event.name = "skill.tool"` ainsi que `skill`, `tool` et `arguments`. Une extension peut aussi appeler la même Action URL avec `actions.invoke`. Le gestionnaire reçoit alors un événement `actions.invoke` soumis aux autorisations ordinaires des Actions. `skills[].hooks` peut associer `skill.activated`, `turn.started`, `turn.finished`, `tool.started` et `tool.finished`. Toutes les valeurs de rappel sont des Actions Hook URL du paquet.

Code Mode est actif par défaut. Le message système contient les instructions et `exec` exécute du JavaScript dans un isolat V8 neuf dès la première requête. Appelez `activate_skill({names: ["skill-id"]})` pour charger les instructions de plusieurs compétences et utiliser leurs outils dans `exec` à partir de la requête suivante. `skills[skillId][toolName](args)` et `inspect_skill(skillId)` renvoient des promesses. La bibliothèque Code Mode intégrée contient le guide complet.

`returnType` vaut `"json"` par défaut. Avec `"asset-url"`, le gestionnaire renvoie directement une Asset URL sous forme de chaîne ou un tableau de chaînes, par exemple `return [api.assets.url("report"), api.assets.url("cover")]`. L’hôte vérifie l’accès de l’extension à chaque ressource, le confère à la session de l’agent appelant et revérifie signature, visibilité et portée du scénario à chaque lecture.

Les pièces jointes et les ressources renvoyées par les outils sont fournies à l’agent par Asset URL. Une pièce jointe a une URI de forme `minirp://assets/minirp.attachments/<id>`. Le modèle peut activer `assets` ou passer l’URL telle quelle aux outils d’autres compétences. L’outil destinataire lit la ressource passée avec `api.assets.open(url)` ou `api.assets.read(url)`. L’autorisation sur les pièces jointes de l’espace de travail et les ressources relayées par l’agent est limitée à cet appel. Un outil peut déclarer `returnType: "asset-url"` et renvoyer à l’agent une URL déjà reçue.

L’hôte expose les outils selon les capacités de la session. Ceux qui renvoient des Asset URL sont disponibles aux sessions autorisées à les lire. Les outils de cartes sont proposés dans les sessions Chat, Env et Preset capables de les afficher. À l’appel, l’hôte vérifie que l’extension est toujours installée et accessible au scénario courant.

- `view_url_metadata` indique le nom du paquet, l’identifiant de ressource, la provenance, le type MIME, la taille en octets connue et la possibilité de suivre les changements.
- `watch_asset({url})` abonne la session à un Asset qu’elle peut lire et qui déclare `listenable: true`. L’outil renvoie la source d’événements déclarée. Annulez l’abonnement avec `unwatch_asset({url})`.
- `grep` recherche dans le texte original ou celui extrait par le gestionnaire de pièces jointes. `pattern` utilise par défaut les expressions régulières de ripgrep ; `literal: true` cherche le texte littéral. Les résultats indiquent lignes, colonnes et contexte. `from_line` commence à 1 ; poursuivez avec `next_line`.
- `raw_grep` recherche dans les octets bruts. Chaque ligne affiche au plus 32 octets espacés, regroupés par huit avec ` | `. Les expressions régulières portent sur une seule ligne HEX affichée. `literal: true` interprète une entrée comme `50 4B 03 04` en octets consécutifs, même à cheval sur des lignes ou blocs du flux. `from_offset`, `next_offset` et `match_offset` comptent en octets bruts à partir de 0.
- `view_image` affiche une image ; `view_video` et `view_audio` présentent l’audio ou la vidéo dans leur intégralité. La vidéo complète passe par l’entrée multimédia de Gemini.
- `view_video_frame` extrait une image vidéo avec `start_ms`. `view_video_audio_clip` extrait la piste audio avec `start_ms` et `duration_ms` : 10 secondes depuis le début par défaut, 30 par appel au maximum. `view_pdf_page` rend la `page` indiquée ; les pages commencent à 1.
- `view_pdf_metadata`, `view_image_metadata` et `view_video_metadata` consultent respectivement les propriétés des PDF, images et vidéos. Les champs disponibles dépendent de la plateforme et du fichier.

Les deux outils de recherche acceptent `context` pour obtenir jusqu’à cinq lignes avant et après. `limit` vaut par défaut 20 lignes correspondantes ; une limite de longueur s’applique aussi à la sortie. Utilisez `pattern: "^"` pour parcourir en continu le texte ou l’hexadécimal.

Le côté le plus long des images, images vidéo, pages PDF et captures de cartes OpenUI est limité à 4096 pixels. Les outils acceptent la région facultative `viewport: {x, y, width, height}` depuis le coin supérieur gauche de la source. Utilisez les pixels source pour les images, les vidéos et les cartes, et les points de page pour les PDF. La région est recadrée ou rendue directement avant réduction. `source_width` et `source_height` donnent les limites avant recadrage. L’aperçu d’une page PDF entière reste à 1400 pixels ; une région peut atteindre 4096 pixels. La capture de carte par défaut conserve la taille d’aperçu réduite.

`assets` modifie les Assets accessibles en écriture autorisés pour la session. Une extension tierce déclare `writable: true` dans le manifeste signé ; l’édition porte sur la copie de la ressource du scénario actuel. Modifier un Asset de recherche met à jour la version de la branche courante.

Toutes les sessions disposant de `assets` peuvent s’abonner, y compris les temporaires. Les abonnements sont conservés par session. Les changements suivent les [événements de modification d’Asset](actions-assets.md#topic-5) et sont signalés avant la requête suivante au modèle. Pour plusieurs changements entre deux requêtes, seul le plus récent est signalé. L’hôte revérifie les autorisations et la portée à la livraison. Une session inactive reçoit l’avis à sa prochaine requête.

`search` fournit `search` et `open_url` à ChatAgent lorsque la recherche déléguée est activée, ainsi qu’à EnvAgent, PresetAgent et PluginAgent. `search-full` fournit en plus `real_search`, `real_fetch`, `virtual_search`, `cache_page` et `cache_search_results` à ChatAgent lorsque la délégation est désactivée, à SearchAgent et à BrowserAgent. Une seule des deux compétences est attribuée par tour. SearchAgent soumet les résultats à l’appelant avec `search-workflow`. Un ChatAgent qui cherche lui-même peut mettre les résultats en cache puis répondre.

BrowserAgent utilise `browser` pour naviguer, consulter l’arbre d’accessibilité, agir sur la page et recueillir le Markdown. La récupération utilise `browser-fetch-workflow` et son `finish_fetch` ; les tâches de pages de résultats utilisent `browser-search-workflow` et son `finish_search`. Les deux workflows proposent `fail_request`.

Les sessions persistantes peuvent aussi gérer leurs fichiers après activation de `assets`. Avec `create_asset`, indiquez un nom et éventuellement un type MIME pour créer un fichier modifiable depuis du texte UTF-8, une Asset URL autorisée ou un contenu vide. Gérez les fichiers avec `list_assets`, `rename_asset` et `delete_asset` ; réécrivez-les avec `text_edit`, `bin_patch` ou `container.import_asset`. Dans une réponse, `[下载报告](minirp://assets/minirp.agent/<uuid>)` permet de partager l’URL réelle renvoyée par la création. Le lien conserve le nom et la version du fichier au moment de la publication.

`text_edit` effectue un remplacement exact de `old_string`. Si le contenu se répète, fournissez davantage de contexte ou `replace_all` explicitement. `bin_patch` vérifie à la position `offset` la valeur `old_hex` avant d’écrire `new_hex`, avec les espaces du format `raw_grep` et ses groupes `|`. Les versions correspondantes des deux types d’Asset modifiables peuvent être restaurées avec la sauvegarde.

Tous les outils de consultation acceptent `url`. Les modèles compatibles reçoivent le média ; le `sample_url` renvoyé peut servir à d’autres outils. L’hôte respecte les modalités d’entrée annoncées et les limites du protocole. Si le modèle ne les publie pas, il utilise les types du protocole. Android échantillonne via les composants système ; le bureau utilise dans le PATH Poppler (`pdftoppm`, `pdfinfo`) et FFmpeg (`ffmpeg`, `ffprobe`) pour l’échantillonnage et les métadonnées.

Si le modèle courant ne prend pas les images ou l’audio en entrée et qu’un modèle de description correspondant est sélectionné dans les réglages, l’outil renvoie `source_url` et le texte `description`.

<a id="topic-3"></a>

## Présentation des traces d’outils

Complétez la déclaration `skills[].tools[]` avec `presentation` pour afficher des cartes OpenUI en lecture seule dans les traces sur Android et WebUI. `arguments` et `result` désignent les cartes d’arguments et de résultat ; une seule suffit. Dans la liste `cards` au premier niveau du même manifeste signé, ces valeurs désignent le champ `id`. Vous pouvez les déclarer séparément des cartes de réponse ordinaire. Omettez `state` sur les cartes de trace.

Par exemple, l’outil `report` déclare `"presentation": {"arguments":"report-input", "result":"report-output"}`. Déclarez les cartes correspondantes dans le même manifeste.

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` contient les arguments ou le résultat de cet appel. Après analyse JSON, la valeur est transmise comme objet, tableau, nombre, booléen, chaîne ou `null`. Un outil renvoyant du texte simple fournit une chaîne. Dans l’exemple, les arguments contiennent `line` et le résultat `value.line`.
- `$tool` est le nom d’outil complet fourni par l’hôte, par exemple `plugin_room-status_report`. `$phase` vaut `arguments` ou `result`.
- `$title` est le titre résolu dans la langue actuelle, directement affichable. `$locale` est l’étiquette de langue demandée, ou une chaîne vide si elle est absente.
- Déclarez `labels` dans la carte puis lisez les titres de champs et indications traduits avec `$labels.<key>`. Les cartes de réponse ordinaires utilisent le même [contrat de localisation](state.md#topic-4).
- Composants de trace : `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title` et `ToolFacts`. La page en lecture seule désactive les interactions ; la politique de sécurité bloque réseau, images, Assets et Workers. Les expressions pures peuvent calculer des valeurs à afficher. Passez arguments et résultats comme données et gardez le programme OpenUI signé fixe.
- Le modèle reçoit les définitions et valeurs de retour originales. La trace conserve le texte brut des arguments et du résultat pour la copie. Sans présentation déclarée, si la carte est indisponible ou ne se rend pas, si l’outil échoue ou si les limites de taille sont dépassées, l’hôte affiche le texte ou le JSON original.

Testez depuis une vraie conversation. Déployez la trace, vérifiez les arguments, le résultat et la copie des données brutes. Provoquez une erreur ou utilisez une carte impossible à rendre ; le texte brut doit rester lisible et copiable. Vérifiez les champs longs dans une fenêtre étroite ou sur téléphone. Manifeste complet dans l’[exemple d’état du terminal](../../../../examples/room-status/plugin/manifest.json).

`ToolFacts(rows, status, note, more, less)` est destiné aux traces en lecture seule. Fournissez au plus 18 champs de forme `{label, value, mono?}`. Titres et valeurs sont des chaînes en texte brut ; `mono` affiche une valeur à chasse fixe. Le texte est sélectionnable et les champs longs peuvent se déployer séparément. `status` et `note` disparaissent s’ils sont vides ; `more` et `less` libellent le déploiement et le repli. Utilisez le `$labels` de la carte pour traduire ces textes.

<a id="topic-4"></a>

## Réglages

`settings.get({key})` nécessite la permission `settings`. Lit un nœud déclaré de ce paquet acceptant une valeur et renvoie une chaîne, un booléen ou `null` par défaut. L’hôte gère les écritures utilisateur ; un changement déclenche `settings.changed` du paquet.

<a id="topic-5"></a>

### Secret Storage

Dans `permissions` du manifeste signé, déclarez `secrets`. Enregistrez l’identifiant du secret dans un réglage ordinaire et lisez sa valeur avec `api.secretStorage` à l’exécution. Un identifiant contient 1 à 128 lettres ASCII minuscules, chiffres ou tirets.

- `getSecret(id)` renvoie une chaîne ou `null` si l’identifiant est absent.
- `setSecret(id, secret)` écrit ou remplace une chaîne, jusqu’à 16 KiB en UTF-8.
- `listSecrets()` liste les noms des secrets de l’extension, triés par identifiant.
- `deleteSecret(id)` supprime le secret indiqué ; répéter la suppression est sans risque.

Les appels sont asynchrones. Les secrets sont isolés par espace de travail, nom de paquet et identité de signature, dans la portée du scénario de l’extension. Un aperçu de brouillon n’a pas accès aux secrets du paquet installé. Les secrets restent locaux et sont exclus des exports de scénarios et de sessions. Lisez-les seulement pour l’authentification ; résultats d’outils, résultats d’Actions et journaux ordinaires ne doivent contenir que les informations non sensibles nécessaires.

```js
const id = await api.settings.get({ key: "credential" });
const token = typeof id === "string" && id ? await api.secretStorage.getSecret(id) : null;
```

La recherche et la récupération Web de Base utilisent le même stockage, avec le nom du service comme identifiant. Windows utilise DPAPI pour l’utilisateur courant, Android utilise Android Keystore et Linux chiffre avec une clé dans le répertoire privé de configuration de l’utilisateur.

Android et le bureau partagent la déclaration de réglages `minirp.base` intégrée à HarnessCore pour les groupes, l’ordre des pages, les options de récupération et les licences libres. Les liens du manifeste ouvrent les éditeurs hôtes pour les modèles, fournisseurs et réglages spécifiques à la plateforme.

| Nœud `type` | Champs et comportement |
| --- | --- |
| `group` | `items` déclare les enfants sous le même titre. |
| `page` | `items` déclare une sous-page ouvrable séparément. |
| `boolean` | `default` est un booléen affiché sous forme d’interrupteur. |
| `choice` | `options:[{value,title}]`, de 1 à 20 entrées. `default` peut définir la valeur par défaut. |
| `text` | `default` est une chaîne ; `multiline:true` active le multiligne. Maximum 16 000 caractères. |
| `link` | `url` est une Actions Hook URL. Un clic livre l’Action. |
| `markdown` | `content` désigne un identifiant d’Asset de type MIME `text/markdown` ; `markdown` permet aussi du texte en ligne. Chargement limité à 256 KiB sur Android. |
| `openui` | `assetUrl` désigne un Asset `text/plain` déclaré par ce paquet. L’hôte lit la ressource statique ou dynamique et affiche OpenUI directement dans la liste. Le manifeste conserve uniquement l’adresse de la ressource. |

Chaque nœud a un `key` unique dans le paquet et, sauf pour Markdown, un `title`. Traduisez titres, descriptions, Markdown en ligne et titres d’options avec la [localisation du manifeste](runtime.md#topic-6). Les tables de langue `titles` existantes restent prises en charge. Maximum 50 entrées par groupe et 5 niveaux d’imbrication. Seules les extensions intégrées accèdent aux liaisons de réglages internes de l’hôte.

Sur Android, le champ facultatif `icon` affiche une icône, par exemple `"icon": "minirp://assets/example.minichat.roomstatus/settings-icon"`. L’URL désigne une ressource PNG, JPEG ou WebP déclarée dans `assets` du paquet ; les Assets privés sont autorisés. Fichiers statiques et Assets dynamiques passent par le flux Asset de l’hôte et la vérification de portée. Android lit au maximum 256 KiB.

Les réglages OpenUI suivent la portée et la visibilité de l’Asset. L’hôte fournit à la carte les chaînes d’état `$appPlatform` et `$appVersion` pour afficher la plateforme et la version de l’application.
