<a id="topic-1"></a>

# Exécution, manifeste et événements

<!-- doc-languages -->
[简体中文](../../../plugins/runtime.md) · [繁體中文](../../zh-TW/plugins/runtime.md) · [English](../../en/plugins/runtime.md) · [日本語](../../ja/plugins/runtime.md) · [한국어](../../ko/plugins/runtime.md) · [Español](../../es/plugins/runtime.md) · **Français** · [Deutsch](../../de/plugins/runtime.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Cycle de vie et exécution

L’extension intégrée `base` est distribuée avec MiniRP. Elle fournit les réglages de l’application, le guide de création de scénario et la page des licences libres.

- Au démarrage, l’hôte charge les paquets installés, en vérifie les signatures et livre `app.ready` aux extensions activées. Les extensions intégrées sont livrées avec l’application et ont une identité réservée. Une extension activée reçoit `plugin.enabled` après installation manuelle, mise à jour, déploiement par PluginAgent ou réactivation. L’événement utilise le scénario courant s’il est autorisé, sinon un autre scénario autorisé si l’extension est restreinte. Si la portée est vide, l’événement d’activation peut s’exécuter sans accès à l’espace de travail. La désactivation, la mise à jour et la désinstallation annulent les appels de l’ancienne instance, ferment ses handles Asset et rejettent ses écritures Harness encore en file. Les données validées restent associées au nom du paquet et à l’empreinte du certificat. L’hôte conserve l’état désactivé ; le paquet signé reste exportable. Il n’existe actuellement pas de Hook de désinstallation.
- Chaque extension chargée crée un isolate V8 à la demande. Le point d’entrée s’exécute une fois à chaque initialisation et définit `globalThis.handlers`. Les caches globaux et l’état en mémoire sont réutilisables dans le même isolate. Ils disparaissent lors d’une mise à jour, désinstallation, fermeture de l’application ou reconstruction après erreur.
- Chaque extension possède une file bornée indépendante. Les Hooks ordinaires et les Actions s’exécutent dans l’ordre de mise en file. Les appelants attendent directement les outils de compétences, les traitements de pièces jointes et les ressources dynamiques, qui peuvent s’entrelacer avec les Hooks dans le même isolate. Chaque appel possède ses arguments, son environnement et ses Promise en attente. Chaque exécution V8 reste monothread ; deux appels peuvent s’entrelacer aux points `await`.
- Les étapes V8 et les entrées-sorties de l’hôte tournent en arrière-plan. Un modèle, un sélecteur ou le réseau peuvent attendre sans bloquer les événements d’autres extensions. Une ressource dynamique s’exécute à la première lecture. Un handle Asset expire après 5 minutes. Chaque étape V8 et chaque nettoyage JS sont limités à 2 secondes. Après l’annulation d’une E/S, l’hôte nettoie l’appel. Si l’exécution V8 est interrompue, dépasse le délai ou ne termine pas le nettoyage, l’hôte ferme cet isolate et recharge l’entrée au prochain appel ; les autres continuent. La file accepte 128 éléments. À saturation, des événements de flux peuvent être perdus ; les Actions ont un accusé explicite.
- La base JavaScript est ECMAScript 2022 avec WHATWG Streams fournis par l’hôte. Les `Uint8Array`, `ArrayBuffer`, `DataView` natifs et les Promise sont disponibles. L’environnement est un V8 intégré aux capacités décrites ici. Utilisez les API hôte correspondantes pour HTTP, sélection de fichiers, modèles et persistance.

<a id="topic-3"></a>

### Web Crypto

Les extensions ont accès au `crypto` global, y compris pendant l’initialisation synchrone du point d’entrée. Aléatoire sécurisé et cryptographie ne nécessitent aucune permission supplémentaire.

- `crypto.getRandomValues(view)` remplit de manière synchrone un TypedArray d’entiers avec la source aléatoire sécurisée de la plateforme et renvoie la même vue. Limite de 65 536 octets par appel.
- `crypto.randomUUID()` renvoie de manière synchrone un UUID v4 aléatoire.
- `crypto.subtle` prend en charge les condensats asynchrones, la génération, l’import et l’export de clés, le chiffrement et le déchiffrement, la signature et la vérification, la dérivation, l’encapsulation et la désencapsulation de clés. Le bureau utilise le fournisseur Node.js livré ; Android utilise Web Crypto natif de la WebView système. Les algorithmes et extensions expérimentales dépendent du fournisseur. Voir la [spécification Web Crypto](https://www.w3.org/TR/webcrypto/) et les [algorithmes de Node.js](https://nodejs.org/dist/latest-v24.x/docs/api/webcrypto.html).

Un `CryptoKey` reste utilisable lors des appels suivants du même isolate. Seules les clés exportables peuvent être exportées avec `exportKey` et persistées. La désinstallation, la désactivation ou la reconstruction libère les clés en mémoire avec l’isolate. En TypeScript, la bibliothèque de types `DOM` fournit les types standard `Crypto` et `CryptoKey`.

```js
const bytes = Uint8Array.of(97, 98, 99);
const digest = await crypto.subtle.digest("SHA-256", bytes);
const nonce = crypto.getRandomValues(new Uint8Array(12));
```

<a id="topic-4"></a>

## Manifeste

`manifest.library` se trouve à la racine du ZIP. Il est en UTF-8, en lecture seule et couvert par la signature du paquet. Voir l’[exemple complet](../../../../examples/stream-assets/plugin/manifest.jsonl).

| Champ | Type et signification |
| --- | --- |
| `id` | Identifiant court utilisé par l’interface hôte, les commandes de l’extension et le préfixe des outils de compétence. Commence par une lettre minuscule ; lettres minuscules, chiffres, tirets et traits de soulignement autorisés. Maximum 48 caractères. |
| `packageName` | Domaine inversé utilisé dans les URL et l’identité signée, par exemple `com.example.notes`. Chaque segment commence par une lettre minuscule et accepte lettres minuscules, chiffres et traits de soulignement. Maximum 150 caractères au total. `minirp.*` et l’ancien préfixe `minichat.*` sont réservés. |
| `name` | Nom affiché à l’installation, de 1 à 120 caractères. |
| `apiVersion` | Version du contrat hôte, actuellement `2`. |
| `entry` | Chemin du point d’entrée UTF-8 dans le ZIP. `.js` est un script unique limité à 2 MiB. `.mjs` est une entrée de module ES ; ensemble, les fichiers `.js` et `.mjs` du paquet ne peuvent dépasser 2 MiB. |
| `permissions` | `harness.read`, `harness.write`, `http`, `model`, `picker`, `secrets`, `workspace.execute` |
| `network` | Pour HTTP, énumérez les origines HTTP(S) exactes, par exemple `https://example.com`. Les chemins, jokers et redirections automatiques n’accordent pas de droits. |
| `actions` | `handlers` associe les identifiants de Hook aux noms exportés JS ; `events` déclare les sources d’événements du paquet ; `subscriptions` associe les URL sources aux Actions du paquet avec `{service, method}`. |
| `hooks` | Association de noms d’événements hôte aux Hook URL du paquet. |
| `roomLoading` | Facultatif. Déclare le maximum de progression de préparation des personnages d’une distribution. |
| `assets` | Tableau de déclarations de ressources. Voir Assets. |
| `skills` | Tableau de compétences d’agents. Voir Skills. |
| `stateEntries` | États structurés détenus par l’extension, projetables en lecture seule dans la base de session selon les compétences du personnage. |
| `cards` | Cartes OpenUI que les agents peuvent référencer. |
| `attachments` | Tableau des types de pièces jointes. |
| `settings` | Tableau des nœuds de réglages. |
| `i18n` | Facultatif. Remplace par langue les textes traduisibles déjà déclarés. |

L’hôte appelle les gestionnaires locaux avec `handlers[exportName](event, api)`. Ils peuvent renvoyer une Promise. `actions.handlers` associe les identifiants de Hook du paquet à des exports JavaScript pour les callbacks locaux des événements hôte, des pièces jointes et des Assets dynamiques. Les abonnements statiques appellent une Action typée exportée par un Skill du paquet récepteur. Les Hooks publics d’un Skill sont des champs d’événement en lecture seule du service typé. Voir [Extensions et Skills](foundations.md).

La clé de `actions.handlers` est l’identifiant de Hook dans l’URL, par exemple `show-count`. La valeur est le nom JS dans `globalThis.handlers`, par exemple `showCount`. Limitez ce nom à 64 caractères, parmi lettres ASCII, chiffres, `_` et `$`. Les gestionnaires utilisant les API hôte reçoivent `api` en deuxième argument et peuvent le transmettre aux modules auxiliaires.

Les modules sont chargés par chemin interne au paquet dans chaque isolate. Un fichier n’y est évalué qu’une fois. L’entrée enregistre les rappels dans `globalThis.handlers`. Utilisez les formes statiques `import` et `export` et des chemins `./` ou `../` vers des fichiers `.js` ou `.mjs` du même paquet signé, avec extension et casse exactes. Vous pouvez intégrer les dépendances externes dans la sortie lors de l’empaquetage local. L’initialisation de premier niveau est synchrone ; appelez les API hôte asynchrones dans les rappels. Voir [JavaScript en plusieurs fichiers](getting-started.md#topic-4).

`api.environment` est un instantané en lecture seule au moment de l’appel. Il peut contenir `locale`, `session`, `room`, `chat`, `preset`, `agent` et le personnage `participant`. Sans contexte, les champs peuvent valoir `null` ou être absents : `app.ready` n’a pas de session, par exemple. Une conversation ordinaire utilise le même UUID pour Chat et Room. Dans une distribution, la session Env appartient au Room, tout comme les sessions Chat et Search de chaque personnage. Le `chat` de l’événement désigne le Chat où se produit l’interaction. La session Preset est partagée par scénario ; Fetch et les agents temporaires ont une session par tâche. Voir [base de données et état](state.md).

En gestion des extensions, l’utilisateur peut régler la portée par scénario. Par défaut, les extensions tierces s’exécutent partout ; on peut inclure ou exclure les scénarios sélectionnés. En inclusion seule, les événements sans scénario sont ignorés ; en exclusion, ils sont encore reçus. Les extensions intégrées sont toujours globales. L’hôte garde la configuration ; le paquet signé et son `manifest.library` restent en lecture seule.

La portée couvre événements, compétences, pièces jointes, réglages, Hooks et Assets appelés par URL. Si l’extension désigne un scénario par l’API Harness, l’hôte vérifie aussi la cible. `api.Storage.getLibrary("sessions", {view: "presets"})` pagine selon la portée. Supprimer un scénario n’élargit pas automatiquement la portée.

<a id="topic-5"></a>

### Progression de préparation d’une distribution

Inscrivez la configuration suivante dans le manifeste signé. La clé est l’identifiant de personnage du scénario ; la valeur est la borne supérieure entière de sa progression, qui débute à 0.

```json
{
  "roomLoading": {
    "progress": { "ada": 7, "bryn": 10 }
  }
}
```

À l’ouverture, l’hôte lit les manifestes activés et applicables au scénario. Seuls les personnages présents dans le Room comptent. Les maxima déclarés par plusieurs extensions pour un personnage s’additionnent. Le personnage signale sa propre progression dans ce tour avec `api.RoomLoading.roomProgress({progress})` ; la valeur peut rester identique ou augmenter. Indiquer le maximum termine la préparation. Les personnages sans limite déclarée utilisent `api.RoomLoading.roomProgress({percent})` avec un maximum de 100. Chaque personnage choisit quand signaler sa progression. Si le scénario prévoit une ouverture, il la termine avant d’indiquer son maximum. La progression du Room est la somme des valeurs signalées divisée par la somme des maximums. Dans l’exemple, si Ada indique 3 et Bryn 5, la progression de la salle vaut `(3 + 5) / 17`.

Même avec une déclaration valide, les personnages sans maximum déclaré confirment leur disponibilité. Le Room ouvre après confirmation de tous et fin de l’ouverture. Sans déclaration correspondante, chaque personnage et chaque ouverture gardent un poids égal dans le calcul.

<a id="topic-6"></a>

## Localisation

Conservez les textes sources dans le manifeste et placez les traductions dans `i18n.locales`. Utilisez des JSON Pointer RFC 6901 sensibles à la casse, avec indices de tableau à partir de 0. Dans un segment du pointeur, `~1` représente la barre oblique et `~0` le tilde. Extrait de l’[exemple d’état de service en salle](../../../../examples/room-status/plugin/manifest.jsonl).

```json
{
  "i18n": {
    "defaultLocale": "en",
    "locales": {
      "zh-Hans": {
        "/name": "房间值班状态",
        "/settings/0/title": "房间值班状态",
        "/settings/0/items/0/markdown": "记录每个房间最近一次核实的值班状态。",
        "/cards/0/title": "值班状态"
      }
    }
  }
}
```

L’hôte accepte uniquement les pointeurs vers des champs texte existants. `i18n.locales` doit contenir au moins un dictionnaire non vide. Chaque traduction doit comporter un caractère autre qu’une espace et respecter la limite de longueur du champ. Champs pris en charge :

- `name` et `description` au premier niveau.
- `name` et `description` des types de pièces jointes ; `title` et les textes dans `labels` des cartes ; `description` des entrées d’état.
- `title`, `description` et `markdown` en ligne de tout nœud de réglages, ainsi que `title` des options.
- `title`, `description` et `instructions` des compétences ; `title` et `description` des outils ; `title`, `description` et `markdownDescription` des sous-schémas du JSON Schema des arguments, à tous les niveaux. Par exemple, `/skills/0/display/report/title` traduit le nom affiché du premier outil.

Les identifiants, permissions, URL, valeurs d’options, contraintes du schéma, programmes et contenus d’Assets séparés gardent leur valeur originale. Dans les [cartes OpenUI](state.md#topic-4), référencez `$title` et `$labels` ou ajoutez les traductions aux données de la carte à l’exécution.

Les étiquettes BCP 47, limitées à 128 caractères, sont comparées sans tenir compte de la casse. Pour chaque champ, l’hôte essaie l’étiquette complète demandée et ses parents, les alias de langue de MiniRP, `defaultLocale` et ses parents, puis le texte source. Ainsi `zh-TW`, `zh-HK` et `zh-MO` peuvent se rabattre sur `zh-Hant` ; `zh-CN` et `zh` sur `zh-Hans` ; `pt-PT` et `pt` sur `pt-BR`. Pour le chinois, une écriture simplifiée ou traditionnelle explicitement indiquée prévaut. Avec une extension, `en-US-u-ca-gregory` essaie `en-US-u-ca`, `en-US` puis `en`. Une langue vide ou invalide démarre à la langue par défaut. Pour une ancienne table `titles`, l’hôte privilégie le titre trouvé dans le nouveau dictionnaire puis essaie `titles` et le titre source comme auparavant. Changer la langue d’interface résout de nouveau les textes sans modifier le manifeste signé.

<a id="topic-7"></a>

### Traduire dans un gestionnaire

Lisez la langue dans `api.environment.locale` à chaque rappel. Réglages et Actions utilisent celle de l’interface. Pour les agents, priorité à la langue du tour, puis à la dernière langue de session enregistrée ou à celle de l’interface, enfin à l’anglais. Au démarrage et sur les anciens hôtes, la langue peut être vide ou absente. Réutilisez les dictionnaires dans l’isolate, mais traduisez chaque fois que le texte est nécessaire.

`defineI18n` du SDK JavaScript sert aux notifications, erreurs et textes de cartes générés à l’exécution. Empaquetez le SDK avec votre code. `getLocale(api, fallback?)` lit la langue du rappel courant ; si elle manque ou est invalide, il utilise la langue fournie, ou l’anglais si elle est omise. À la génération du manifeste, `localePointer("cards", 0, "labels", "status")` construit les chemins de traduction et échappe les caractères.

```js
import { defineI18n, getLocale } from "@minirp/plugin-sdk";

const t = defineI18n({
    defaultLocale: "en",
    locales: {
        en: { progress: "{1} of {2} rooms checked" },
        "zh-Hans": { progress: "共 {2} 个房间，已检查 {1} 个" },
    },
});

globalThis.handlers = {
    async report(event, api) {
        return { message: t(getLocale(api), "progress", 2, 5) };
    },
};
```

À l’exécution, la recherche suit le même ordre par clé. Une traduction absente ou blanche poursuit le repli, jusqu’au texte du dictionnaire `source` facultatif ou à la clé. Une clé vide ou blanche donne une chaîne vide. Les paramètres numérotés commencent à `{1}` et peuvent être répétés ou réordonnés. Un argument manquant, `null` ou `undefined` laisse son marqueur intact. Nombres et booléens sont insérés sous forme de chaînes. Le texte inséré est conservé tel quel : appliquez l’échappement adapté avant de l’inclure dans du HTML, du Markdown ou un programme OpenUI.

<a id="topic-8"></a>

## Événements de l’hôte

Tous les événements hôte contiennent `name`. Les données détaillées des événements de chat, d’outils, etc., requièrent `harness.read`. Sans cette permission, le nom et l’environnement restent disponibles. Les permissions et événements réservés à l’application sont utilisés dans les extensions intégrées.

| Nom | Déclenchement et données principales |
| --- | --- |
| `app.ready` | Extension chargée. Aucun contexte de chat. |
| `plugin.enabled` | Installation ou mise à jour réussie d’un paquet activé, ou réactivation par l’utilisateur. |
| `plugin.command` | L’utilisateur lance l’extension depuis ses détails sur Android ou dans la WebUI de bureau. |
| `chat.loaded` | Ouverture d’un chat ordinaire ou d’un Chat dans un Room à plusieurs personnages. Pour une distribution : `room`, `chat` et `preset`. |
| `room.loaded` | Room à plusieurs personnages prêt, scènes accessibles. Fournit `room`, `preset`, `chats` et `config`. |
| `chat.changed` | Ouverture de l’accueil ou changement de scénario : `preset`, `config`. |
| `chat.title` | Titre généré ou modifié : `id`, `name`. |
| `room.title` | Titre d’un Room à plusieurs personnages généré ou modifié : `id`, `preset`, `name`. |
| `library.changed` | Changement du répertoire des sessions ou des scénarios. Peut contenir `preset`. |
| `preset.changed` | Modification de la configuration du scénario actuel : `config`. |
| `preset.created` | Après création du scénario. L’environnement inclut le nouvel identifiant. Avec `harness.read`, on peut aussi lire `preset` et `title`. |
| `message.user` | Message utilisateur enregistré : `agent`, `block`, `text`, éventuellement un point de contrôle ou des pièces jointes. |
| `message.system` | Message système enregistré : `agent`, `block`, `text`. |
| `message.completed` | Réponse de l’agent terminée : `agent`, `text`. |
| `turn.started` | Début de requête au modèle : `agent`, `block`. |
| `turn.delta` | Incrément du texte en flux : `block`, `text`. |
| `turn.finished` | Fin de requête au modèle : `agent`, `block`, `interrupted`. |
| `turn.cancelled` | Opération de l’espace de travail annulée ; peut contenir `request`. |
| `tool.started` | Début d’exécution d’un outil : `agent`, `block`, `name` (le nom de l’événement remplace le champ d’origine), `arguments`. |
| `tool.finished` | Fin d’exécution d’un outil : `agent`, `block`, `text`. |
| `context.compacted` | Compression de l’historique de l’agent terminée. |
| `world.changed` | État du monde du Room enregistré ; `calendar` vaut `{mode,date}`. Si déclenché par une écriture de date Harness, `request` correspond au résultat de mise en file. |
| `settings.changed` | Réglage de cette extension enregistré : `key`, `value`. |

Traitement des pièces jointes, activation de compétence et ressources dynamiques sont livrés via leurs déclarations respectives sous les noms `attachment.process`, `skill.activated` et `asset.requested`.

Le `asset.changed` d’un Asset observable est livré par le routage d’abonnement Actions. Voir [suivre les modifications d’un Asset](actions-assets.md#topic-5).
