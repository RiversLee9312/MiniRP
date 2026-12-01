<a id="topic-1"></a>

# Développement d’extensions

<!-- doc-languages -->
[简体中文](../../../plugins/README.md) · [繁體中文](../../zh-TW/plugins/README.md) · [English](../../en/plugins/README.md) · [日本語](../../ja/plugins/README.md) · [한국어](../../ko/plugins/README.md) · [Español](../../es/plugins/README.md) · **Français** · [Deutsch](../../de/plugins/README.md)
<!-- /doc-languages -->

Dans la conversation du scénario, demandez à PresetAgent de déléguer la création d’une extension. Au [premier brouillon](getting-started.md#topic-2), PluginAgent suit un exemple d’état de service pour consulter la documentation, éditer les fichiers et tester une Action. Dans votre propre éditeur, commencez par [l’environnement local et les exemples](getting-started.md#topic-5).

Pour relier agents, états et cartes, consultez l’[exemple d’intégration complet](automation.md). Si vous avez déjà le code, consultez [empaquetage, installation et débogage](packaging.md). Après publication, [vérifiez l’extension depuis un point d’entrée réel](packaging.md#topic-6).

<a id="topic-2"></a>

## Référence de l’API

- [Exécution, manifeste et événements](runtime.md) décrit l’ordre d’exécution, les permissions et les événements de l’hôte.
- [Localisation](runtime.md#topic-6) traite des traductions du manifeste, de la langue d’appel et des textes à l’exécution.
- [Actions, Assets et entrées-sorties](actions-assets.md) couvre les événements entre extensions, les ressources par blocs, le réseau et la sélection de fichiers.
- [API Harness](harness.md) décrit les scénarios, conversations, salles, sessions de personnages et requêtes au modèle.
- [Base de données et état structuré](state.md) couvre les portées, révisions, projections en lecture seule et cartes OpenUI.
- [Compétences et réglages](skills-settings.md) couvre les outils des agents, les résultats Asset et les déclarations de réglages.

[Types du SDK](../../../../sdk/javascript/index.d.ts) · [Schéma du manifeste](../../../../sdk/javascript/manifest.schema.json) · [Conception de scénarios](../presets/README.md)
