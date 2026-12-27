<a id="topic-1"></a>

# Développer sa première extension

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · **Français** · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Développer dans un projet d’extension du scénario

Dans la conversation du scénario, indiquez à PresetAgent quelle extension vous souhaitez créer, réparer, mettre à jour ou désinstaller. PresetAgent utilise `PluginDev.projectList()` pour lister les brouillons du scénario actuel, `projectOpen({id})` pour ouvrir un brouillon existant, y compris un brouillon migré, et `projectCreate({name})` pour créer un brouillon indépendant. Seul PresetAgent peut utiliser `PluginDev`. Ne créez pas de sous-agents pour développer des extensions.

Supposons que vous vouliez qu’un personnage du scénario annonce son statut de garde. Commencez par vérifier qu’un appel avec « Relève terminée » entouré d’espaces renvoie « Relève terminée » sans espaces. Consultez le contrat, modifiez la source et testez cet appel. En cas de doute sur un champ ou un comportement, lisez le passage pertinent puis essayez une entrée.

1. **Consultez le contrat.** Dans l’`exec` de PresetAgent, exécutez `return (await api.Skills.list()).map(({url,name,active}) => ({url,name,active}))`. Vérifiez `PluginDev`, `Assets` et `Library`, puis activez ensemble les éléments inactifs avec l’outil de modèle séparé `activateSkill`, par exemple `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`. Avant de changer de projet, fermez tous les fichiers ouverts du brouillon actuel, puis ouvrez le suivant avec `projectOpen({id})`.
2. **Ouvrez les sources du projet d’extension actif.** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainer("pluginDraft")
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: await db.get("manifest", "root")}
   } finally { await fs.close(url) }
   ```

3. **Écrire le service.** Déclarez l’interface dans `index.ts`, documentez chaque méthode avec JSDoc, puis enregistrez l’implémentation. Consultez [Rédiger la description d’un Skill](skills-settings.md#skill-description) pour le résumé du manifeste.

   ```ts
   interface Reports {
       /** Supprimer les espaces en bordure et rejeter un rapport vide. */
       report(input: {line: string}): Promise<{line: string}>
   }
   const reports: Reports = {
       async report({line}) {
           line = line.trim()
           if (!line) throw new Error("Saisissez le statut de garde.")
           return {line}
       }
   }
   globalThis.services = {reports}
   ```

4. **Écrire le guide.** Créez le fichier avec `api.ContainerFS.getFile(container,"guide.library",{create:true})`, ouvrez-le et passez son AssetURL à la transaction ci-dessous. Créez le magasin uniquement pour un nouveau fichier. Modifiez un guide existant avec `readwrite` et `put`. Fermez ensuite le descripteur.

   ```js
   const file = await fs.getFile(container, "guide.library", {create:true})
   const url = await fs.open(file, ["read", "write"])
   try {
     await using edit = await api.Library.transform(url)
     if (edit.version === 0) await (await edit.upgrade(1)).createStore("documentation")
     await edit.put("documentation", {body: "Use report to submit a status line."}, "root")
     await edit.finish()
   } finally { await fs.close(url) }
   ```

5. **Déclarer l’export et les accès.** Ajoutez ces champs à `manifest/root` sans changer l’identité ni le point d’entrée, et remplacez `example.duty` par le nom du paquet du brouillon. L’exemple autorise les plugins du même groupe de confiance : l’appelant doit déclarer le même `groupId` dans son manifeste signé et utiliser le même certificat. Pour ChatAgent, ajoutez `"agents":["chat"]` à `access`.

   ```json
   {
     "groupId": "example.duty",
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"Reports", "description":"Transmettre le statut de garde.",
       "service":{ "type": "action", "href": "minirp://actions/example.duty/reports" },
       "documentation":{ "type": "asset", "href": "minirp://assets/example.duty/guide" },
       "access":{"plugins":["protected"]}
     }]
   }
   ```

6. **Vérifier l’extension installée.** Fermez les descripteurs avec `api.ContainerFS.close(url)`. `await (await api.Skills.open("PluginDev")).pluginDebug({})` vérifie la compilation, le manifeste, la documentation et le chargement du point d’entrée. Après autorisation explicite de l’utilisateur, appelez `pluginPublish` ; elle renvoie le descripteur de déploiement et `verification`. `verification.ok:false` signifie que l’installation a réussi mais que le contrôle après installation a échoué ; retestez la version installée actuelle avec `pluginVerify`. Appelez ensuite `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` depuis une extension autorisée. Appelez `report` sur le Stub avec un texte valide puis des espaces. Vérifiez qu’une extension signée avec un autre certificat ne peut ni découvrir ni appeler ce Skill. Voir [empaquetage et déploiement](packaging.md).

<a id="topic-3"></a>

## Consulter le manuel intégré

Le sujet `skills` de `api.Storage.getLibrary("manual")` présente les [exports et accès](foundations.md) et le [répertoire des Skills intégrés](host-skills.md). `schema` fournit le schéma du manifeste, `sdk-types` les déclarations TypeScript et `sdk` les utilitaires inclus. Les signatures et types figurent dans la Library de chaque Skill.

<a id="topic-5"></a>

## Développer et publier en TypeScript

Les nouveaux brouillons utilisent `index.ts` par défaut. Les scripts utilisent `.ts` et les modules `.mts`. Le débogage et la publication compilent en `.js` ou `.mjs` et ne réécrivent que le manifeste empaqueté. Utilisez l’extension finale dans les imports relatifs et `import type` pour les types. Le JavaScript d’une extension s’exécute dans son propre isolate V8. Le `exec` d’un agent utilise PsychoScript. Depuis la racine du dépôt, installez les dépendances du SDK et lancez séparément la vérification des types.

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### Partir d’un exemple

L’[exemple minimal TypeScript](../../../../examples/typed-actions/plugin/) comprend un service typé, un Hook et une Library de documentation. L’[exemple de flux](../../../../examples/stream-assets/plugin/) illustre une ressource dynamique et un abonnement statique.

<a id="topic-4"></a>

## JavaScript réparti sur plusieurs fichiers

Dans `index.mts`, importez `format.ts` avec `import {format} from "./format.js"`. Le paquet signé contient `index.mjs` et le module compilé. La casse compte. Enregistrez les services dans `globalThis.services` et les gestionnaires Hook privés dans `globalThis.handlers`. Pour exporter un Hook, déclarez un champ d’événement en lecture seule dans l’interface et configurez `access` dans le Skill. Voir [Extensions et Skills](foundations.md).

<a id="topic-7"></a>

## Utiliser des sous-agents pour des tâches indépendantes

Le développement d’extension se fait directement dans le projet d’extension actif de PresetAgent et n’utilise pas de sous-agents. Pour des travaux indépendants exécutables en parallèle, PresetAgent peut utiliser `subagentSpawn` dans `Subagents`. Le paramètre `template` est l’Asset URL autorisé d’un modèle SQLite Library ; le modèle intégré de l’agent temporaire est `minirp://assets/minirp.base/agent-temporary`. Les modèles ne fournissent que des instructions ; les sous-agents fonctionnent toujours avec les permissions `temporary` et ne peuvent obtenir le rôle de scénario, les projets d’extension ni `PluginDev`. Copilot utilise le rôle distinct `copilot`. Dans `agentTemplates`, les extensions déclarent les Assets publics `application/vnd.sqlite3` de leur paquet. Chaque modèle expose `role`, `name` et `instructions` dans `template/root`. L’ancien modèle `agent-plugin` et les anciens workers d’extension restent un historique en lecture seule et ne peuvent pas créer de sous-agents.

