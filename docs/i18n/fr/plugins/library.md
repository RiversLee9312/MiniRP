# Libraries et fichiers des conteneurs

`api.Storage.listLibraries()` liste les bibliothèques accessibles et les requêtes paramétrées. Donnez à `getLibrary` le `kind` et le `scope` pour obtenir l’AssetURL. Si le fournisseur autorise l’observation, `Library.watch(url)` émet les changements validés. Relisez les enregistrements avec `read`. Un Flow restaurable peut alimenter la boîte avec `Communications.subscribeFlow({flow})`.

Utilisez `await using` pour gérer une portée Library. Appelez `api.Library.read(url)` pour lire ou `api.Library.transform(url)` pour modifier. À la sortie de la portée, `await using` appelle automatiquement `finish()` et valide les modifications réussies. Une opération Library en échec annule la transaction. Récupérez l’URL via `api.Storage.getLibrary(kind, scope)` ou une référence de documentation. L’hôte revérifie l’accès à chaque utilisation.

Dans le manuel, l’enregistrement `root` du store `index` énumère `key`, `title`, `sections` et `assetUrl: AssetURL` pour chaque rubrique. Le store `topics` utilise des clés de rubrique textuelles et contient `text` et `assetUrl: AssetURL`.

Le catalogue public de connaissances obtenu avec `getLibrary("catalog")` utilise des objets AssetURL comme clés dans le store `entries`. Chaque enregistrement contient `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` et `writable`. Passez directement l’objet `assetUrl` de l’entrée pour lire, rechercher ou modifier le contenu autorisé. Le champ `library` identifie l’Asset d’index de la Library à laquelle appartient l’entrée.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        await using edit = await api.Library.transform(asset)
        if (edit.version === 0) {
            const schema = await edit.upgrade(1)
            await schema.createStore("notes", { keyPath: "id" })
            await schema.createIndex("notes", "title", "title", { unique: true })
        }
        const notes = edit.store("notes")
        await notes.put({ id: "today", title: "Night sky", body: "The first star" })
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- Un `ContainerURL` identifie un conteneur de stockage, et un `PathURL` identifie un fichier ou un dossier. Les deux appartiennent au propriétaire d’origine. Le nom du paquet et le certificat de signature identifient ensemble l’extension.
- `getDirectory(container, "")` renvoie le PathURL racine ; `stat(path)` inspecte un fichier ou un dossier. `rename(path, newName)` renomme dans le même dossier selon les règles de verrouillage et de conflit de `move`. La racine et les fichiers gérés ne peuvent pas être renommés.
- `api.ContainerFS.open` ouvre en lecture seule par défaut. Tant qu’un descripteur d’écriture est ouvert, aucun autre descripteur de lecture ou d’écriture ne peut ouvrir le même fichier. À la fin de l’appel, l’hôte libère les descripteurs restants et annule les transactions en attente.
- `api.Assets.openRead` fournit un flux d’octets lisible et `api.Assets.openWrite` un flux d’écriture. La fermeture valide le remplacement atomique. Évitez d’écrire directement dans le fichier pendant l’ouverture de la base.
- Pour partager une ressource avec une autre extension, utilisez l’URL renvoyée par `api.Assets.grant(asset, packageName, ["read"])`. Le droit n’est valable que dans le préréglage où il a été émis. À chaque accès, l’hôte vérifie les identités de signature, l’état d’activation et le périmètre du préréglage du propriétaire d’origine, des intermédiaires ayant délégué l’accès et du destinataire. Pour déléguer l’accès, vous devez disposer d’`ownership` et de chaque droit accordé. La révocation annule aussi les droits dérivés. Fermez le descripteur d’écriture avant d’informer le destinataire.
- `store.iterate(range, direction)` renvoie un itérateur asynchrone. Les index acceptent `unique` et `multiEntry`. Les champs de texte sont automatiquement indexés par FTS5. Les requêtes de moins de trois caractères utilisent une recherche de texte court. Déclarez `dimensions` explicitement pour un index vectoriel et utilisez `index.nearest(vector, limit)` pour une recherche exacte par similarité cosinus.
- `LibraryKey` accepte des chaînes, des nombres, des objets standard `TypedURL<URLType>` et des clés composites sous forme de tableaux, par exemple `["entry", assetUrl]`. Les lectures, écritures, bornes de plage (`only`, `lower`, `upper`) et curseurs utilisent les mêmes types de clés. Passez les clés URL sous forme d’objets et réutilisez `key` et `primaryKey` du curseur lors des lectures suivantes. Chaque Library peut restreindre les types de clés.
- Pour supprimer des lignes dans une même transaction en lecture et écriture, utilisez `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. Le curseur reprend à partir du couple clé d’index et clé primaire. Supprimer la ligne courante ne fait pas sauter la suivante. Une modification de la clé d’index peut déplacer une ligne dans la partie encore à parcourir et la faire réapparaître.

## S’abonner aux changements validés

Pour `memory` et `history` de la session en cours, selon les droits, les changements et leurs avis Inbox sont enregistrés dans la même transaction. La souscription peut réveiller l’agent et continue de livrer les avis après la réouverture de la même session.

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Les avis Inbox et les abonnements de `api.Communications.inboxStatus()` décrivent une source Library par `{type:"library", url:AssetURL}`. Si `source.type === "library"`, passez `source.url` directement à `api.Library.read`.

L’import d’un historique ne génère pas d’avis rétroactifs. Une réponse déclenchée par un avis d’historique reste lisible dans l’historique et observable dans le Flow en direct. Elle ne déclenche pas de nouvel avis sur la même souscription d’historique, ce qui évite une boucle de réveil.

`world`, `facts` et `research` de la salle observent la salle actuelle autorisée. `research` et `knowledge` du préréglage observent ses ressources actuelles autorisées. Les souscriptions reprennent à la réouverture de la même session et émettent `invalidate` après la validation d’un changement pertinent. Les brouillons de recherche ne génèrent aucun avis avant leur inscription au cache. Chaque source d’observation de salle ou de préréglage conserve ses 64 dernières révisions pour le rattrapage. Après un avis, utilisez `await using` avec `Library.read` pour lire les enregistrements actuels.

La Library `chats` prend aussi en charge les souscriptions persistantes à `Library.watch(url)`. Les vues de répertoire et de gestion observent les changements des chats et des adhésions visibles par l’appelant. Une vue `history` observe également l’historique autorisé d’un Chat identifié par un UUID précis. Même avec `current:true`, l’URL renvoyée reste associée au Chat choisi à ce moment. Les filtres `query`, `before` et `limit` agissent uniquement sur la lecture. Les avis signalent les révisions validées de la projection autorisée, en préservant les chats privés des autres et les messages inaccessibles avant l’adhésion. La perte d’une permission, d’une adhésion ou d’un rôle autorisé invalide la souscription. Après avoir rejoint de nouveau, il faut se réabonner. Une souscription toujours autorisée rattrape les révisions à la réouverture de la même session. Les branches n’héritent pas des inscriptions d’observation.

Pour les autres projections, vérifiez le mode `watch` dans `Storage.listLibraries()`, les capacités du fournisseur et les droits actuels. Les souscriptions à l’Inbox exigent une source restaurable.

## Plongements de texte et index vectoriels

Dans les réglages des modèles, choisissez un fournisseur compatible avec OpenAI et un modèle dédiés aux plongements de texte. La fonction est désactivée par défaut et le réglage est commun aux deux modes d’affectation. L’hôte envoie le texte indiqué au fournisseur seulement lors d’un appel explicite. L’extension doit déclarer la permission `model`. Les agents utilisent `await api.Library.embed(text)`.

```ts
const vector = await api.Library.embed("Les marées du port")
await using db = await api.Library.read(asset)
return await db.store("notes").index("similarity").nearest(vector, 5)
```

Créez l’index dans une transaction de mise à niveau avec `schema.createIndex("notes", "similarity", "vector", {dimensions: vector.length})` et écrivez le champ `vector` de chaque enregistrement. Attendez la réponse aux demandes de plongement adressées au fournisseur en dehors de la transaction. Si vous changez de modèle de plongement, regénérez les vecteurs des enregistrements existants et recherchez avec ce même modèle.

## Conteneur de travail Linux

Le conteneur utilise Alpine Linux 3.25 ARM64 (`aarch64`). La mise à niveau conserve les fichiers, les points de restauration et les branches existants. Recompilez au besoin les binaires ELF x86-64, les extensions natives Python et les dépendances natives npm pour Linux ARM64.

Une extension signée qui déclare `workspace.execute` peut accéder au conteneur de travail pendant un appel d’Action effectué par un agent doté de ce conteneur. L’autorisation couvre tout le répertoire de travail Linux et l’exécution de commandes. N’accordez ce droit qu’à des extensions de confiance. Les aperçus, les notifications ordinaires en arrière-plan et les sessions sans conteneur ne peuvent exécuter aucune commande. Le ContainerURL du stockage privé d’une extension ne permet pas non plus d’exécuter des commandes.

`Workspace.shell(input)` attend dans l’exécution courante. `Workspace.startShell(input)` démarre une tâche en arrière-plan et renvoie son `id`. Observez son état avec `watchShell({id})` ou attendez son résultat final avec `waitShell({id})`. Un agent peut abonner le Flow à la boîte de la session via `Communications.subscribeFlow({flow})`. Quitter la lecture libère le lecteur. Appelez `cancelShell({id})` pour annuler la tâche. Les AssetURL de sortie restent soumises aux autorisations.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await ReadableStream.from([await api.Text.encode("done")]).pipeTo(await api.Assets.openWrite(asset))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS accède aux fichiers ordinaires et répertoires sous `/workspace` par des chemins relatifs. Les chemins qui sortent de cet espace et les liens symboliques sont rejetés. Une lecture utilise un instantané de la version à l’ouverture. Le shell voit le résultat d’une écriture réussie ou d’une transaction Library validée. Si le shell a modifié un fichier, fermez l’ancien descripteur, rouvrez le fichier et fusionnez les modifications avant de réessayer. Plusieurs lectures peuvent être ouvertes simultanément. L’écriture exige un accès exclusif. Un transfert de fichier est limité à 128 Mio. Les fichiers du conteneur de travail ne peuvent recevoir `ownership` ni être délégués directement.

L’URL du conteneur de travail est liée à l’appel courant. La sauvegarder dans les données d’une extension ne prolonge pas les droits d’exécution. Chaque service appelé doit déclarer sa propre permission d’exécution.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · **Français** · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
