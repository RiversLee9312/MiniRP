<a id="topic-1"></a>

# Monde et extensions

<!-- doc-languages -->
[简体中文](../../../presets/workflows.md) · [繁體中文](../../zh-TW/presets/workflows.md) · [English](../../en/presets/workflows.md) · [日本語](../../ja/presets/workflows.md) · [한국어](../../ko/presets/workflows.md) · [Español](../../es/presets/workflows.md) · **Français** · [Deutsch](../../de/presets/workflows.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Choisir l’ouverture d’une nouvelle conversation

Dans la page du scénario, décrivez l’ouverture à PresetAgent. Par exemple : « Dans une nouvelle conversation, accueille le joueur qui vient d’arriver comme le ferait l’aubergiste et donne-lui une piste à suivre. » PresetAgent enregistre les instructions dans `chat_agent.greeting_system_message`. Une chaîne vide les désactive. Ce champ accepte jusqu’à 16 000 caractères.

Sur Android, une ouverture configurée fait apparaître « Nouvelle conversation » sur l’accueil. À la création, ChatAgent reçoit les instructions dans un message système masqué et génère le message d’accueil visible. Dans une distribution, chaque personnage effectue une ouverture par Room. Il peut parler dans plusieurs groupes qu’il a rejoints ou garder le silence. La réouverture du Room reprend les séquences inachevées.

<a id="topic-3"></a>

Pour donner le même nom initial aux nouvelles conversations, demandez à PresetAgent, par exemple : « Chaque nouvelle salle doit d’abord se nommer Port ». Il l’enregistre dans `default_room_name`. Laisser ce champ vide conserve le nom automatique. EnvAgent pourra ensuite modifier le titre de la Room actuelle.

## Choisir la source de la date

Dans la conversation du scénario, indiquez à PresetAgent comment la date doit évoluer, par exemple : « Suis la date réelle » ou « Commence le 29 février 2032 et laisse l’extension avancer d’un jour à la fin de chaque scène ». PresetAgent utilise `date_mode` pour enregistrer la source et la date initiale des nouveaux Room.

- **Date réelle.** Suit le calendrier local de l’appareil. C’est le choix par défaut des nouveaux scénarios.
- **Date gérée par une extension.** Chaque Room conserve sa propre date. L’extension la lit et la modifie via la vue `worldDate` de la Library `sessions`. La fermeture puis la réouverture du Room, les branches, l’exportation et la réimportation de la sauvegarde préservent la chronologie correspondante. Les anciens scénarios gardent leur date simulée.

Pour un changement manuel, donnez la date à EnvAgent. Il règle le Room actuel avec le champ `sim_date` de la Library `world`, au format `YYYY-MM-DD`. En mode date réelle, ce réglage s’applique jusqu’au prochain changement de date local. EnvAgent détient la date du monde ; le `{date}` de ChatAgent indique toujours la date réelle. Une Skill d’extension ou EnvAgent peut communiquer la date du monde au personnage si nécessaire.

<a id="topic-4"></a>

## Faire réagir le monde aux actions

Un personnage peut déclencher une compétence d’extension. Celle-ci peut modifier un état, émettre un événement ou demander une mise à jour du monde à EnvAgent. EnvAgent détermine l’effet réel selon les règles et informe les personnages concernés par message système. On peut ainsi organiser des relèves, des enquêtes en équipe, la répartition de ressources, des énigmes, des bilans de compétition ou une liste de tâches commune.

Séparez de préférence les règles, l’état, les événements et l’interface. EnvAgent ou la logique explicite de l’extension peuvent appliquer les règles. Conservez l’état dans le stockage persistant de l’extension ; la carte d’état lit cette source unique. Un agent qui doit suivre cet état peut s’abonner à sa projection en base. Exemple complet dans le [guide d’intégration des extensions](../plugins/automation.md).

## Aider le joueur à comprendre les changements

Par exemple, après l’avancée d’une enquête, demandez à EnvAgent de publier dans le chat une carte OpenUI montrant l’indice découvert et les actions suivantes possibles. L’extension lit l’état que le joueur actuel peut voir, calcule les écarts et réutilise la mise en page. Envoyez seulement les champs modifiés au lieu de régénérer tout le panneau à chaque tour. N’affichez pas les notes du MJ, les indices privés d’autres groupes ni les issues non révélées.

Demandez à PresetAgent de contrôler d’abord la carte avec l’aperçu de brouillon, puis dans une petite salle de test avec la carte installée. Vérifiez surtout les écrans étroits, les grands caractères, la mise en page de droite à gauche, le texte accessible et la conservation de l’état après un changement de langue. Lors d’une action envoyée, revérifiez les droits et la version actuelle, et faites en sorte qu’un clic répété n’agisse qu’une fois. Si la nouvelle version de l’extension est indisponible, demandez à PresetAgent de rouvrir le brouillon du même projet et de corriger les problèmes un à un. Conservez le projet, la signature et la portée d’origine sans étendre celle-ci à d’autres scénarios.
