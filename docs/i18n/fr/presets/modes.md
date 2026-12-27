<a id="topic-1"></a>

# Modes de conversation et salles

## Jeu automatique avec Copilot

Dans l’éditeur de préréglages, demandez à PresetAgent d’activer Copilot. `copilot` définit `enabled` et, si besoin, `player_prompt` pour préciser le personnage du joueur, ce qu’il sait et son objectif initial. Copilot fonctionne dans les salles à une discussion et en mode ensemble.

Copilot suit l’objectif du joueur. Lors d’une décision qui change le cours de l’histoire, il se met en pause et affiche les choix au-dessus du champ de saisie. Sélectionnez un choix ou saisissez votre propre réponse. Le reste du temps, ce champ transmet des directives privées à Copilot. Copilot confirme votre message ou votre choix en quelques mots et vous tient au courant quand il examine un indice, change de scène ou fait avancer le récit. Les messages courts laissent le récit se poursuivre. Les réponses longues vous donnent le temps de lire.

En mode ensemble, Copilot suit les règles du groupe lorsqu’il rejoint ou quitte une scène. Une fenêtre flottante affiche sa scène pendant que vous consultez d’autres discussions. Touchez-la pour ouvrir Copilot. Le retour restaure la page précédente. En mode manuel, rejoignez la discussion en bas et quittez-la avec l’icône de sortie en haut. Une note peut être ajoutée via Plus d’options.

