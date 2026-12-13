<a id="topic-1"></a>

# Développer sa première extension

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · **Français** · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Premier brouillon confié à PluginAgent

Supposons que PresetAgent vous demande de faire annoncer son statut de garde à un personnage. Commencez par vérifier qu’un appel avec « Relève terminée » entouré d’espaces renvoie « Relève terminée » sans espaces. Consultez le contrat, modifiez la source et testez cet appel.

1. **Consulter le contrat.** Activez `library`. À la requête suivante, utilisez `exec` pour appeler `skills.library.read_manual`. Cherchez par exemple les champs du manifeste avec `{"topic":"schema","query":"stateEntries","length":1000}` et les mises à jour d’état avec `{"topic":"state","query":"state.library","length":1000}`. Le `next_offset` renvoyé sert de `offset` à la lecture suivante. Conservez `topic` et omettez `query` pour poursuivre. `found:false` signale que le texte est introuvable ; changez de nom de champ ou de rubrique.
2. **Ouvrez les sources affectées.** `plugin-dev` + `assets` + `library`

   ```js
   const container = await skills["plugin-dev"].getContainer({})
   const fs = skills.containerFS
   const { files } = await fs.entries({container})
   const file = await fs.getFile({container, path:"manifest.library"})
   const url = await fs.open({file})
   const {results:[manifest]} = await skills.library.transaction({url, store:"manifest", operations:[{op:"get",key:"root"}]})
   await fs.close({url})
   return {files,manifest}
   ```

3. **Écrire le service.** Déclarez l’interface dans `index.ts`, documentez chaque méthode avec JSDoc, puis enregistrez l’implémentation.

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

4. **Écrire le guide.** Créez le fichier avec `containerFS.getFile({container,path:"guide.library",create:true})`, ouvrez-le et passez son AssetURL à la transaction ci-dessous. Créez le magasin uniquement pour un nouveau fichier. Modifiez un guide existant avec `readwrite` et `put`. Fermez ensuite le descripteur.

   ```js
   await skills.library.transaction({
       url, store:"documentation", mode:"versionchange", version:1,
       operations:[{op:"createStore"}, {op:"put", key:"root", value:{
           body:"Utiliser report pour transmettre un statut. Par exemple, {line:' Relève terminée '} renvoie {line:'Relève terminée'}."
       }}]
   })
   ```

5. **Déclarer l’export et les accès.** Ajoutez ces champs à `manifest/root` sans modifier l’identité ni le point d’entrée. Remplacez `example.duty` par le `packageName` du brouillon. L’exemple autorise les extensions signées avec le même certificat. Pour autoriser ChatAgent, ajoutez `"agents":["chat"]` à `access`.

   ```json
   {
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"Transmettre le statut de garde.",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["same-signer"]}
     }]
   }
   ```

6. **Vérifier l’extension installée.** Fermez les descripteurs avec `skills.containerFS.close({container,path:"."})`. `plugin_debug({})` vérifie la compilation, le manifeste, la documentation et le chargement du point d’entrée. Après publication, appelez `api.skills.open<Reports>("minirp://skills/example.duty/duty")` depuis une extension autorisée. Appelez `report` sur le Stub avec un texte valide puis des espaces. Vérifiez qu’une extension signée avec un autre certificat ne peut ni découvrir ni appeler ce Skill. Voir [empaquetage et déploiement](packaging.md).

<a id="topic-3"></a>

## Consulter le manuel intégré

Le sujet `skills` de `read_manual` présente les [exports et accès](foundations.md) et le [répertoire des Skills intégrés](host-skills.md). `schema` fournit le schéma du manifeste, `sdk-types` les déclarations TypeScript et `sdk` les utilitaires inclus. Les signatures et types figurent dans la Library de chaque Skill.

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

PresetAgent utilise `subagent_spawn` dans `subagents`. Le paramètre `template` est l’Asset URL d’un modèle SQLite Library. Les agents intégrés utilisent les mêmes enregistrements. Le rôle détermine les permissions et le nom ou les instructions ne les élargissent pas. Copilot a le rôle `copilot`. Déclarez dans `agentTemplates` les Assets publics `application/vnd.sqlite3` du paquet. Chaque modèle expose `role`, `name` et `instructions` dans `template/root`. Le modèle de développement intégré est `minirp://assets/minirp.base/agent-plugin`.

PresetAgent utilise `skills["preset-editing"].getContainer({})` pour accéder au conteneur. Lisez `catalog/root` dans `catalog.library` et stockez l’URL choisie dans `agentTemplates[role]` de l’enregistrement `preset/root` de `preset.library`. En modifiant `template/root` dans `templates/<role>.library`, l’hôte enregistre une copie dans le préréglage courant. Les deux agents lisent `read_manual` dans `library`. Le rapport final arrive dans la boîte de réception de l’agent parent.

Envoyez des instructions complémentaires avec `send_message`, en passant l’ID du sous-agent dans `to`. Publiez un message avec `chat_send`. `attachments` accepte les Asset URLs autorisés et accorde la lecture aux destinataires.

Pour ajouter un fichier, utilisez `create_asset` puis `skills.containerFS.getFile({container,path,create:true,source})` pour obtenir un FileURL. `open({file})` renvoie l’AssetURL. Après utilisation, appelez `close({url})`. `remove({file})` supprime le fichier du brouillon et préserve l’Asset source.

PresetAgent et PluginAgent partagent des Asset URLs et `/workspace` dans le même préréglage. PresetAgent peut lire les Assets reçus et proposer des changements. Le PluginAgent d’origine modifie et reteste son projet. `curl` peut enregistrer des téléchargements. `search` et `open_url` du Skill `search` utilisent les services configurés et le navigateur local en secours.

La première installation se limite au préréglage courant. Les mises à jour conservent le périmètre configuré. `plugin_uninstall` retire le paquet installé et laisse le brouillon modifiable.
