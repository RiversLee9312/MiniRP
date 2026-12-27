<a id="topic-1"></a>

# Relier agents, événements et interfaces avec une extension

<!-- doc-languages -->
[简体中文](../../../plugins/automation.md) · [繁體中文](../../zh-TW/plugins/automation.md) · [English](../../en/plugins/automation.md) · [日本語](../../ja/plugins/automation.md) · [한국어](../../ko/plugins/automation.md) · [Español](../../es/plugins/automation.md) · **Français** · [Deutsch](../../de/plugins/automation.md)
<!-- /doc-languages -->

Si le joueur dit « La vanne du pont risque de fermer », ChatAgent peut continuer à incarner le personnage présent. Il peut aussi signaler le risque avec une compétence, laisser EnvAgent décider si le monde change, puis afficher le résultat sur une carte d’état. La conversation sert de point d’entrée ; règles, état et interface ont des responsabilités distinctes.

<a id="topic-2"></a>

## Exemple de bout en bout

Commencez par l’[exemple d’état du terminal](../../../../examples/room-status/plugin/). Il conserve un état de service dans la salle et illustre le parcours suivant.

1. ChatAgent ou EnvAgent active `minirp://skills/example.minichat.roomstatus/Status` pour lire l’état autorisé, afficher une carte et enregistrer les changements avec `report`.
2. L’agent appelle `report` avec une brève description du nouvel état. Le gestionnaire JavaScript lit la révision courante, valide l’entrée et appelle `Library.transform`.
3. Une fois la sauvegarde effectuée, l’hôte programme `state.changed`. Le gestionnaire compare l’ancienne et la nouvelle valeur de l’événement, puis demande à EnvAgent via `api.Sessions.send` s’il faut faire évoluer le monde. L’API accuse réception de la mise en file.
4. EnvAgent décide du changement selon les règles du monde. En conversation ordinaire, activez `minirp://skills/example.minichat.roomstatus/Notifications` de l’extension et appelez `notifyStatus` ; l’extension envoie un message système à ChatAgent avec `api.Sessions.insertSystemMessage`. Pour une distribution, utilisez `api.Communications.chatSend` dans `Communications` pour avertir un chat et `api.Communications.sendMessage` dans `Communications` pour écrire à un Agent du même Room. L’exemple utilise la portée Room, de sorte que différents Chat d’un même Room lisent le même état du terminal.
5. L’agent appelle `api.OpenUI.show({skill: parseURL("minirp://skills/example.minichat.roomstatus/Status", "skill"), id: "station"})` et Android affiche une carte OpenUI. Quand l’état change, la carte ouverte est actualisée. Si on rouvre une conversation ancienne, la carte lit également l’état actuel depuis l’extension.

