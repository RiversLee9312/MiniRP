<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · [English](../../en/plugins/harness.md) · [日本語](../../ja/plugins/harness.md) · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · **Français** · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

Toutes les fonctions renvoient une Promise. Les identifiants de cible facultatifs proviennent par défaut de `environment` ; l’appel est rejeté si le contexte requis manque. Les lectures utilisent `offset` (à partir de 0) et `limit` (30 par défaut, de 1 à 100). Les messages ont la forme `{role,agent,text}`. Seuls les messages utilisateur, assistant et système sont renvoyés, dans la limite de 8192 unités UTF-16 par texte.

Preset, Room et Chat utilisent des UUID standard en minuscules, par exemple `7844467a-14ae-48eb-8ef7-9c34d21b484d`. En conversation ordinaire, Room et Chat partagent un UUID. Dans une distribution, le Room et chacun de ses Chat ont leur propre UUID. Obtenez les identifiants effectifs depuis Environment ou les API de liste. La fonction `workspaceId(value)` du SDK valide les valeurs enregistrées ou reçues de l’extérieur. Les API refusent les anciens identifiants courts ; les noms lisibles servent à l’affichage et au choix de l’utilisateur.

| API | Permission | Paramètres et résultat |
| --- | --- | --- |
| `harness.listPresets` | `harness.read` | `{offset?,limit?}` → `[{id,name}]`。 |
| `harness.listChats` | `harness.read` | `{preset?,room?,offset?,limit?}` → liste des conversations d’un scénario ordinaire ou `[{id,name,members}]` dans le Room d’une distribution. `members` contient les identifiants de personnages. |
| `harness.getPreset` | `harness.read` | `{preset?}` → configuration JSON du scénario. |
| `harness.readChat` | `harness.read` | `{preset?,room?,chat?,offset?,limit?}` → `{id,room,preset,name,messages}`. Les messages d’une distribution peuvent inclure `participant` et `speaker`. |
| `harness.listRooms` | `harness.read` | `{preset?,offset?,limit?}` → liste des Room du scénario `[{id,name}]`. En mode ordinaire, Room et Chat partagent un identifiant. |
| `harness.readRoom` | `harness.read` | `{preset?,room?,offset?,limit?}` → `{id,preset,name,chats}`, où `chats` est la liste des Chat de ce Room. |
| `harness.getWorldDate` | `harness.read` | `{preset?,room?}` → `{mode,date}`. `mode` vaut `real` ou `plugin` ; `date` vaut `YYYY-MM-DD`. |
| `harness.setWorldDate` | `harness.write` | `{preset?,room?,date}` → `{queued:true,request}`. La cible est le Room ouvert et le scénario utilise le mode de date `plugin`. |
| `harness.readSession` | `harness.read` | `{preset?,room?,chat?,agent?,id?,participant?,offset?,limit?}` → messages visibles dans le contexte actuel de l’agent désigné. Pour les sessions Chat/Search d’une distribution, indiquez le Room et l’identifiant de personnage `participant`. Fetch et les agents temporaires acceptent un identifiant de tâche ; seul le propriétaire accède aux sessions temporaires. |
| `harness.getSessionInfo()` | `harness.read` | Si le rappel est associé à une session de modèle, renvoie `{model,provider,contextWindow,usedTokens,remainingTokens}`. En l’absence de session dont le contexte a été calculé, renvoie `null`. |
| `harness.createChat` | `harness.write` | `{preset?}` → crée et sélectionne une conversation dans un scénario ordinaire. |
| `harness.createRoom` | `harness.write` | `{preset?}` → crée un Room dans un scénario à plusieurs personnages et initialise les personnages et Chat selon le scénario. EnvAgent peut créer, modifier et archiver les groupes du Room. |
| `harness.createPreset` | `harness.write` | `{name?}` → crée un brouillon de scénario. Le nom par défaut est utilisé si celui-ci est omis. PresetAgent termine la configuration à l’ouverture. |
| `harness.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → envoie un message et demande une réponse au modèle. Choix d’agent : `chat`, `env` ou `preset`. EnvAgent décide d’avancer selon la demande et les règles. Les anciennes extensions peuvent encore utiliser `stage:true` pour suggérer une progression. Pour envoyer à `chat` dans une distribution, indiquez le Room ou reprenez celui de l’événement. Les pièces jointes doivent être autorisées pour l’appel courant. |
| `harness.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`. Met un message en file dans la boîte de réception de l’Agent du salon actif. En mode distribution, il est livré aux personnages présents et activés dans le Chat choisi. Le flux du modèle est interrompu s’il est actif. Les outils déjà lancés peuvent se terminer. PresetAgent doit être en train de générer. |
| `harness.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → insère un message système pendant la génération ordinaire et renvoie `{accepted:true}`. Au repos, le message est mis en file pour inscription dans l’historique. Pour écrire à `chat` dans une distribution, utilisez `participant` pour un personnage ou `room` pour la salle. |
| `harness.renameChat` | `harness.write` | `{room?,chat?,name}` → modifie le titre d’un Chat ordinaire ou du Chat désigné d’un Room à plusieurs personnages. |
| `harness.renameRoom` | `harness.write` | `{room?,name}` → modifie manuellement le titre du Room. |
| `harness.generateTitle` | `harness.write` | `{chat?}` → demande à EnvAgent de renommer la salle actuelle avec l’outil `set_room_title` de `world-state`. |
| `harness.setSearchMode` | `harness.write` | `{chat?,enabled}` → modifie l’activation de la recherche déléguée pour le scénario actuel. |
| `harness.setPrompt` | `harness.write` | `{chat?,agent?,text}` → enregistre l’invite système de l’agent, limitée à 16 000 caractères. Prend aussi en charge `search`, `fetch` et `title`. |
| `harness.branchChat` | `harness.write` | `{chat?,block}` → crée une branche depuis l’identifiant d’un message utilisateur muni d’un point de contrôle, puis rejoue ce message. |
| `harness.createTemporarySession` | `harness.write` | `{}` → `{id}`. Crée en mémoire une session avec le modèle de Chat actuel, sans l’ajouter à la liste. Limite totale de 16 par hôte. |
| `harness.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`. Exécute dans la session temporaire de l’extension en conservant les échanges antérieurs de cette session. |
| `harness.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`. Libère la session ; cet identifiant devient inutilisable. |
| `harness.generate` | `model` | `{text,system?}` → `{text}`. Génération indépendante avec le modèle de Chat, limitée à 384 tokens en sortie, sans session ni outils. |

