# Libraries et fichiers des conteneurs

Chaque Library est un fichier SQLite distinct. Les documents et modèles des paquets signés utilisent `application/vnd.sqlite3`. Une extension peut passer un AssetURL disposant d’un droit de lecture à `api.library.open(url)` pour ouvrir un instantané en lecture seule. Les modèles du paquet sont stockés dans l’enregistrement `root` du magasin `template`. Après la lecture, appelez `await db.close()`. Les changements de version et transactions d’écriture exigent un descripteur de fichier avec un droit d’écriture.

L’exemple enregistre un élément dans le répertoire privé de l’extension à l’aide de Promises et d’une fonction de transaction. La création et la suppression de magasins d’objets et d’index sont limitées aux changements de version effectués via `upgrade`. Si la fonction lève une exception, la transaction est annulée. Si elle se termine normalement, la transaction est validée.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.storage.plugin()
    const file = await api.containerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.containerFS.open(file, ["read", "write"])
    try {
        const db = await api.library.open(asset, {
            version: 1,
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            return await db.transaction("notes", "readwrite", async tx => {
                const notes = tx.objectStore("notes")
                await notes.put({ id: "today", title: "Ciel nocturne", body: "La première étoile" })
                return await notes.search("première")
            })
        } finally { await db.close() }
    } finally { await api.containerFS.close(asset) }
}
```

- Un `ContainerURL` identifie un conteneur de stockage, et un `FileURL` identifie un fichier. Les deux appartiennent au propriétaire d’origine. Le nom du paquet et le certificat de signature identifient ensemble l’extension.
- `containerFS.open` ouvre en lecture seule par défaut. Tant qu’un descripteur d’écriture est ouvert, aucun autre descripteur de lecture ou d’écriture ne peut ouvrir le même fichier. À la fin de l’appel, l’hôte libère les descripteurs restants et annule les transactions en attente.
- `assets.open` fournit un flux d’octets. `assets.write` accepte un Blob, un ArrayBuffer, un Uint8Array ou un flux d’octets, puis remplace le fichier de façon atomique. Évitez d’écrire dans le fichier directement tant que la base de données est ouverte.
- Pour partager une ressource avec une autre extension, utilisez l’URL renvoyée par `assets.grant(asset, packageName, ["read"])`. Le droit n’est valable que dans le préréglage où il a été émis. À chaque accès, l’hôte vérifie les identités de signature, l’état d’activation et le périmètre du préréglage du propriétaire d’origine, des intermédiaires ayant délégué l’accès et du destinataire. Pour déléguer l’accès, vous devez disposer d’`ownership` et de chaque droit accordé. La révocation annule aussi les droits dérivés. Fermez le descripteur d’écriture avant d’informer le destinataire.
- `store.openCursor(range, direction)` renvoie un itérateur asynchrone. Les index acceptent `unique` et `multiEntry`. Les champs de texte sont automatiquement indexés par FTS5. Les requêtes de moins de trois caractères utilisent une recherche de texte court. Déclarez `dimensions` explicitement pour un index vectoriel et utilisez `index.nearest(vector, limit)` pour une recherche exacte par similarité cosinus.

## Plongements de texte et index vectoriels

Dans les réglages des modèles, choisissez un fournisseur compatible avec OpenAI et un modèle dédiés aux plongements de texte. La fonction est désactivée par défaut et le réglage est commun aux deux modes d’affectation. L’hôte envoie le texte indiqué au fournisseur seulement lors d’un appel explicite. L’extension doit déclarer la permission `model`. Les agents utilisent `await skills.library.embed({text})`.

```ts
const vector = await api.library.embed("Les marées du port")
const results = await db.transaction("notes", "readonly", tx =>
    tx.objectStore("notes").index("similarity").nearest(vector, 5))
```

Créez l’index dans une transaction de mise à niveau avec `store.createIndex("similarity", "vector", {dimensions: vector.length})` et écrivez le champ `vector` de chaque enregistrement. Attendez la réponse aux demandes de plongement adressées au fournisseur en dehors de la transaction. Si vous changez de modèle de plongement, regénérez les vecteurs des enregistrements existants et recherchez avec ce même modèle.

## Conteneur de travail Linux

Une extension signée qui déclare `workspace.execute` peut accéder au conteneur de travail pendant un appel d’Action effectué par un agent doté de ce conteneur. L’autorisation couvre tout le répertoire de travail Linux et l’exécution de commandes. N’accordez ce droit qu’à des extensions de confiance. Les aperçus, les notifications ordinaires en arrière-plan et les sessions sans conteneur ne peuvent exécuter aucune commande. Le ContainerURL du stockage privé d’une extension ne permet pas non plus d’exécuter des commandes.

```ts
const workspace = await api.storage.workspace()
await api.workspace.shell(workspace, "printf ready > status", { seconds: 10 })
const file = await api.containerFS.getFile(workspace, "status")
const asset = await api.containerFS.open(file, ["read", "write"])
try {
    const {text} = await api.text.read(asset)
    if (text === "ready") await api.assets.write(asset, await api.text.encode("done"))
} finally {
    await api.containerFS.close(asset)
}
```

ContainerFS accède aux fichiers ordinaires et répertoires sous `/workspace` par des chemins relatifs. Les chemins qui sortent de cet espace et les liens symboliques sont rejetés. Une lecture utilise un instantané de la version à l’ouverture. Le shell voit le résultat d’une écriture réussie ou d’une transaction Library validée. Si le shell a modifié un fichier, fermez l’ancien descripteur, rouvrez le fichier et fusionnez les modifications avant de réessayer. Plusieurs lectures peuvent être ouvertes simultanément. L’écriture exige un accès exclusif. Un transfert de fichier est limité à 128 Mio. Les fichiers du conteneur de travail ne peuvent recevoir `ownership` ni être délégués directement.

L’URL du conteneur de travail est liée à l’appel courant. La sauvegarder dans les données d’une extension ne prolonge pas les droits d’exécution. Chaque service appelé doit déclarer sa propre permission d’exécution.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · **Français** · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
