# Répertoire des Skills intégrés

Utilisez `api.Skills.list()` pour découvrir les Skills disponibles et leur documentation. Le tableau associe les propriétés du SDK aux suffixes d’URL sensibles à la casse. Pour `api.Skills.open()`, ajoutez le suffixe à `minirp://skills/minirp.api/`.

```ts
const probe = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.api/FFprobe" })
const result = await probe.run({args:["-v","error","-show_format","-of","json",url.href], readAssets:[url]})
```

## Rechercher par usage

| SDK | URL | Fonction | Permissions du manifeste | Library de documentation |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | Consulter les identités, l’appelant direct et les exécutions | Règles d’accès à la ressource | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | Rechercher et modifier du texte, des données binaires et des ressources autorisées | Règles d’accès à la ressource | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `Skills` | Découvrir et ouvrir les Skills | Règles d’accès à la ressource | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `Storage` | Trouver les conteneurs de stockage | Règles d’accès à la ressource | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `Workspace` | Exécuter des commandes dans l’espace de travail Linux | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `ContainerFS` | Gérer les fichiers et leurs descripteurs | Règles d’accès à la ressource | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `Library` | Ouvrir des bases et exécuter des transactions | Règles d’accès à la ressource | [`Library.library`](minirp://assets/minirp.api/Library) |
| `api.Assets` | `Assets` | Lire, écrire et autoriser l’accès aux ressources | Règles d’accès à la ressource | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `Text` | Encoder et décoder du texte | Règles d’accès à la ressource | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `FFmpeg` | Traiter des médias via FFmpeg sur l’hôte | Règles d’accès à la ressource | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `FFprobe` | Lire les flux, les codecs et la durée | Règles d’accès à la ressource | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `Curl` | Transférer des données via cURL sur l’hôte | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `Pdf` | Lire et créer des PDF | Règles d’accès à la ressource | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `Hooks` | Émettre l’état, lire les flux à chaud et s’abonner aux événements du cycle de vie | Règles d’accès à la ressource | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `Actions` | Utiliser des Stubs RPC | Règles d’accès à la ressource | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `Attachments` | Lire les pièces jointes de cet appel | Règles d’accès à la ressource | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `Picker` | Choisir des fichiers ou des médias | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `Secrets` | Conserver, autoriser et utiliser des identifiants | `secrets` et `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `Sessions` | Effectuer les opérations de session autorisées | Selon la méthode, `harness.read`, `harness.write` ou `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Lire les signatures des méthodes

Dans `actions/<actionName>`, recherchez le rôle et la signature complète d’une Action ; les propriétés locales en lecture seule figurent dans `properties/<propertyName>`. Les types du SDK utilisés dans les signatures figurent dans le champ `types` de l’enregistrement `root` du magasin `documentation` de la même Library. Par exemple, `types.NativeCommand` liste les champs disponibles pour les commandes FFmpeg.

```ts
const info = (await api.Skills.list()).find(s => s.url.href === "minirp://skills/minirp.api/FFprobe")
if (info) {
    await using doc = await api.Library.read(info.documentation)
    return await doc.get("actions", "run")
}
```

Le Skill intégré `Hooks` expose les événements du cycle de vie de l’hôte avec des champs en lecture seule comme `onChatLoaded`. Consultez les champs disponibles via `api.Skills.inspect("Hooks")` ou lisez `hooks/onChatLoaded` dans la Library de documentation. Le champ `url` de l’enregistrement correspond à `hooks.onChatLoaded.url` exposé par réflexion sous la forme d’un objet HookURL `{type:"hook",href:...}`, et `event` nomme l’événement de l’hôte, par exemple `chat.loaded`. Utilisez-le comme `source` dans une entrée de `actions.subscriptions` ciblant une Action du Skill de votre paquet qui renvoie `Promise<void>`.

Lors de la mise à niveau d’un ancien paquet, l’outil d’empaquetage peut convertir les anciennes déclarations prises en charge dans le champ de premier niveau `hooks`. Une liaison conservée relie un événement du cycle de vie enregistré de l’hôte à un rappel du même paquet. Si un abonnement standard et un rappel local utilisent le même événement, l’hôte le remet à l’abonnement standard.

Les agents peuvent consulter l’index via le sujet `api` de `api.Storage.getLibrary("manual")`, puis lire les enregistrements de documentation dans Code Mode.

```js
await using db = await api.Library.read({type:"asset", href:"minirp://assets/minirp.api/ffprobe"})
return await db.get("actions", "run")
```

FFmpeg et cURL s’exécutent sur l’hôte sans espace de travail Linux. FFmpeg peut utiliser l’accélération matérielle si l’appareil et le format la prennent en charge. Pour accéder au réseau, déclarez les origines autorisées dans le manifeste.

Les services protégés de l’hôte marqués `@agentSkill` sont accessibles uniquement pendant un appel à la Skill intégrée correspondante. L’hôte vérifie l’origine de l’appel lors de la consultation des services, de l’ouverture de la documentation et de l’exécution des méthodes. Les gestionnaires de développement et de sous-agents utilisent l’action et les arguments validés par l’hôte et ne peuvent pas choisir une autre action.

Le débogage, la publication et la vérification de PluginDev, ainsi qu’OpenUI.preview, reçoivent une HookURL dans leur champ facultatif `handler`. Elle doit identifier un gestionnaire déclaré dans le projet assigné. Voir [PluginDev](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · [Español](../../es/plugins/host-skills.md) · **Français** · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
