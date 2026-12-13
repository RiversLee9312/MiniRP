# Répertoire des Skills intégrés

`api.skills.list()` liste les Skills que l’extension courante peut découvrir, avec leur description et une référence à leur Library de documentation. L’URL d’un Skill intégré est `minirp://skills/minirp.api/<nom>`. Le SDK propose aussi des raccourcis du même nom. Les deux points d’entrée partagent la même implémentation et les mêmes contrôles d’accès.

```ts
const media = await api.skills.open("minirp://skills/minirp.api/media")
const result = await media.ffprobe({args:["-v","error","-show_format","-of","json",url], read_assets:[url]})
```

## Rechercher par usage

| Skill | Fonction | Permissions du manifeste | Library de documentation |
| --- | --- | --- | --- |
| `skills` | Découvrir et ouvrir les Skills | Règles d’accès à la ressource | [`skills.library`](minirp://assets/minirp.api/skills) |
| `storage` | Trouver les conteneurs de stockage | Règles d’accès à la ressource | [`storage.library`](minirp://assets/minirp.api/storage) |
| `workspace` | Exécuter des commandes dans l’espace de travail Linux | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `containerFS` | Gérer les fichiers et leurs descripteurs | Règles d’accès à la ressource | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `library` | Ouvrir des bases et exécuter des transactions | Règles d’accès à la ressource | [`library.library`](minirp://assets/minirp.api/library) |
| `assets` | Lire, écrire et autoriser l’accès aux ressources | Règles d’accès à la ressource | [`assets.library`](minirp://assets/minirp.api/assets) |
| `text` | Encoder et décoder du texte | Règles d’accès à la ressource | [`text.library`](minirp://assets/minirp.api/text) |
| `media` | Traiter des médias via FFmpeg sur l’hôte | Règles d’accès à la ressource | [`media.library`](minirp://assets/minirp.api/media) |
| `network` | Transférer des données via cURL sur l’hôte | `http` | [`network.library`](minirp://assets/minirp.api/network) |
| `pdf` | Lire et créer des PDF | Règles d’accès à la ressource | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `hooks` | Émettre l’état, lire les flux à chaud et s’abonner aux événements du cycle de vie | Règles d’accès à la ressource | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `actions` | Utiliser des Stubs RPC | Règles d’accès à la ressource | [`actions.library`](minirp://assets/minirp.api/actions) |
| `attachments` | Lire les pièces jointes de cet appel | Règles d’accès à la ressource | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `picker` | Choisir des fichiers ou des médias | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `secrets` | Conserver, autoriser et utiliser des identifiants | `secrets` et `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `harness` | Effectuer les opérations de session autorisées | Selon la méthode, `harness.read`, `harness.write` ou `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Lire les signatures des méthodes

Dans le magasin `methods`, recherchez une méthode par son nom pour voir son rôle et sa signature complète. Les types du SDK utilisés dans les signatures figurent dans le champ `types` de l’enregistrement `root` du magasin `documentation` de la même Library. Par exemple, `types.NativeCommand` liste les champs disponibles pour les commandes FFmpeg.

```ts
const info = (await api.skills.list()).find(s => s.url === "minirp://skills/minirp.api/media")
if (info) {
    const doc = await api.library.open(info.documentation)
    try {
        return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("ffprobe"))
    } finally {
        await doc.close()
    }
}
```

Le Skill intégré `hooks` exporte les événements de l’hôte. Repérez la Library de documentation avec `api.skills.list()` et ouvrez les enregistrements comme `event:chat-loaded` du magasin `methods`. Utilisez `actions.subscriptions` pour associer l’URL d’un événement de l’hôte ou d’une extension à une Action typée déclarée dans votre paquet. L’ancien champ `hooks` sert toujours aux gestionnaires locaux des événements de l’hôte.

Les agents peuvent consulter l’index via le sujet `api` de `read_manual`, puis lire les enregistrements de documentation dans Code Mode.

```js
return await skills.library.transaction({
    url: "minirp://assets/minirp.api/media", store: "methods",
    operations: [{op: "get", key: "ffprobe"}]
})
```

FFmpeg et cURL s’exécutent sur l’hôte sans espace de travail Linux. FFmpeg peut utiliser l’accélération matérielle si l’appareil et le format la prennent en charge. Pour accéder au réseau, déclarez les origines autorisées dans le manifeste.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · **Français** · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