Une écriture renvoie généralement `{queued:true,request}`, qui confirme la mise en file dans l’espace de travail. Vérifiez l’exécution via l’événement hôte correspondant ou une relecture. Un message ordinaire est limité à 64 000 caractères. Envoyer un message de rôle système lance une génération ; insérer un message système au repos l’ajoute seulement à l’historique.

<a id="topic-3"></a>

### Faire évoluer une salle à plusieurs personnages

Dans un événement narratif du Room, utilisez `harness.send` pour donner une consigne à EnvAgent. Il peut consulter les groupes et leurs membres, créer un groupe, remplacer des membres ou archiver les groupes qui sortent de l’intrigue. L’extension décrit les faits survenus et le groupe à modifier. Vérifiez le résultat avec `harness.listChats`. Les groupes archivés restent dans la sauvegarde du Room ; la liste active et la lecture ordinaire des conversations ne prennent que les groupes actifs.

```js
async function closeStation(event, api) {
  return api.harness.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

Pour suspendre ou réintégrer un personnage, l’extension guide EnvAgent avec ce même `harness.send`. La Skill `ensemble-management` offre `disable_chat_agent({ participant })` et `enable_chat_agent({ participant, message? })`. Les outils renvoient de façon asynchrone `accepted`, `requested` et le `lifecycle` actuel. La désactivation exige `enabled` et l’activation exige `disabled`. Les demandes répétées, les demandes pendant une transition et les états invalides produisent immédiatement une erreur d’outil. Avec `inspect_chats`, consultez le `lifecycle` du personnage (`enabled`, `stopping`, `disabled` ou `starting`). Cet état est enregistré avec le Room. L’extension détermine les conditions narratives, le déclenchement et l’interaction.

- À la désactivation, l’hôte cesse d’accepter des tâches de réponse et regroupe les messages en cours et en attente dans une notification système. Si un tour est actif, il la livre par steer. Le personnage décide de traiter ou d’abandonner ces messages. La désactivation devient effective après confirmation par la Skill temporaire `chat-agent-lifecycle` et son outil `confirm_chat_agent_stopped`. Les échanges publics et privés conservent leurs limites de visibilité.
- À la réactivation, le personnage confirme par `confirm_chat_agent_enabled` de la même Skill. Le tour se termine et la Skill temporaire est retirée. L’hôte consigne la notification de réactivation dans la session avec le `message` facultatif d’EnvAgent et accepte de nouveaux messages dans une file de réponses vide. Appartenances aux groupes, messages privés et historique sont conservés.

`getSessionInfo()` n’accepte pas de cible. Il renvoie un instantané de la session qui a déclenché le rappel, par exemple le Hook d’un appel d’outil ou d’un tour de modèle. `model` est l’identifiant du modèle et `provider` celui du fournisseur configuré dans l’hôte. `contextWindow` est la fenêtre complète ; `usedTokens` reprend l’estimation de compression du contexte et se calibre sur l’usage en entrée fourni par le fournisseur. `remainingTokens` vaut la fenêtre moins l’usage courant, avec un minimum de 0, sans déduire la réserve de sortie.

Chaque Room conserve sa date. Avant de faire avancer la date d’un événement, lisez la date actuelle puis soumettez la modification. Confirmez sa prise en compte avec `world.changed` et ses champs `calendar` et `request`.

```js
async function finishScene({ nextDate }, api) {
  const { mode, date } = await api.harness.getWorldDate();
  if (mode === "plugin" && date !== nextDate) {
    return api.harness.setWorldDate({ date: nextDate });
  }
  return { date };
}
```
