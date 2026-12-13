<a id="topic-1"></a>

# Base de données et état structuré

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · **Français** · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Library

```ts
const volume = await api.storage.plugin()
const file = await api.containerFS.getFile(volume, "settings.library")
const asset = await api.containerFS.open(file, ["read"])
try {
    const db = await api.library.open(asset)
    try {
        const flag = await db.transaction("settings", "readonly",
            tx => tx.objectStore("settings").get("flag"))
    } finally { await db.close() }
} finally { await api.containerFS.close(asset) }
```

Après une mise à jour avec la même identité de paquet et le même certificat de signature, `storage.plugin(scope)` migre les données de l’ancienne API `db` au premier accès. Ouvrez `data.library` avec `containerFS`. Le magasin `entries` conserve les clés d’origine et chaque enregistrement contient `content`, `revision` et `updatedAt`. La bibliothèque reste modifiable. L’hôte vérifie la migration et conserve l’ancienne base pour un retour arrière.

<a id="topic-3"></a>

## État structuré et cartes

`api.environment` peut indiquer `session`, `chat`, `room`, `preset`, `agent` et, dans une distribution, `participant`. Sans l’objet correspondant, le champ peut être absent ou valoir `null`. L’API de base et l’état structuré prennent en charge `session`, `room`, `chat` et `preset`. Dans une conversation ordinaire, `room` et `chat` désignent la même portée. Dans une distribution, la portée Room englobe tous ses Chat et l’hôte isole chaque portée Chat par Room puis par Chat.

| API | Paramètres et résultat |
| --- | --- |
| `db.transaction("state", "readonly", tx => tx.objectStore("state").get(key))` | `{key,value,revision}` |
| `db.transaction("state", "readwrite", tx => tx.objectStore("state").put({revision,value}, key))` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | Après enregistrement, envoie `{name:"state.changed",key,scope,value,previous,revision}` au Hook du paquet. Une valeur identique conserve la révision. |
| `skills[].stateEntries` | Autorise les rôles indiqués à lire les entrées déclarées du paquet. L’outil de lecture généré renvoie `db_key` pour `db_read` et `db_watch`. Les outils métier de l’extension gèrent les modifications. |
| `skills[].cards` | Autorise les rôles indiqués à référencer les cartes déclarées du paquet. L’état lié est lu dans la portée courante. |

Une entrée déclarant `onChange` réserve une place pour la notification avant l’écriture SQLite. Si la file est pleine, `db.transaction` renvoie une erreur ; valeur et révision restent intactes. L’appelant peut réessayer plus tard avec la révision courante.

```js
const container = await api.storage.plugin("room")
const file = await api.containerFS.getFile(container, "state.library")
const url = await api.containerFS.open(file, ["read", "write"])
try {
    const db = await api.library.open(url)
    try {
        await db.transaction("state", "readwrite", async tx => {
            const store = tx.objectStore("state")
            const {revision} = await store.get("station")
            await store.put({revision, value: {line: "Ready"}}, "station")
        })
    } finally { await db.close() }
} finally { await api.containerFS.close(url) }
```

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
