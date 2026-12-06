<a id="topic-1"></a>

# Développer sa première extension

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · **Français** · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Premier brouillon confié à PluginAgent

Pour un mandat tel que « permettre aux personnages de signaler l’état du service », choisissez d’abord un résultat observable : saisir « relève effectuée » doit afficher ce texte sur la carte. Consultez la documentation, modifiez les sources et testez cette opération précise. En cas de doute sur un champ ou un comportement, lisez le passage d’origine et essayez une entrée.

1. **Consulter le contrat.** Appelez `activate_skill({"name":"plugin-docs"})`. Dès la requête suivante au modèle, `plugin_docs` est disponible. Cherchez par exemple les champs du manifeste avec `{"topic":"schema","query":"stateEntries","length":1000}` et les mises à jour d’état avec `{"topic":"state","query":"state.set","length":1000}`. Le `next_offset` renvoyé sert de `offset` à la lecture suivante. Conservez `topic` et omettez `query` pour poursuivre. `found:false` signale que le texte est introuvable ; changez de nom de champ ou de rubrique.
2. **Ouvrir les sources attribuées.** Activez `plugin-dev` et appelez `plugin_file_list({})`. Le brouillon contient déjà `manifest.json` et `index.js`. Le résultat indique une Asset URL par chemin dans le paquet. Activez `assets` et lisez le fichier avec `grep` en transmettant `url` sans modification, `pattern:"^"` et un petit `limit`. Utilisez ensuite `text_edit` pour remplacer le `old_string` lu par `new_string`. Conservez `id`, `packageName` et `presetId` attribués par l’hôte. Le débogage et la publication lisent toujours la dernière version des Assets associés.
3. **Essayer une Action.** C’est un gestionnaire identifié par une URL. Intégrez les deux champs de manifeste ci-dessous dans le `manifest.json` du brouillon, en conservant les champs d’identité et d’entrée. Remplacez `<packageName>` par le nom de votre paquet. `agents` autorise ChatAgent à activer la compétence ; `parameters` décrit les arguments de l’outil.

   ```json
   {
     "actions": { "handlers": { "report": "report" } },
     "skills": [{
       "name": "duty",
       "description": "报告值班状态",
       "agents": ["chat"],
       "tools": [{
         "name": "report",
         "description": "提交一条值班状态",
         "parameters": {
           "type": "object",
           "properties": { "line": { "type": "string" } },
           "required": ["line"]
         },
         "handler": "minirp://actions/<packageName>/hooks/report"
       }]
     }]
   }
   ```

   Dans le `index.js` du nouveau brouillon, ajoutez le gestionnaire après le `globalThis.handlers = {};` existant.

   ```js
   globalThis.handlers.report = function (event) {
       const line = String(event.arguments?.line ?? "").trim();
       if (!line) throw new Error("请填写值班状态");
       return { line };
   };
   ```

   Activez `plugin-dev` et appelez `plugin_debug`. Dans l’URL suivante, remplacez `<packageName>` par le nom du paquet lu ; `report` correspond à la clé du manifeste.

   ```json
   {
     "handler": "minirp://actions/<packageName>/hooks/report",
     "event": { "arguments": { "line": " 已交班 " } }
   }
   ```

   Le résultat attendu est `{"ok":true,"result":{"line":"已交班"}}`. Remplacez l’entrée par une espace : vous devriez obtenir « 请填写值班状态 » (saisissez l’état du service). Corrigez selon le résultat ou l’erreur et réessayez la même entrée. Avec `{}` seul, l’outil se contente de charger le script. Pour le contrat d’appel en chat réel, consultez `topic:"api", query:"skill.tool"`.
