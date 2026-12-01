<a id="topic-1"></a>

# Base de données et état structuré

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · **Français** · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## DB

La persistance repose sur SQLite. Une extension ne peut ouvrir que ses partitions `session`, `room`, `chat` ou `preset` ; `session` est la valeur par défaut. Toutes les méthodes requièrent `db`. Une clé est une chaîne de 1 à 500 caractères. Les écritures et remplacements sont limités à 256 Ki unités UTF-16. Utilisez `revision` pour éviter d’écraser les modifications validées par un autre appel.

| API | Paramètres et résultat |
| --- | --- |
| `db.get` | `{scope?,key,start?,length?}` → `{missing:true}` si absent, sinon `{key,revision,content,total_chars,start,next_offset}`. `length` vaut 12 000 par défaut et 64 000 au maximum ; `next_offset:null` marque la fin. |
| `db.put` | `{scope?,key,content,expected_revision?}` → `{key,revision,total_chars}`. Une clé existante exige la révision courante. À la création, vous pouvez passer `0`. |
| `db.patch` | `{scope?,key,old_string,new_string,replace_all?,expected_revision?}` → `{key,revision,total_chars}`. Par défaut, `old_string` doit être unique ; rejet en cas d’absence ou de concurrence. |
| `db.delete` | `{scope?,key,expected_revision}` → `{deleted:true,key}`。 |
| `db.list` | `{scope?,prefix?,after?,limit?,notes_only?}` → `{entries,next_after}`. `entries` contient `key,revision,chars,snippet` ; passez le `next_after` de la page précédente comme `after` pour la suivante. |
| `db.search` | `{scope?,query,match?,prefix?,offset?,limit?,newest_first?,notes_only?}` → `{matches,next_offset,algorithm}`. `match` accepte `all`, `keys` ou `content`, via SQLite FTS5 trigram ou une recherche littérale. |

Pour `db.list` et `db.search`, `limit` vaut 30 par défaut, de 1 à 200. `notes_only` permet d’exclure les enregistrements commençant par un trait de soulignement.
<a id="topic-3"></a>

## État structuré et cartes

`api.environment` peut indiquer `session`, `chat`, `room`, `preset`, `agent` et, dans une distribution, `participant`. Sans l’objet correspondant, le champ peut être absent ou valoir `null`. L’API de base et l’état structuré prennent en charge `session`, `room`, `chat` et `preset`. Dans une conversation ordinaire, `room` et `chat` désignent la même portée. Dans une distribution, la portée Room englobe tous ses Chat et l’hôte isole chaque portée Chat par Room puis par Chat.

| API | Paramètres et résultat |
| --- | --- |
| `state.get` | `{key}` → `{key,scope,value,revision}`. Lit uniquement les entrées déclarées par cette extension pour lesquelles le contexte courant existe. |
| `state.set` | `{key,value,expected_revision}` → même résultat. La révision doit correspondre ; `value` est un objet JSON limité à 32 768 caractères. |
| `stateEntries[].onChange` | Après enregistrement, envoie `{name:"state.changed",key,scope,value,previous,revision}` au Hook du paquet. Une valeur identique conserve la révision. |
| `skills[].stateEntries` | Autorise les rôles indiqués à lire les entrées déclarées du paquet. L’outil de lecture généré renvoie `db_key` pour `db_read` et `db_watch`. Les outils métier de l’extension gèrent les modifications. |
| `skills[].cards` | Autorise les rôles indiqués à référencer les cartes déclarées du paquet. L’état lié est lu dans la portée courante. |

Une entrée déclarant `onChange` réserve une place pour la notification avant l’écriture SQLite. Si la file est pleine, `state.set` renvoie une erreur ; valeur et révision restent intactes. L’appelant peut réessayer plus tard avec la révision courante.

Pour les champs, exemples de programmes, abonnements et déduplication d’événements, voir le [guide d’intégration des extensions](automation.md).

<a id="topic-4"></a>

### Localisation des cartes

Déclarez dans `cards[].labels` les textes à traduire. Une carte peut déclarer 1 à 48 clés. Chaque clé commence par une lettre anglaise et contient jusqu’à 48 lettres anglaises, chiffres ou traits de soulignement. Chaque texte est limité à 240 caractères.

```json
{
  "cards": [{
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
  }],
  "i18n": {
    "locales": {
      "zh-Hans": {
        "/cards/0/title": "值班状态",
        "/cards/0/labels/current": "最新上报"
      },
      "zh-Hant": {
        "/cards/0/title": "值班狀態",
        "/cards/0/labels/current": "最新回報"
      }
    }
  }
}
```

Une carte déclarant `labels` reçoit automatiquement `$labels`, `$title` et `$locale`. Évitez ces trois clés dans l’état lié. À l’ouverture ou au changement de langue, l’hôte résout de nouveau les textes selon les [règles de localisation du manifeste](runtime.md#topic-6), avec le même état sauvegardé et le même programme signé. Les saisies utilisateur, rapports et autres champs de données gardent leur texte d’origine. Les [cartes de trace](skills-settings.md#topic-3) peuvent aussi utiliser cette déclaration.

Pour produire du contenu dépendant de la langue dans un gestionnaire, utilisez `defineI18n` du SDK. Par exemple, un outil peut ajouter une traduction à son résultat et la carte l’utiliser avec `$data`. Calculez le texte selon la langue de chaque rappel. Placez dans `cards[].labels` les libellés autonomes qui doivent suivre immédiatement un changement de langue d’interface.