Toute opération qui prend du temps doit fournir une Promise donnant le résultat final. Par défaut, résolvez-la à la fin et rejetez-la en cas d’échec ou d’annulation. Les tâches d’arrière-plan ou longues utilisent le contrat Task unifié des Skill Action : renvoyez `Task<Controller>` ou `ValueTask<Controller, State>`, avec `task.controller.cancel()`, `task.watch()` renvoyant un `SharedFlow` et `task.readHistory({cursor?,limit?})`. `api.Outbox.listTasks()` renvoie le `Task[]` complet et `api.Outbox.getTask({id})` la même référence ; les State sont `ShellOutput`, `ExecOutput` ou `SubagentOutput`. L’Inbox ne livre que des notifications, pas le suivi des tâches. `kind` est un type de tâche enregistré et ouvert. Les seules opérations publiques d’Outbox sont `api.Outbox.listTasks()` et `api.Outbox.getTask({id})` ; `getTask({id})` renvoie la Task complète appelable (la même référence) sans intégrer d’état ni de tableau d’historique. Seules les tâches avec état fournissent `task.watch()` et `task.readHistory({cursor?,limit?})`, et les `items` de l’historique ainsi que le `SharedFlow` exposent le même type State. Documentez l’annulation, les attentes répétées et les tâches déjà terminées. Les Hooks de progression servent uniquement aux mises à jour. N’obligez jamais l’agent à interroger l’état en boucle.

Attendez les promesses dans le même `exec`. Utilisez `Promise.all` pour les opérations indépendantes. Les Skill Action utilisent le contrat Task unifié : `Task<Controller>` ou `ValueTask<Controller, State>`. Après avoir activé `Subagents`, `subagentSpawn` renvoie `ValueTask<SubagentController,SubagentOutput>`. Utilisez `task.watch()` pour obtenir un `SharedFlow`, `task.readHistory({cursor?,limit?})` pour l’historique et `task.controller.cancel()` pour demander l’annulation. `api.Outbox.listTasks()` renvoie le `Task[]` complet, y compris les tâches enregistrées par des extensions, et `api.Outbox.getTask({id})` renvoie la même référence. L’Inbox ne livre que des notifications ; elle ne sert pas au suivi parallèle des tâches. Seules les tâches avec état fournissent `task.watch()` et `task.readHistory({cursor?,limit?})` ; les `items` de l’historique et le `SharedFlow` exposent le même type State. Les messages ordinaires peuvent toujours arriver séparément.

