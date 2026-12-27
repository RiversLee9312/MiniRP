<a id="topic-1"></a>

# Scénarios

<!-- doc-languages -->
[简体中文](../../../presets/README.md) · [繁體中文](../../zh-TW/presets/README.md) · [English](../../en/presets/README.md) · [日本語](../../ja/presets/README.md) · [한국어](../../ko/presets/README.md) · [Español](../../es/presets/README.md) · **Français** · [Deutsch](../../de/presets/README.md)
<!-- /doc-languages -->

Après « Créer un scénario », PresetAgent vous demande à quoi vous aimeriez jouer. Proposez une idée, une scène d’ouverture ou quelques règles déjà établies. Il précise avec vous le mode de conversation et vos préférences de recherche avant d’enregistrer le nom, le monde, les personnages, les conversations initiales et les instructions des agents.

- [Modes de conversation et salles](modes.md) compare le mode personnage unique, les distributions de personnages et le jeu sur table.
- [Recherche web](search.md) explique l’interrupteur de recherche du scénario, la consultation unifiée et le point de vue du personnage.
- [Monde et extensions](workflows.md) associe conversations, événements, règles et cartes d’état pour construire une expérience complète.

- [Créer un scénario avec le joueur](preset-creation.md)

- [Écrire des dialogues naturels pour le jeu de rôle](roleplay-dialogue.md)

## Importer et mettre à niveau

Lors de l’import d’une carte de personnage, vérifiez d’abord son ouverture et sa voix. Confiez la narration, les décisions du MJ et le monde caché à EnvAgent. Pour une troupe importée avec Copilot, répartissez les scènes et les portées de communication entre plusieurs Chat d’une même Room afin que chaque personnage conserve sa mémoire dans chacune.

Les anciens formats de sauvegarde sont migrés automatiquement au démarrage. Si le scénario doit encore être contrôlé, choisissez « Mettre à niveau le scénario » pour ouvrir l’éditeur. Une invite modifiable préremplit le champ vide et les brouillons existants sont conservés. Après l’envoi, PresetAgent vérifie les modèles et les dépendances, ouvre les brouillons concernés et les répare en conservant l’identité du paquet, le signataire, la portée et l’enregistrement du déploiement d’origine. Les anciens workers `PluginAgent` restent accessibles dans l’historique en lecture seule. Ne commencez de nouvelles conversations qu’après validation. Si des ressources ou du matériel de signature manquent, conservez l’ancien projet et les sauvegardes, fournissez les sources manquantes et ne collez jamais de secrets dans le chat.
