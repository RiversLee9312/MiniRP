<a id="topic-1"></a>

# Recherche web

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · **Français** · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Fonctionnement de la recherche web

Le booléen `search_enabled` est l’unique interrupteur de recherche web du scénario et vaut true par défaut. Activé, il permet aux personnages du chat, à EnvAgent et à PresetAgent d’utiliser la Skill unifiée `Search` pour interroger de vraies pages web. Ils partagent la même configuration et le même cache de recherche et de récupération au lieu de déléguer à un agent de recherche distinct. Désactivé, la Skill `Search`, `search` et `openUrl` ne sont plus disponibles ; les caches existants restent lisibles pour la Room ou le scénario et redeviennent utilisables une fois l’option réactivée.

La recherche interroge uniquement l’API configurée (DeepSeek, Tavily, Exa ou Brave Search), puis essaie l’API sans clé de Mwmbl si le fournisseur n’est pas configuré ou échoue. L’hôte ne réécrit pas la requête et n’utilise jamais le navigateur local pour piloter un moteur de recherche. `search({query, limit?})` renvoie des enregistrements complets ; `limit` est le nombre maximal de résultats (1–50, 8 par défaut) et moins peuvent être renvoyés : Tavily et Brave Search renvoient au plus 20 résultats par requête. Les résultats et le corps des pages sont écrits dans la Library `searchCache` en lecture seule et dans des Assets gérés ; les Agents et plugins ne peuvent pas écrire directement dans le cache.

`openUrl({url, backend?})` lit le Markdown d’une page. La valeur par défaut `auto` réutilise d’abord le cache, puis suit la politique de l’hôte en appelant l’API de récupération configurée (DeepSeek, Tavily ou Exa) ; elle ne bascule vers le navigateur local sans modèle que si l’API échoue, renvoie un texte vide ou signale explicitement une troncature. `backend` sélectionne explicitement `api`, `local` ou `api_then_local`. Le navigateur local exécute le JavaScript de la page et capture le contenu complet ; aucun modèle ne clique, ne fait défiler, ne pilote de moteur de recherche ni n’invente le texte. La capture locale attend un temps borné que le DOM du corps et les cadres intégrés de même origine se stabilisent ; les cadres illisibles sont marqués `partial` et les attentes expirées `unknown`, jamais `complete`. L’application de bureau utilise des profils de navigateur isolés pour la récupération locale des pages ; Android ne fournit actuellement aucun profil de navigateur isolé, la récupération automatique utilise donc uniquement l’API et rejette `local` explicite. La capture locale de bureau utilise Defuddle 0.19.13 pour supprimer le bruit des gabarits et conserver les tableaux GFM, les liens absolus et les articles longs complets ; le corps des cadres intégrés de même origine est ajouté à la fin du résultat.

Lors de la création d’un scénario, PresetAgent demande si la recherche web est autorisée et enregistre le choix dans le champ booléen `search_enabled` de `preset.library`. Un choix ou une autorisation explicite est appliqué directement ; sinon, il demande. Les anciens scénarios `agentic_search` autorisaient la recherche pour true comme pour false : leur lecture les migre vers `search_enabled = true` en conservant une copie de sauvegarde du fichier d’origine.

<a id="topic-3"></a>

### Périmètre et configuration

- `templates/chat.library → template → root → instructions` définit le comportement, la voix, les décisions et les limites du personnage ou du maître de jeu face au joueur.
- Les résultats et les pages sont des preuves externes. Consignez le monde dans `world.summary`, `world.rules`, `canon` et les politiques d’étape. Écrivez les instructions du chat du point de vue du personnage et gardez les éléments hors scène dans la configuration du monde et du scénario.
- `search_enabled` est l’unique interrupteur de recherche web et s’applique à tout le scénario, pas séparément à certains rôles ou modes de jeu. Le désactiver laisse les caches existants lisibles ; le réactiver rétablit la recherche.
