<a id="topic-1"></a>

# Structure du dépôt

<!-- doc-languages -->
[简体中文](../../../project/layout.md) · [繁體中文](../../zh-TW/project/layout.md) · [English](../../en/project/layout.md) · [日本語](../../ja/project/layout.md) · [한국어](../../ko/project/layout.md) · [Español](../../es/project/layout.md) · **Français** · [Deutsch](../../de/project/layout.md)
<!-- /doc-languages -->

| Répertoire | Contenu |
| --- | --- |
| `src/MiniRP.Core` | HarnessCore en C# NativeAOT. Agents, protocoles des modèles, sessions versionnées, mémoire SQLite, validation des manifestes, Actions, Assets et files d’événements. |
| `src/MiniRP.Protocol` | Protocole et représentations JSON communs. |
| `src/MiniRP.Desktop` | Hôte de bureau pour la WebUI ASP.NET Core intégrée et adaptateurs de plateforme. ClearScript fournit V8. La plateforme gère HTTP, navigateur, fichiers et processus des outils. |
| `apps/desktop-web` | Interface de bureau React. Partage les commandes et les événements en flux. Lit les langues et icônes Android à la compilation. |
| `apps/android` | Projet Android Studio. Kotlin, Compose, Paging 3, JNI, Javet V8, OkHttp, sélecteurs système et WebView. |
| `tests/MiniRP.Core.Tests` | Tests de HarnessCore, des protocoles et des extensions de bout en bout. |
| `apps/android/app/src/androidTest` | Tests d’intégration de Compose UI, Paging et JNI. |
| `sdk/javascript` | Déclarations TypeScript, utilitaires d’URL et schéma de manifeste pour les extensions. |
| `sdk/MiniRP.Plugin.Tool` | Génération de certificats, empaquetage, signature et vérification. |
| `examples/stream-assets` | Exemple d’extension à signer et à exécuter. |
| `eng` | Points d’entrée des builds NativeAOT, bureau et Android. |
| `assets/branding` | Visuels de marque et sources des icônes. |

Gérez les déclarations de types dans `sdk/javascript/declarations/` et associez chaque type à un Skill dans `skill-types.mjs`. Après avoir modifié un contrat intégré, exécutez `npm run generate --prefix sdk/javascript` à la racine du dépôt pour mettre à jour `index.d.ts`, les entrées par Skill de `skill-types.json` et les projections C#. Vérifiez les contrats avec `npm run check --prefix sdk/javascript` et les tests de régression de Core.

Les agents partagent les sessions et outils de HarnessCore. L’interface échange commandes et événements JSON via l’ABI C. Les grandes ressources passent par un canal d’octets distinct. Le noyau analyse les déclarations d’extensions. Android et bureau fournissent V8 et les E/S.

Sous Android, ViewModel détient l’état observé par Compose selon le cycle de vie. Des clés stables de messages et de blocs Markdown ancrent la liste. Paging 3 charge le tiroir par lots depuis SQLite. Navigation Compose utilise des routes typées. AndroidX et Material 3 gèrent le geste de retour.

[.gitignore](../../../../.gitignore) exclut les données locales, pièces jointes, paquets d’extension, certificats et produits de compilation. Les sources du SDK et des exemples, les verrous de dépendances et la configuration de build sont versionnés.

Consultez la [migration de l’espace de travail](workspace-identifiers.md) pour les fichiers de salle, la conversion des anciens fichiers JSON et les sauvegardes. Les [parcours d’exécution](runtime.md) expliquent le chargement automatique des messages précédents dans Android et WebUI.
