# Répertoire des Skills intégrés

Utilisez `api.Skills.list()` pour découvrir les Skills disponibles et leur documentation. Le tableau associe les propriétés du SDK aux suffixes d’URL sensibles à la casse. Pour `api.Skills.open()`, ajoutez le suffixe à `minirp://skills/minirp.api/`.

```ts
const probe = await api.Skills.open("minirp://skills/minirp.api/ffprobe")
const result = await probe.run({args:["-v","error","-show_format","-of","json",url], readAssets:[url]})
```

## Rechercher par usage

| SDK | URL | Fonction | Permissions du manifeste | Library de documentation |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | Consulter les identités, l’appelant direct et les exécutions | Règles d’accès à la ressource | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | Rechercher et modifier du texte, des données binaires et des ressources autorisées | Règles d’accès à la ressource | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `skills` | Découvrir et ouvrir les Skills | Règles d’accès à la ressource | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `storage` | Trouver les conteneurs de stockage | Règles d’accès à la ressource | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `workspace` | Exécuter des commandes dans l’espace de travail Linux | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `containerFS` | Gérer les fichiers et leurs descripteurs | Règles d’accès à la ressource | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `library` | Ouvrir des bases et exécuter des transactions | Règles d’accès à la ressource | [`library.library`](minirp://assets/minirp.api/library) |
| `api.Assets` | `assets` | Lire, écrire et autoriser l’accès aux ressources | Règles d’accès à la ressource | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `text` | Encoder et décoder du texte | Règles d’accès à la ressource | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `ffmpeg` | Traiter des médias via FFmpeg sur l’hôte | Règles d’accès à la ressource | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `ffprobe` | Lire les flux, les codecs et la durée | Règles d’accès à la ressource | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `curl` | Transférer des données via cURL sur l’hôte | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `pdf` | Lire et créer des PDF | Règles d’accès à la ressource | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `hooks` | Émettre l’état, lire les flux à chaud et s’abonner aux événements du cycle de vie | Règles d’accès à la ressource | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `actions` | Utiliser des Stubs RPC | Règles d’accès à la ressource | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `attachments` | Lire les pièces jointes de cet appel | Règles d’accès à la ressource | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `picker` | Choisir des fichiers ou des médias | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `secrets` | Conserver, autoriser et utiliser des identifiants | `secrets` et `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `harness` | Effectuer les opérations de session autorisées | Selon la méthode, `harness.read`, `harness.write` ou `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Lire les signatures des méthodes

Dans le magasin `methods`, recherchez une méthode par son nom pour voir son rôle et sa signature complète. Les types du SDK utilisés dans les signatures figurent dans le champ `types` de l’enregistrement `root` du magasin `documentation` de la même Library. Par exemple, `types.NativeCommand` liste les champs disponibles pour les commandes FFmpeg.

```ts
const info = (await api.Skills.list()).find(s => s.url === "minirp://skills/minirp.api/ffprobe")
if (info) {
    const doc = await api.Library.openDB(info.documentation)
    try {
        const tx = doc.transaction("methods", "readonly")
        const result = await tx.store.get("run")
        await tx.done
        return result
    } finally {
        await doc.close()
    }
}
```

Le Skill intégré `hooks` exporte les événements de l’hôte. Repérez la Library de documentation avec `api.Skills.list()` et ouvrez les enregistrements comme `event:chat-loaded` du magasin `methods`. Utilisez `actions.subscriptions` pour associer l’URL d’un événement de l’hôte ou d’une extension à une Action typée déclarée dans votre paquet. L’ancien champ `hooks` sert toujours aux gestionnaires locaux des événements de l’hôte.

Les agents peuvent consulter l’index via le sujet `api` de `api.Storage.getLibrary("manual")`, puis lire les enregistrements de documentation dans Code Mode.

```js
const db = await api.Library.openDB("minirp://assets/minirp.api/ffprobe")
const tx = db.transaction("methods")
const method = await tx.store.get("run")
await tx.done; await db.close()
return method
```

FFmpeg et cURL s’exécutent sur l’hôte sans espace de travail Linux. FFmpeg peut utiliser l’accélération matérielle si l’appareil et le format la prennent en charge. Pour accéder au réseau, déclarez les origines autorisées dans le manifeste.

Les services protégés de l’hôte marqués `@agentSkill` sont accessibles uniquement pendant un appel à la Skill intégrée correspondante. L’hôte vérifie l’origine de l’appel lors de la consultation des services, de l’ouverture de la documentation et de l’exécution des méthodes. Les gestionnaires de développement et de sous-agents utilisent l’action et les arguments validés par l’hôte et ne peuvent pas choisir une autre action.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · **Français** · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
