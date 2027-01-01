# SDK MiniRP intégré pour les extensions

Toute opération qui prend du temps doit fournir une Promise donnant le résultat final. Par défaut, résolvez-la à la fin et rejetez-la en cas d’échec ou d’annulation. Si une tâche en arrière-plan renvoie un accusé de démarrage, proposez aussi une méthode d’attente par identifiant. Documentez l’annulation, les attentes répétées et les tâches déjà terminées. Utilisez les Hooks de progression pour le suivi sans imposer de sondage à l’agent.

Queued operations return `request`. Use `api.Sessions.watchCommand({request})` to observe progress, `waitCommand({request})` for the terminal result, and `cancelCommand({request})` to request cancellation. Workspace command callbacks cannot wait on their own queue. The command can continue after collection or waiting ends.

Écrivez en TypeScript dans `index.ts` ou dans un module `index.mts`. Les outils de développement compilent le brouillon en JavaScript pour le débogage et la signature. Utilisez `.js` ou `.mjs` dans les imports relatifs. La vérification des types est une étape de développement distincte.

Consultez `await api.Skills.inspect("CodeMode")` pour les types communs du SDK ou indiquez le nom d’un Skill autorisé. Recherchez l’entrée dans `exportedTypes` ou `importedTypes` par sa clé complète `package.Skill.Type`.
- [Utilitaires JavaScript](minirp://assets/minirp.library/sdk-runtime)
- [Schéma JSON du manifeste](minirp://assets/minirp.library/schema)
- [Métadonnées du package SDK local](minirp://assets/minirp.library/sdk-package)

Si votre extension utilise les utilitaires, ouvrez l’Asset `sdk-runtime` et copiez ses octets dans `lib/minirp-sdk.mjs` au moyen des API autorisées ContainerFS et Assets. Depuis une entrée `.mjs`, importez les utilitaires de `./lib/minirp-sdk.mjs`. Le module intégré est autonome.

Pour vérifier les types localement, vous pouvez appeler `api.Assets.openWrite` dans le conteneur obtenu avec `api.Storage.getContainerAssetURL('workspace', {})`. Enregistrez `index.js`, `manifest.schema.json` et `package.json` dans le même répertoire SDK du projet, en dehors du brouillon de l’extension.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · **Français** · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->
