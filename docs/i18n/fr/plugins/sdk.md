# SDK MiniRP intégré pour les extensions

Toute opération qui prend du temps doit fournir une Promise donnant le résultat final. Par défaut, résolvez-la à la fin et rejetez-la en cas d’échec ou d’annulation. Si une tâche en arrière-plan renvoie un accusé de démarrage, proposez aussi une méthode d’attente par identifiant. Documentez l’annulation, les attentes répétées et les tâches déjà terminées. Utilisez les Hooks de progression pour le suivi sans imposer de sondage à l’agent.

Une opération mise en file renvoie `request`. Lisez `commandStatus` sur le Stub Sessions dans un appel distinct du plugin. Collectez les états avec `stateFlow` ou lisez le dernier état avec `current()`, puis filtrez sur `request`. Une commande et ses callbacks ne peuvent pas attendre leur propre file. La commande continue après la fermeture du flux.

Écrivez en TypeScript dans `index.ts` ou dans un module `index.mts`. Les outils de développement compilent le brouillon en JavaScript pour le débogage et la signature. Utilisez `.js` ou `.mjs` dans les imports relatifs. La vérification des types est une étape de développement distincte.

Récupérez ces fichiers dans l’application pour obtenir les types, un modèle de manifeste ou les utilitaires du SDK.

- [Déclarations TypeScript](minirp://assets/minirp.library/sdk-types)
- [Utilitaires JavaScript](minirp://assets/minirp.library/sdk-runtime)
- [Schéma JSON du manifeste](minirp://assets/minirp.library/schema)
- [Métadonnées du package SDK local](minirp://assets/minirp.library/sdk-package)

Si votre extension utilise les utilitaires, ouvrez l’Asset `sdk-runtime` et copiez ses octets dans `lib/minirp-sdk.mjs` au moyen des API autorisées ContainerFS et Assets. Depuis une entrée `.mjs`, importez les utilitaires de `./lib/minirp-sdk.mjs`. Le module intégré est autonome.

Pour vérifier les types localement, vous pouvez appeler `api.Assets.write` dans le conteneur obtenu avec `api.Storage.getContainer('workspace')`. Enregistrez `index.d.ts`, `index.js`, `manifest.schema.json` et `package.json` dans le même répertoire SDK du projet, en dehors du brouillon de l’extension.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · **Français** · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->
