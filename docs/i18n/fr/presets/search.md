<a id="topic-1"></a>

# Recherche déléguée

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · **Français** · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Principe

Lorsque cette option est activée, le personnage confie ses recherches à un agent spécialisé. Cet agent consulte des pages Web réelles et rassemble, selon le scénario, les faits confirmés et les informations accessibles dans le monde. Il communique les résultats au personnage. Pour un arrêt des traversées dans un port fictif, par exemple, le personnage reçoit l’avis qu’il a pu trouver ; le joueur n’a pas à suivre chaque étape. Chaque personnage d’une distribution a sa session de recherche. Pour configurer un tel scénario, lisez aussi le cycle de vie des personnages, les relations avec les Chat et les conventions d’état des extensions dans la rubrique `rooms`.

Si l’option est désactivée, le personnage décide comment chercher, lire les pages et vérifier ses sources. Il assume aussi la cohérence entre recherches et cadre narratif. Les deux modes permettent la recherche Web ; l’option choisit qui cherche et organise les informations. L’accès effectif dépend du réseau et des services de recherche ou de récupération configurés.

Activez l’option pour préserver le point de vue du personnage, dévoiler le monde progressivement ou traiter une recherche complexe. Désactivez-la si le meneur doit vérifier lui-même une règle ou si la conversation exige peu de recherches. PresetAgent doit demander votre préférence avant d’écrire la configuration.

<a id="topic-3"></a>

### Répartir les instructions

- `templates/chat.library → template → root → instructions` décrit le comportement du personnage ou du meneur, sa façon de parler, les décisions qui lui reviennent et ses limites vis-à-vis du joueur.
- `templates/search.library → template → root → instructions` définit le périmètre des éléments de preuve, leur fiabilité et leur présentation. Précisez les sources accessibles en mode personnage unique, les points de vue et limites de chaque Chat pour une distribution, ou les différences entre règles, variantes et documents de scène pour le jeu sur table.
- `world.summary`, `world.rules`, `canon` et les stratégies de phase consignent les paramètres du monde. Si la recherche est déléguée, rédigez les instructions personnalisées du personnage de son point de vue. Placez les informations de coulisses dans la configuration du monde et de la recherche.
- Définissez d’abord l’expérience souhaitée, puis les personnages initiaux, les conversations et l’ouverture. PresetAgent peut en faire un bref récapitulatif final et attendre votre confirmation avant de terminer la création.
