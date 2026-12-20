<a id="topic-1"></a>

# Développer sa première extension

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · **Français** · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Premier brouillon confié à PluginAgent

Supposons que PresetAgent vous demande de faire annoncer son statut de garde à un personnage. Commencez par vérifier qu’un appel avec « Relève terminée » entouré d’espaces renvoie « Relève terminée » sans espaces. Consultez le contrat, modifiez la source et testez cet appel.

1. **Consultez le contrat.** Activez `Library`, puis ouvrez `api.Storage.getLibrary("manual")` dans le prochain `exec`. Lisez les sujets nécessaires dans le magasin `topics`, par exemple `schema`, `state` ou `development`.
2. **Ouvrez les sources affectées.** `PluginDev` + `Assets` + `Library`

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

6. **Vérifier l’extension installée.** Fermez les descripteurs avec `api.ContainerFS.close(url)`. `await (await api.Skills.open("PluginDev")).pluginDebug({})` vérifie la compilation, le manifeste, la documentation et le chargement du point d’entrée. Après publication, appelez `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` depuis une extension autorisée. Appelez `report` sur le Stub avec un texte valide puis des espaces. Vérifiez qu’une extension signée avec un autre certificat ne peut ni découvrir ni appeler ce Skill. Voir [empaquetage et déploiement](packaging.md).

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

## Déléguer le développement dans un préréglage

PresetAgent utilise `subagentSpawn` dans `Subagents`. Le paramètre `template` est l’Asset URL d’un modèle SQLite Library. Les agents intégrés utilisent les mêmes enregistrements. Le rôle détermine les permissions et le nom ou les instructions ne les élargissent pas. Copilot a le rôle `copilot`. Déclarez dans `agentTemplates` les Assets publics `application/vnd.sqlite3` du paquet. Chaque modèle expose `role`, `name` et `instructions` dans `template/root`. Le modèle de développement intégré est `minirp://assets/minirp.base/agent-plugin`.

Toute opération qui prend du temps doit fournir une Promise donnant le résultat final. Par défaut, résolvez-la à la fin et rejetez-la en cas d’échec ou d’annulation. Si une tâche en arrière-plan renvoie un accusé de démarrage, proposez aussi une méthode d’attente par identifiant. Documentez l’annulation, les attentes répétées et les tâches déjà terminées. Utilisez les Hooks de progression pour le suivi sans imposer de sondage à l’agent.

Attendez les promesses dans le même `exec`. Utilisez `Promise.all` pour les opérations indépendantes. Après avoir activé `Subagents`, passez le `run` de `subagentSpawn` à `watchRun({run})`. Le Flow restitue le rapport final enregistré, y compris à la réouverture de la même session, puis se termine. Arrêter la collecte libère le lecteur. Utilisez `cancelRun({run})` pour annuler le travail. Les messages ordinaires peuvent arriver séparément.

```js
const workers = await api.Skills.open("Subagents")
const { run } = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-plugin"},
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const update of workers.watchRun({run})) {
  if (update.status !== "running") return update
}
```

PresetAgent utilise `api.Storage.getContainer("preset")` pour accéder au conteneur. Lisez `catalog/root` dans `catalog.library` et stockez l’URL choisie dans `agentTemplates[role]` de l’enregistrement `preset/root` de `preset.library`. En modifiant `template/root` dans `templates/<role>.library`, l’hôte enregistre une copie dans le préréglage courant. Les deux agents lisent `api.Storage.getLibrary("manual")` dans `Library`. L’agent parent peut recevoir le rapport final dans sa boîte de réception via `api.Communications.subscribeFlow({flow: workers.watchRun({run})})`.

Envoyez les instructions complémentaires via `api.Communications.sendMessage` en indiquant l’identifiant du sous-agent dans `to`. Publiez dans le chat via le `chatSend` actuellement autorisé. Le paramètre facultatif `attachments` de `chatSend` et `sendMessage` est un tableau `AssetURL[]` autorisé, par exemple `[assetUrl]`, où chaque élément est un objet `{type:"asset",href:...}` et accorde un accès en lecture aux destinataires. Le corps `text` reste textuel. Utilisez `assetUrl.href` pour un lien Markdown dans ce corps.

Pour ajouter un fichier, utilisez `api.Storage.getContainer("session") → api.ContainerFS.getFile(root, path, {create:true}) → api.ContainerFS.open(file, ["read","write"])` puis `api.ContainerFS.getFile(container,path,{create:true}) → api.ContainerFS.open(file,["read","write"]) → (await api.Assets.openRead(source)).body.pipeTo(await api.Assets.openWrite(url))` pour obtenir un PathURL. `api.ContainerFS.open(file,["read","write"])` renvoie l’AssetURL. Après utilisation, appelez `api.ContainerFS.close(url)`. `api.ContainerFS.remove(file)` supprime le fichier du brouillon et préserve l’Asset source.

PresetAgent et PluginAgent partagent des Asset URLs et `/workspace` dans le même préréglage. PresetAgent peut lire les Assets reçus et proposer des changements. Le PluginAgent d’origine modifie et reteste son projet. `Curl` peut enregistrer des téléchargements. `realSearch` et `openUrl` du Skill `SearchFull` utilisent les services configurés et le navigateur local en secours.

La première installation se limite au préréglage courant. Les mises à jour conservent le périmètre configuré. `pluginUninstall` retire le paquet installé et laisse le brouillon modifiable.