```js
const workers = await api.Skills.open("Subagents")
const task = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-temporary"},
  name: "Calendar", message: "Read the notes and report three open questions. Do not modify any files."
})
const page = await task.readHistory()
const initial = page.items[0]
if (!initial) throw new Error("Subagent initial state is unavailable")
await api.Communications.sendMessage({to: initial.id, text: "Please include your sources."})
for await (const update of await task.watch()) {
  if (update.status !== "running") return update
}
```

`task.id` est l’identifiant d’exécution. Le premier `SubagentOutput.id` identifie le worker auquel envoyer des messages ; `SubagentOutput.run` est l’identifiant d’exécution. Vous pouvez aussi trouver l’identifiant du worker avec `subagentList`.

PresetAgent utilise `api.Storage.getContainer("preset")` pour accéder au conteneur. Lisez `catalog/root` dans `catalog.library` en lecture seule et stockez l’URL choisie dans `agentTemplates[role]` de l’enregistrement `preset/root` de `preset.library`. Le store `preset` de `preset.library` et le store `template` de `templates/<role>.library` sont de vraies versions de travail gérées par l’hôte et validées avec l’appel standard `api.Library.transform` ; lors de la modification d’un modèle, l’hôte enregistre une copie dans le préréglage courant, les validations réussies prennent effet au tour suivant et les diagnostics non publiés restent dans `db.diagnostic` pour poursuivre la réparation. PresetAgent lit la documentation intégrée avec `api.Storage.getLibrary("manual")` dans `Library`. `api.Outbox.getTask({id})` renvoie la même référence de tâche et `api.Outbox.listTasks()` la liste complète. Lisez la progression et les rapports avec `task.watch()` ou `task.readHistory({cursor?,limit?})` ; l’Inbox ne livre que des notifications, pas un suivi parallèle des tâches.

Envoyez les instructions complémentaires via `api.Communications.sendMessage` en indiquant l’identifiant du sous-agent dans `to`. Publiez dans le chat via le `chatSend` actuellement autorisé. Le paramètre facultatif `attachments` de `chatSend` et `sendMessage` est un tableau `AssetURL[]` autorisé, par exemple `[assetUrl]`, où chaque élément est un objet `{type:"asset",href:...}` et accorde un accès en lecture aux destinataires. Le corps `text` reste textuel. Utilisez `assetUrl.href` pour un lien Markdown dans ce corps.

Créez les fichiers directement dans le brouillon ouvert. Obtenez le conteneur avec `const container = await api.Storage.getContainer("pluginDraft")` et le PathURL avec `const file = await api.ContainerFS.getFile(container, path, {create:true})`. `const url = await api.ContainerFS.open(file, ["read","write"])` fournit l’AssetURL. Après l’écriture, fermez-le dans `finally` avec `await api.ContainerFS.close(url)`. Pour supprimer le fichier, passez le PathURL à `await api.ContainerFS.remove(file)`.

PresetAgent utilise l’espace de travail partagé du préréglage (`/workspace`) et les Assets autorisés, et peut lire ou créer les fichiers du brouillon dans le projet d’extension actif. `Curl` de l’hôte peut enregistrer des téléchargements comme Assets ; `search` et `openUrl` du Skill `Search` utilisent les services configurés et le navigateur local en secours.

La première installation se limite au préréglage courant. Les mises à jour conservent le périmètre configuré. Lorsque l’utilisateur demande la suppression, `pluginUninstall` retire l’extension installée et laisse le brouillon du projet modifiable.

## Reprendre les anciens projets

Les anciens workers `PluginAgent` et leurs traces restent un historique en lecture seule : ils ne peuvent plus recevoir de messages, reprendre, être archivés ni recréés, et l’ancien modèle `agent-plugin` est également retiré. À l’ouverture d’un scénario ou de sa liste de projets d’extension, l’hôte enregistre les brouillons reconnaissables des anciens projets d’extension comme copies en conservant leurs sources, le nom du paquet, le matériel de signature et l’enregistrement de déploiement existant, sans modifier le répertoire d’origine du worker. PresetAgent repère les entrées marquées `legacy: true` avec `PluginDev.projectList()` et ouvre le brouillon à réparer avec `projectOpen({id})`.

Le parcours de mise à niveau doit fonctionner avec l’extension cible entièrement désactivée. Vérifiez d’abord les sources, le nom du paquet, la signature et la portée du projet d’origine ; laissez l’ancien paquet désactivé et ne lancez jamais son ancienne entrée pour qu’il se migre lui-même. Conservez l’identité de paquet et le signataire d’origine ; s’il manque du matériel de signature, signalez-le au lieu de re-signer ou d’élargir les droits. Déboguez d’abord avec des données isolées, puis vérifiez les ressources et points d’entrée référencés ; après une interruption, contrôlez les opérations déjà appliquées avant de continuer. Voir [mettre à niveau les anciennes extensions](packaging.md#mettre-à-niveau-les-anciennes-extensions).