Déployez la trace de `report` pour voir le signalement et la valeur réellement enregistrée. Deux cartes en lecture seule les affichent. Les arguments et le résultat bruts restent copiables. Ces cartes reçoivent les données de cet appel ; voir [présentation des traces d’outils](skills-settings.md#topic-3).

Empaquetez les sources de l’exemple, signez le paquet et activez-le dans le scénario. Vous pouvez aussi demander à PresetAgent de lire ce guide, d’ouvrir ou de créer un brouillon dans le scénario actuel, de déboguer l’extension et de la publier à votre demande. Pour empaqueter à la main, voir le [guide de développement](packaging.md).

L’exemple utilise `manifest.library` et son `i18n` pour fournir en chinois simplifié les réglages, titres de carte et textes des compétences. Les erreurs de saisie d’état sont produites à l’exécution selon le `api.environment.locale` du rappel. Voir [localisation du manifeste et de l’exécution](runtime.md#topic-6).

<a id="topic-3"></a>

## Déclarer états et cartes

Dans `manifest.library`, la liste de premier niveau `stateEntries` déclare pour chaque entrée `key`, `scope`, `description`, `initial` et éventuellement `onChange`. `initial` est un objet JSON ; la valeur initiale se lit à la révision 0. La description indique aux agents ce que représente l’état et quand le consulter. Validez les changements dans le gestionnaire métier.

Chaque entrée de `cards` déclare `id`, `title`, `program` et éventuellement `state` et `labels`. Le champ `state` contient la chaîne `key` de l’entrée d’état. Le programme OpenUI Lang utilise `$line` pour référencer le champ `line` de la valeur de l’entrée. L’exemple utilise la [localisation de cartes](state.md#topic-4) pour fournir `$title` et `$labels.current`.

```json
{
  "stateEntries": [
    {"key":"station","scope":"room","description":"最新值班状态","initial":{"line":"尚无变化。"}}
  ],
  "cards": [
    {"id":"station","title":"值班状态","state":"station","program":"root = Col([Title(\"值班状态\", \"md\"), Text($line)])\n$line = \"尚无变化。\""}
  ]
}
```

Utilisez les composants pris en charge par le moteur de rendu. Les formulaires et boutons peuvent renvoyer le choix à l’agent avec l’action de poursuite de conversation d’OpenUI ; l’agent appelle ensuite les outils métier de l’extension. Le moteur gère l’état temporaire du formulaire ; l’extension confirme et persiste son état durable.

`skills[].stateEntries` et `skills[].cards` limitent les données et cartes accessibles. Après activation, utilisez `api.Skills.inspect` dans Code Mode pour obtenir `stateLibrary` en lecture seule et `cards`. Chaque entrée de `state` contient `value`, `revision`, `scope`, `description`. Modifiez l’état avec les méthodes exportées par `skills[].service`.

```ts
const info = await api.Skills.inspect({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })
await using db = await api.Library.read(info.stateLibrary)
return await db.get("state", "station")
```

<a id="topic-4"></a>

## Déboguer des cartes dans le brouillon

Une fois `PluginDev` activée dans le projet d’extension actif, PresetAgent peut effectuer seul sur Android le cycle suivant.

1. Ouvrez la Library en lecture seule de `(await api.Skills.inspect("OpenUI")).catalog`. Lisez `root` dans le magasin `catalog`, vérifiez `available` et cherchez les signatures des composants du moteur de rendu Android dans `text`.
2. Écrivez la carte dans le `manifest.library` du brouillon et prévisualisez la déclaration avec `api.OpenUI.preview({id})`. L’aperçu signe et charge le brouillon et renvoie le diagnostic OpenUI, les textes, les dimensions, les débordements horizontaux et les contrôles. Précisez `width` et `dark` pour tester différentes mises en page et les thèmes clair et sombre.
3. Passez comme `handler` la HookURL du gestionnaire du paquet, par exemple `parseURL("minirp://hooks/<owner>/<handler>", "hook")` avec les identifiants réels, et fournissez `event` pour exécuter le rappel du brouillon avant de préparer les données de test. Une conversation ordinaire utilise le même identifiant virtuel pour Chat et Room ; `ensemble: true` utilise deux identifiants distincts. Chaque aperçu part d’un stockage temporaire indépendant.
4. Relevez le libellé des contrôles dans l’aperçu et rejouez jusqu’à six étapes avec `steps`. Sans `value`, l’étape clique sur le contrôle ; pour les entrées natives modifiables directement, passez `value`. Vérifiez résultats, rendu et état après chaque étape. Une soumission de formulaire ou une ouverture de lien est enregistrée avec ses arguments pour examiner les données envoyées.
5. Les modèles acceptant les images peuvent passer `screenshot: true`. Après l’interaction, l’hôte capture la carte et joint le PNG à la requête suivante. Pour une carte longue, il capture le premier écran et le résultat contient `cropped`.
6. Localisez le projet d’extension actif avec `await api.Storage.getContainer("pluginDraft")`, obtenez la PathURL des sources avec `api.ContainerFS.getFile`, puis utilisez `api.Ripgrep.search` et `api.Ripgrep.replace` au besoin pour localiser, corriger et répéter les mêmes aperçus. Lorsqu’une publication est demandée, joignez un test d’Action exécutable seul à `pluginPublish`. Dans une conversation du scénario cible, affichez la carte avec la Skill correspondante et observez une interaction réelle. Voir [vérifier l’extension déployée](packaging.md#topic-6) pour les rôles et points d’entrée.

L’aperçu réutilise la WebView Android et les composants OpenUI du chat. Il fournit des résultats structurés hors ligne ; les images distantes et les fonds de carte nécessiteront le réseau en utilisation réelle. La WebUI de bureau ouvre l’aperçu interactif dans le navigateur.

<a id="topic-5"></a>

## Lire, modifier, suivre

- `await api.Storage.getLibrary("state", scope)` → `await api.Library.read(url)` → `await db.get("state", key)` → `{key,value,revision}`
- [`await edit.put("state", {revision,value}, key); await edit.finish()`](state.md)
- Le `onChange` facultatif utilise une Hook URL du paquet. L’événement contient `name:"state.changed"`, `key`, `scope`, `revision`, `value` et `previous`. Il est émis après la persistance. Rendez l’action idempotente et dédupliquez les effets externes selon les révisions déjà traitées ou un identifiant métier.
- `current()` lit le dernier état, ou `undefined` avant la première émission. `next()` attend une nouvelle valeur. `api.Hooks.stateFlow(field)` transmet l’état courant puis les mises à jour fusionnées. `api.Hooks.sharedFlow(field)` transmet les nouveaux événements, y compris les doublons. Pour recevoir les résultats entre les tours, passez un Flow pris en charge par l’hôte à `api.Communications.subscribeFlow({flow})` et conservez son `id` pour `unsubscribeFlow({id})`. La réouverture de la même session restaure l’abonnement. Un nouvel avis demande le réveil de l’agent, sous réserve des pauses et des autorisations.
- L’agent demande l’écriture via les outils métier de l’extension. Celle-ci valide les conditions et enregistre dans son propre stockage. La projection en base de session sert à lire et à s’abonner ; l’état de l’extension fait autorité.

<a id="topic-6"></a>

## Choisir la portée

| Portée | Données adaptées | Exemple |
| --- | --- | --- |
| `session` | État de travail privé d’un agent. | Indice recueilli par un personnage. |
| `room` | Données partagées par tous les Chat d’un Room à plusieurs personnages. En conversation ordinaire, équivaut à Chat. | État de la vanne dans une salle. |
| `chat` | Données propres à une conversation. | Journal d’enquête réservé au Chat de la passerelle. |
| `preset` | Configuration ou documentation commune à un scénario. | Liste des cartes disponibles. |

Dans une distribution, `api.environment.room` identifie le Room, `chat` le Chat courant dans ce Room, et `participant` le personnage actuel. La liste des salles peut avoir `room` sans `chat`. Les personnages parlent dans leurs Chat avec `api.Communications.chatSend` ; EnvAgent gère les membres avec la Library `chats`.

`current()` lit le dernier état, ou `undefined` avant la première émission. `next()` attend une nouvelle valeur. `api.Hooks.stateFlow(field)` transmet l’état courant puis les mises à jour fusionnées. `api.Hooks.sharedFlow(field)` transmet les nouveaux événements, y compris les doublons. Pour recevoir les résultats entre les tours, passez un Flow pris en charge par l’hôte à `api.Communications.subscribeFlow({flow})` et conservez son `id` pour `unsubscribeFlow({id})`. La réouverture de la même session restaure l’abonnement. Un nouvel avis demande le réveil de l’agent, sous réserve des pauses et des autorisations.

<a id="topic-7"></a>

## Concevoir une intégration maintenable

Nommez les événements selon leur sens métier, par exemple « relève confirmée » ou « indice vérifié ». Faites valider les données et permissions par l’outil déclencheur. Laissez dans la couche environnement les règles connues du seul EnvAgent. Dites au personnage quelles conséquences il doit connaître et leur provenance. Utilisez `api.Hooks.source<T>(service).ready.emit(value)` et des Assets signés pour échanger événements et contenu entre extensions. Associez les boutons aux opérations métier existantes pour que choix, présentation et appels d’agents suivent les mêmes règles.

Testez au minimum une mise à jour normale, une entrée répétée, des écritures simultanées, l’absence de Room, une même clé d’état dans deux Chat du même Room, le retrait de la portée de l’extension et la réouverture d’un ancien chat. Vérifiez l’état réel et le résultat visible ; un accusé de mise en file ne prouve pas l’exécution. Pour une distribution, testez deux Chat dans un même Room et un personnage appartenant à un seul des deux.

Les personnages se préparent en parallèle. Tant que le Room reste ouvert, les personnages traitent les messages de leurs scènes et peuvent déclencher des outils même si l’utilisateur change ou quitte la vue de scène. Déclarez dans le manifeste l’état partagé nécessaire à la préparation et à l’ouverture, ou initialisez-le de manière idempotente au premier appel d’un outil. `Hooks.onRoomLoaded` est livré de manière asynchrone après l’ouverture et convient aux opérations qui ne doivent commencer qu’alors. Gérez les conflits par révision ; les événements de début et de fin des personnages peuvent arriver dans des ordres différents.