4. **Relier la fonctionnalité.** L’exemple doit maintenant conserver l’état et afficher une carte. Consultez `topic:"automation", query:"声明状态和卡片"` pour les déclarations et le rendu. Trouvez les composants avec `plugin_card_catalog`, puis passez à `plugin_card_preview` sur Android le `id` de la carte, le `handler` et l’`event` de test. Vérifiez que le texte rendu contient la valeur enregistrée. Pour un contrôle interactif, rejouez une étape avec le nom renvoyé et vérifiez les paramètres et le résultat. Voir [déboguer des cartes dans le brouillon](automation.md#topic-4).
5. **Retester après déploiement.** Si le mandat prévoit un déploiement, passez à `plugin_publish` les `handler` et `event` testés, ainsi que `expected_result_json: "{\"line\":\"已交班\"}"`. L’hôte vérifie avec la même entrée le brouillon signé et la version installée. Contrôlez le `verification` renvoyé, l’activation et la portée, puis testez le point d’entrée réel. Indiquez à PresetAgent le personnage ou l’écran, l’entrée et le résultat attendu. Voir [vérifier l’extension déployée](packaging.md#topic-6).

<a id="topic-3"></a>

### Consulter la documentation intégrée par tâche

- `development` contient ce guide ainsi que l’empaquetage, l’installation et le débogage. Dans `api`, cherchez par nom de méthode ou d’événement les permissions, paramètres et retours. `schema` contient le JSON Schema du manifeste livré avec l’hôte.
- Dans `assets`, recherchez `query:"## Assets"` pour accéder aux déclarations de ressources, permissions et méthodes de lecture.
- `state` décrit les portées, révisions et cartes. `automation` relie plusieurs agents par des compétences, événements, états et cartes, et explique l’aperçu des cartes sur Android.
- Pour des arguments ou résultats structurés adaptés à une présentation visuelle, consultez `topic:"api", query:"工具轨迹展示"` pour déclarer des cartes en lecture seule et tester le repli sur les données brutes.
- `preset` décrit les rôles, la recherche et les workflows du scénario. Pour les seules salles à plusieurs personnages ou la recherche déléguée, consultez respectivement `rooms` ou `search`.

<a id="topic-4"></a>

## JavaScript en plusieurs fichiers

Dans `manifest.json`, définissez `"entry": "index.mjs"` puis importez les fichiers du paquet par chemin relatif. L’exemple déclare dans `actions.handlers` l’association `"report": "report"` ; l’entrée enregistre la fonction du même nom dans `globalThis.handlers`.

`index.mjs`

```javascript
import { formatStatus } from "./lib/status.js";

globalThis.handlers = {
    report(event) {
        return formatStatus(event.arguments?.line);
    },
};
```

`lib/status.js`

```javascript
export function formatStatus(line) {
    return { line: String(line ?? "").trim() };
}
```

PluginAgent crée ces deux fichiers avec `create_asset`, choisit `text/javascript` et utilise `plugin_file_add` pour les associer respectivement à `index.mjs` et `lib/status.js`. Après modification de l’entrée du manifeste, appelez `plugin_debug` avec `handler: "minirp://actions/<packageName>/hooks/report"` et `event: {"arguments":{"line":" 已交班 "}}` et vérifiez que le champ `line` renvoyé vaut `已交班`. Pour migrer un ancien brouillon, ne dissociez son ancienne entrée qu’après avoir validé la nouvelle. Après publication, vérifiez `verification` avec la même entrée.

Les chemins sont relatifs au fichier contenant `import`. Utilisez `./` ou `../`, respectez la casse et précisez l’extension `.js` ou `.mjs`. Incluez tous les modules dans le même paquet signé. Pour les anciennes versions de MiniRP, continuez de publier un seul point d’entrée `.js`.

<a id="topic-5"></a>

## Développer une extension en local

La signature et l’empaquetage nécessitent le [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0), à la version indiquée dans [global.json](../../../../global.json). Pour JavaScript seul, un éditeur et ce SDK suffisent. Pour TypeScript ou des modules tiers, installez aussi [Node.js LTS](https://nodejs.org/) et le bundler de votre choix. Sur Android, les extensions nécessitent Android 10 ou ultérieur. L’édition de bureau interactive respecte le même contrat d’API V8.

Activez la vérification des types JavaScript dans l’éditeur ou ajoutez le [SDK JavaScript](../../../../sdk/javascript/) aux dépendances de l’espace de travail. Il fournit les déclarations TypeScript, des utilitaires URL, des [utilitaires de localisation à l’exécution](runtime.md#topic-7) et le schéma du manifeste. Distribuez le manifeste, le point d’entrée, les modules internes et les ressources déclarées. Gardez TypeScript, la configuration npm et les répertoires de dépendances hors du paquet.

<a id="topic-6"></a>

## Partir d’un exemple

L’[exemple Stream assets](../../../../examples/stream-assets/plugin/) contient un point d’entrée prêt à empaqueter, une ressource dynamique, des sources d’événements, un abonné et une page de réglages pilotée par une ressource. L’entrée enregistre les fonctions sur l’objet global. L’hôte résout la déclaration via l’Actions URL et appelle la fonction sous le nom exporté associé.

    globalThis.handlers = {
        async run(event, api) {
            const resource = await api.assets.open(api.assets.url("sample"));
            let size = 0;
            for await (const chunk of resource.body) size += chunk.byteLength;
            return { size };
        }
    };

Pour vérifier statiquement les types avec le SDK, placez le JSDoc suivant en tête du fichier. Adaptez le chemin relatif à l’emplacement du SDK utilisé par votre projet.

    /** @typedef {import("../../../sdk/javascript/index.js").MiniRPApi} MiniRPApi */
    /** @type {import("../../../sdk/javascript/index.js").Handler} */
    async function run(event, api) {
        return { chat: api.environment.chat ?? null };
    }
    globalThis.handlers = { run };

Pour empaqueter TypeScript ou des dépendances npm, ciblez ECMAScript 2022 au format IIFE et affectez l’entrée à `globalThis.handlers`. Par exemple, exécutez la commande suivante dans le répertoire de l’extension après avoir installé esbuild.

    npx esbuild src/index.ts --bundle --format=iife --target=es2022 --outfile=plugin/index.js

L’hôte charge uniquement l’entrée JavaScript du manifeste. Pour les modèles, le réseau, les fichiers ou la persistance de l’hôte, utilisez les points d’entrée correspondants de l’[API des extensions](README.md).

<a id="topic-7"></a>

## Déléguer le développement dans un scénario

Dans la conversation du scénario, décrivez le point d’entrée voulu, le résultat visible et le déploiement souhaité. PresetAgent utilise `subagent` pour déléguer, suivre les projets existants, attendre les résultats et archiver. Chaque projet a son PluginAgent, qui consulte la documentation, modifie les sources, débogue et déploie. Les sources, l’identité de signature, la conversation et la mémoire persistent avec le scénario et peuvent être restaurées depuis sa sauvegarde. Pour consulter lui-même les rôles du scénario, la recherche ou les salles à plusieurs personnages, PresetAgent peut activer `preset-docs` et appeler `preset_docs`.

`subagent_wait` renvoie l’état à cet instant. Si PluginAgent termine ou échoue plus tard, son résultat ou son erreur est livré comme message système au PresetAgent du scénario. Pendant un tour actif, la notification interrompt la génération par steer et le tour reprend. Une fois le tour terminé, un nouveau tour se lance automatiquement pour le scénario courant. Si un autre scénario est ouvert, la notification attend la réouverture du premier. Les résultats déjà renvoyés par `subagent_wait` et traités sont dédupliqués.

Après une longue interruption de la connexion au modèle, la tâche passe à `interrupted`. Lorsque la connexion revient, PresetAgent peut utiliser `subagent_send` pour envoyer la suite au même identifiant de PluginAgent. Le brouillon, la session et l’historique des outils déjà exécutés sont conservés.

Pour ajouter un fichier, activez `assets` et utilisez `create_asset` pour écrire le nouveau contenu avec `text`, ou `source_url` pour copier une ressource existante. Utilisez ensuite `plugin_file_add` pour associer le `url` renvoyé au chemin relatif `path` du paquet. Cela permet de rendre un Asset temporaire persistant. Pour dissocier un fichier, appelez `plugin_file_remove` avec `url` et `path`. L’Asset original est conservé.

PresetAgent et PluginAgent d’un même scénario peuvent échanger des Asset URL et partagent le `/workspace` du conteneur. PresetAgent peut consulter en lecture seule un Asset de brouillon reçu et proposer des corrections d’après son utilisation réelle. Le PluginAgent d’origine modifie alors les fichiers associés et reteste. Avec la compétence `curl` de l’hôte, PluginAgent peut enregistrer un téléchargement comme Asset ; avec `search` il peut appeler `search` et `open_url` pour utiliser les services de recherche et de récupération configurés et le repli sur le navigateur local.

Le premier déploiement limite la portée au scénario courant. Les mises à jour gardent la portée configurée. Si le mandat demande une désinstallation, `plugin_uninstall` retire l’extension installée ; le brouillon du projet reste modifiable.

## Développer avec le SDK intégré

Dans l’application, `plugin-dev` permet de modifier, déboguer et publier un plugin JavaScript. La rubrique `sdk` de `plugin_docs` fournit les types, les fonctions auxiliaires et le schéma du manifeste. Associez `minirp://assets/minirp.library/sdk-runtime` à `lib/minirp-sdk.mjs` avec `plugin_file_add`, puis importez-le depuis le point d’entrée `.mjs`. Pour vérifier les types dans le conteneur, copiez le SDK dans le dossier de développement avec `export_asset`.