<!-- doc-languages -->
[简体中文](../../../presets/modes.md) · [繁體中文](../../zh-TW/presets/modes.md) · [English](../../en/presets/modes.md) · [日本語](../../ja/presets/modes.md) · [한국어](../../ko/presets/modes.md) · [Español](../../es/presets/modes.md) · **Français** · [Deutsch](../../de/presets/modes.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Choisir un mode de conversation

| Mode | Ce que vous voyez | Répartition des rôles |
| --- | --- | --- |
| Personnage unique et monde évolutif | Vous discutez avec un personnage tandis que le monde autour de lui évolue. | ChatAgent incarne le personnage ; EnvAgent gère les faits confirmés et leurs évolutions. Les recherches respectent les limites de ce que le personnage peut savoir. |
| Distribution de personnages et monde évolutif | Ouvrez une salle et choisissez une conversation. Un personnage peut participer à plusieurs conversations d’une même salle. | Chaque personnage a sa session et sa mémoire. EnvAgent gère les conversations et leurs membres dans la salle. Les participants reçoivent chaque message sous forme de message système précisant sa provenance. |
| Jeu de rôle sur table | Vous parlez avec le meneur de jeu. Il décrit les scènes, explique les règles et détermine les conséquences ; vous décidez comment agir. | ChatAgent mène la partie et EnvAgent gère le monde. Pour un jet de dés, le meneur peut appeler une extension de règles activée ou demander le résultat au joueur. La recherche privilégie les règles et les documents de contexte, en distinguant règles d’origine et variantes. |

Les scénarios à plusieurs personnages ont une structure différente des scénarios ordinaires. Pour passer d’une structure à l’autre, créez un nouveau scénario. Le mode personnage unique et le jeu sur table utilisent tous deux la structure ordinaire.

<a id="topic-3"></a>

## Personnages et état d’un scénario à plusieurs personnages

Une salle à plusieurs personnages exige au moins deux personnages et un Chat. PresetAgent définit pour chacun un `id` stable, un nom affiché, une motivation et un point de vue, puis affecte les identifiants des membres à chaque Chat. L’application attribue un UUID distinct au nouveau Room et à chacun de ses Chat. Par défaut, prévoyez quelques Chat partagés par scène. Un personnage peut apparaître dans plusieurs scènes : dans un restaurant de nuit, le patron peut participer à la cuisine et à la salle, les clients seulement à la salle.

**Chaque personnage du Room possède son propre ChatAgent.** La salle prépare en parallèle les personnages. Tant que l’utilisateur reste dans le Room, chacun reçoit les messages des scènes auxquelles il participe et décide quand agir, parler ou attendre. Les personnages continuent à travailler pendant les changements de scène et le retour à la vue générale de la salle. Ils prennent la parole dans les Chat rejoints via `api.Communications.chatSend`. EnvAgent gère le monde et les appartenances, et informe les intéressés par Chat ou message privé.

Le paramètre facultatif `attachments` de `chatSend` et `sendMessage` est un tableau `AssetURL[]` autorisé, par exemple `[assetUrl]`, où chaque élément est un objet `{type:"asset",href:...}` et accorde un accès en lecture aux destinataires. Le corps `text` reste textuel. Utilisez `assetUrl.href` pour un lien Markdown dans ce corps.

La session, la mémoire et l’état des compétences d’un personnage sont identifiés par le **Room et l’identifiant du personnage**. À la réouverture d’un Room, chacun reprend sa session persistante. Un nouveau Room part des définitions initiales du scénario. Les messages conservent leur provenance et leur expéditeur et sont transmis aux personnages autorisés. Un personnage pourra raconter plus tard ce qu’il a vu ; le scénario doit préciser quand cela est permis et avec quelles conséquences.

Un nouveau Room ouvre après la préparation et l’ouverture de tous les personnages. Chacun choisit quand signaler sa progression avec `api.RoomLoading.roomProgress`. Il indique son maximum une fois le chargement terminé, y compris l’ouverture prévue par le scénario. S’il existe des instructions d’ouverture, chacun effectue une ouverture au niveau de la salle, consulte ses conversations de groupe avec la Library `chats`, puis utilise `api.Communications.chatSend` pour parler dans zéro, une ou plusieurs d’entre elles. Les messages suivants indiquent leur provenance ; chacun reste libre de choisir où parler. Le manifeste d’une extension peut déclarer une progression maximale pour chaque personnage. [Déclaration de progression](../plugins/runtime.md#topic-5)

EnvAgent crée les conversations de groupe, modifie leurs membres et archive celles qui quittent l’intrigue au moyen de la Library `chats`. L’archive conserve les messages et les traces d’exécution. Le groupe quitte la liste active et les réponses en attente déclenchées par ce groupe sont arrêtées. Si l’utilisateur consultait cette conversation, il revient à la vue générale du Room. [Guider EnvAgent par une extension](../plugins/harness.md#topic-3)

Dans la vue générale du Room sur WebUI ou Android, ouvrez « Plus → Conversations de groupe archivées » pour consulter l’historique en lecture seule. Revenez ensuite à la liste des archives.

La salle affiche ensemble les conversations de groupe et les conversations privées, chacune dans son groupe. Activez le mode professionnel dans Réglages → Apparence et comportement pour afficher le bouton de bascule et les raccourcis de sélection des modèles.

PresetAgent active les conversations privées avec `ensemble.private_chat_group` dans `preset.library`. `name` nomme le groupe et `prompt` explique aux personnages comment utiliser le canal et qui peut lire les messages. Utilisez `null` pour le désactiver. Les conversations existantes conservent leur ID et leur historique. Le personnage défini dans `ensemble.player` utilise le même ID d’agent en jeu manuel et avec Copilot.

PresetAgent renseigne dans `preset.library` le champ `ensemble.loading_messages` avec 3 à 6 phrases qui défilent. Écrivez dans la langue de l’utilisateur. Chaque phrase évoque une seule image brève, à partir de noms de lieux, de scènes ordinaires, de sons ou d’objets du monde. Évitez les secrets, les événements futurs et les progrès de chargement fictifs. Pour une station spatiale : « Une rangée de balises défile devant le hublot. » « À l’entrée de la soute, le tableau porte encore la feuille de quart d’hier soir. » L’interface affiche la progression réelle.

Lors de la conception, PresetAgent précise d’abord à qui appartient chaque état, qui peut le modifier et le voir, et comment le synchroniser.

- **État du Room.** Consignez les faits partagés, les étapes des missions et les événements publics. L’état `room` de l’extension du scénario fait autorité ; les personnages habilités le confirment et le modifient au moyen des outils métier de l’extension. Définissez les valeurs initiales des nouveaux Room et les conditions de progression de la scène.
- **État et messages du Chat.** Ils portent les accords propres au Chat, les indices locaux et les échanges entre membres. Utilisez l’état `chat` de l’extension pour les données à lire sous forme structurée. Les personnages envoient leurs messages à leurs Chat avec `api.Communications.chatSend` ; EnvAgent cible les destinataires avec `api.Communications.chatSend`. Distinguez les canaux homonymes par un identifiant de Chat stable.

Dans PresetAgent, donnez un nom aux interventions d’EnvAgent, par exemple Meneur de jeu, Narrateur ou État de la partie. `env_agent.chat_identity` enregistre ce nom dans `env_agent.chat_identity`. EnvAgent peut ensuite publier sous ce nom avec `api.Communications.chatSend` dans les Chats ordinaires et publics d’une distribution. Effacez le nom pour désactiver la fonction, désactivée sur les anciens préréglages. Elle sert à mener un jeu sur table, à montrer l’état ou à faire avancer l’histoire. Les instructions de chaque Agent définissent son rôle.
- **Informations privées des personnages.** Conservez-les dans leur session, leurs messages privés ou un état d’extension explicitement limité au personnage. Un secret de Chat reste dans le périmètre de ce Chat. La portée Preset convient aux règles et aux modèles de départ communs aux Room.
- **Synchronisation.** L’extension valide et enregistre la nouvelle révision, puis publie un message de Chat indiquant sa provenance aux personnages concernés. Les destinataires peuvent lire l’état structuré ou s’y abonner via la Skill de l’extension et vérifier les faits importants sur la révision courante avant d’agir. Donnez un identifiant stable aux événements susceptibles d’être rejoués. Détectez les écritures concurrentes grâce aux révisions ; en cas de conflit, relisez avant de décider.

Demandez à PresetAgent de mettre en place l’état partagé avec `PluginDev`. Précisez le nom de l’extension, les champs de l’état, les portées, les droits de lecture et d’écriture, les événements et les scénarios de test. Avec au moins deux Chat dans le même Room, vérifiez qu’un membre commun retrouve l’état, qu’un non-membre ne voit pas l’information locale et qu’un événement répété n’est validé qu’une fois. Testez ensuite la restauration à la réouverture et l’isolation de deux Room. Voir le [guide d’intégration des extensions](../plugins/automation.md).
