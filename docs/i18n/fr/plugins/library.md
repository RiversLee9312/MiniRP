# Libraries et fichiers des conteneurs

`api.Storage.listLibraries()` liste les bibliothèques accessibles et les requêtes paramétrées. Donnez à `getLibraryAssetURL` le `kind` et le `scope` pour obtenir l’AssetURL. Si le fournisseur autorise l’observation, `Library.watch(url)` émet les changements validés. Relisez les enregistrements avec `read`. Un Flow restaurable peut alimenter la boîte avec `Communications.subscribeFlow({flow})`.

Utilisez `await using` pour gérer une portée Library. Appelez `api.Library.read(url)` pour lire ou `api.Library.modify(url)` pour modifier. À la sortie de la portée, `await using` appelle automatiquement `finish()` et valide les modifications réussies. Une opération Library en échec annule la transaction. Récupérez l’URL via `api.Storage.getLibraryAssetURL(kind, scope)` ou une référence de documentation. L’hôte revérifie l’accès à chaque utilisation.

Le manuel utilise la table `knowledge`. Recherchez un chapitre par `id`. Chaque ligne contient `id`, `title`, `summary`, `content` et éventuellement `order`.

```js
await using manual = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))
const [chapter] = await Selector.where(Selector.key().eq("development")).select(manual.tables.knowledge).result()
return chapter.content
```

Le catalogue public de connaissances obtenu avec `getLibraryAssetURL("catalog", {})` utilise des objets AssetURL comme clés dans le store `entries`. Chaque enregistrement contient `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` et `writable`. Passez directement l’objet `assetUrl` de l’entrée pour lire, rechercher ou modifier le contenu autorisé. Le champ `library` identifie l’Asset d’index de la Library à laquelle appartient l’entrée.

`await api.Storage.getLibraryAssetURL("flows", {})` renvoie une Library en lecture seule avec les notifications visibles pour l’exécution en cours.

`Library.init(url, schema)` initialise une Library vide. `Library.upgrade(url)` ouvre une transaction dans laquelle les modifications de `mutableSchema()` s’appliquent dans l’ordre du programme. L’hôte incrémente la version lors de la validation d’une modification du schéma. `finish()` valide la transaction et `cancel()` l’annule. La clé primaire est obligatoire et unique.

`select` crée une sélection différée. `await selected.result()` lit les données. `await transform.apply(selected)` exécute immédiatement la modification et renvoie le nombre d’éléments concernés. `finish()` valide la transaction.

```js
const rows = [{name:"R1", ohms:100, count:3}, {name:"R2", ohms:220, count:0}]
const r = Selector.itemTemplate(rows)
const inStock = Selector.where(r.ohms.gte(100)).where(r.count.gt(0))
const selected = inStock.orderBy(r.ohms, "asc").offset(0).limit(10).select(rows)
const before = await selected.result()
await Transform.set(r.count, r.count.sub(1)).apply(selected)
await Transform.insert({name:"R3", ohms:330, count:5}).apply(rows)
await Transform.delete().apply(Selector.where(r.count.eq(0)).select(rows))
```

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainerAssetURL("plugin", {})
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const view = await api.Library.read(asset)
        const version = view.schema().version
        await view.finish()
        const allowed = {status:"allowed"} as const
        const text = (unique = false) => ({
            type:"string" as const, optional:false, unique, constraints:null,
            access:{read:allowed, insert:allowed, update:allowed}
        })
        const schema = {version:1, access:{read:allowed, modify:allowed, upgrade:allowed, watch:allowed},
            tables:{notes:{
                primaryKey:"id", fields:{id:text(true), title:text(), body:text()},
                access:{read:allowed, insert:allowed, update:allowed, remove:allowed,
                    removeAll:allowed, rows:Selector.all()},
                indexes:{title:{kind:"key" as const, keyPath:"title", unique:true, multiEntry:false}}
            }}}
        await using edit = version === 0
            ? await api.Library.init(asset, schema)
            : await api.Library.modify(asset)
        const notes = edit.tables.notes
        const today = Selector.where(Selector.key().eq("today")).select(notes)
        const note = {id:"today", title:"Night sky", body:"The first star"}
        if ((await today.result()).length)
            await Transform.set(Selector.value(), note).apply(today)
        else
            await Transform.insert(note).apply(notes)
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- Un `ContainerURL` identifie un conteneur de stockage, et un `PathURL` identifie un fichier ou un dossier. Les deux appartiennent au propriétaire d’origine. Le nom du paquet et le certificat de signature identifient ensemble l’extension.
- PresetAgent ouvre un brouillon existant avec `PluginDev.projectOpen({id})` ou en crée un avec `projectCreate({name})`. `api.Storage.getContainerAssetURL("pluginDraft", {})` renvoie le conteneur du projet actuel. Ouvrez `manifest.library` avec ContainerFS et lisez la clé `root` du store `manifest`.
- `getDirectory(container, "")` renvoie le PathURL racine ; `stat(path)` inspecte un fichier ou un dossier. `rename(path, newName)` renomme dans le même dossier selon les règles de verrouillage et de conflit de `move`. La racine et les fichiers gérés ne peuvent pas être renommés.
- `api.ContainerFS.open` ouvre en lecture seule par défaut. Tant qu’un descripteur d’écriture est ouvert, aucun autre descripteur de lecture ou d’écriture ne peut ouvrir le même fichier. À la fin de l’appel, l’hôte libère les descripteurs restants et annule les transactions en attente.
- `api.Assets.openRead` fournit un flux d’octets lisible et `api.Assets.openWrite` un flux d’écriture. La fermeture valide le remplacement atomique. Évitez d’écrire directement dans le fichier pendant l’ouverture de la base.
- Pour partager une ressource avec une autre extension, utilisez l’URL renvoyée par `api.Assets.grant(asset, packageName, ["read"])`. Le droit n’est valable que dans le préréglage où il a été émis. À chaque accès, l’hôte vérifie les identités de signature, l’état d’activation et le périmètre du préréglage du propriétaire d’origine, des intermédiaires ayant délégué l’accès et du destinataire. Pour déléguer l’accès, vous devez disposer d’`ownership` et de chaque droit accordé. La révocation annule aussi les droits dérivés. Fermez le descripteur d’écriture avant d’informer le destinataire.
- `LibraryKey` accepte les chaînes, les nombres, les objets URL typés et les clés composites comme `["entry", assetUrl]`. Passez l’objet URL complet à `Selector.key().eq(assetUrl)`. Chaque Library peut restreindre les types de clés.

## Plages de clés, recherche plein texte et requêtes vectorielles

Sur une table de Library, `result()` renvoie un tableau d’enregistrements. Une recherche par clé exacte renvoie l’enregistrement en première position ou un tableau vide. Utilisez la dernière clé d’une page comme `afterKey` pour la page suivante.

```js
await using db = await api.Library.read(url)
const papers = db.tables.papers
const key = Selector.key()
const value = Selector.value()
const page = await Selector.where(key.gt(afterKey))
    .orderBy(key).limit(20).select(papers).result({key, value})
const matches = await Selector.where(value.matchesText("composants électroniques"))
    .limit(20).select(papers).result({key, value})
```

`matchesText` recherche une expression dans les valeurs textuelles d’un enregistrement. Utilisez `Selector.field("title").matchesText(phrase)` pour rechercher dans un seul champ de texte.

Pour interroger des vecteurs, ajoutez un index `semantic: {kind: "vector", keyPath: "embedding", dimensions: 3}` à `indexes` et déclarez le champ `embedding` avec le type `array`. Filtrez, triez et renvoyez le score avec l’expression de similarité cosinus. La dimension des vecteurs doit correspondre à celle de l’index, leurs composantes doivent être finies et leur norme non nulle. `db.schema()` contient la définition de l’index.

```js
const score = Selector.field("embedding").cosineSimilarity([1, 0, 0])
const ranked = await Selector.where(score.ne(null))
    .orderBy(score, "desc").limit(10).select(papers).result({key, value, score})
```

## Édition des scénarios et des modèles (PresetEditing)

`PresetEditing` obtient le conteneur du scénario courant avec `api.Storage.getContainerAssetURL("preset", {})`. Le conteneur ne liste que `preset.library`, `templates/<role>.library` et `catalog.library`. Ce sont de vraies Libraries SQLite gérées par l’hôte : la propriété, les noms et le renommage restent à l’hôte, et les octets d’origine ne sont pas exposés via Assets ou LibraryFile ; utilisez l’appel standard `api.Library.modify(url)` ou `api.Library.read(url)` et fermez les handles après chaque modification. Le store `preset` de `preset.library` et le store `template` de `templates/<role>.library` conservent la version de travail modifiable sous la clé `"root"` ; un store `runnable` privé de l’hôte conserve la dernière version exécutable validée. Le rôle d’édition ne voit pas `runnable` et ne peut pas le modifier. `catalog.library` possède un unique store `catalog` en lecture seule (clé `"root"`) dont l’hôte génère `templates` et `backgrounds` à partir des modèles disponibles et des arrière-plans installés.

`select` crée une sélection différée. `await selected.result()` lit les données. `await transform.apply(selected)` exécute immédiatement la modification et renvoie le nombre d’éléments concernés. `finish()` valide la transaction.

```js
await using db = await api.Library.modify(url)
const selected = Selector.where(Selector.key().eq("root")).select(db.tables[store])
const [doc] = await selected.result()
update(doc)
await Transform.set(Selector.value(), doc).apply(selected)
await db.finish()
return db.diagnostic
```

Les Libraries de scénario et de modèle appliquent une permission combinée fixée par l’hôte : l’accès du handle de fichier, les règles de lecture/écriture des stores de `LibraryPolicy`, les règles de champs et le schéma de l’enregistrement sont vérifiés ensemble. Le store `preset` autorise la modification des champs déclarés du scénario, mais le rôle d’édition ne peut modifier les champs d’identité ou de l’hôte comme `id` et `agentTemplateAssets`. Le store `template` n’autorise que `name` et `instructions` ; l’hôte gère `role`, `url` et les champs d’identité. La première édition crée une copie de modèle appartenant au scénario et met à jour `agentTemplates[role]`. L’appelant ne peut pas choisir de rôle, créer ou supprimer des stores, supprimer ou vider l’enregistrement `root`, ni lire ou écrire `runnable`. `catalog` est en lecture seule pour le rôle d’édition et refuse les écritures ; le fichier de catalogue reste aussi géré par l’hôte à partir de ses octets d’origine : s’il est corrompu, l’hôte conserve `.before-catalog-repair` et le reconstruit à partir des ressources disponibles.

La première lecture d’un scénario `.json` ancien crée `preset.library` et laisse le JSON d’origine intact. Une Library de scénario ou de modèle ancienne sans `runnable` est migrée à sa première ouverture vers la structure à deux stores et conserve les octets d’origine sous `preset.library.before-preset-editing` ou `templates/<role>.library.before-template-editing`. Les modifications temporaires des anciennes sessions passent dans la version de travail et les enregistrements d’étape d’origine sont archivés. Lors de la migration d’`agentTemplateAssets` intégrés vers `templates/<role>.library`, une Library de scénario existante conserve `preset.library.before-template-assets` ; un fichier de modèle existant est prioritaire et n’est jamais écrasé. La migration de structure, la réparation après dommage et la réaffectation des modèles conservent les copies d’origine sous `templates/<role>.library.before-template-editing`, `.before-template-repair` ou `.before-template-reassignment` ; la réparation d’un scénario conserve `preset.library.before-repair`. Les sauvegardes existantes ne sont pas écrasées, les fichiers endommagés sont isolés et les autres scénarios restent utilisables.

Les modèles intégrés restent disponibles via l’API publique des modèles : chaque rôle dispose d’une Library de modèle publique `application/vnd.sqlite3` à l’adresse `minirp://assets/minirp.base/agent-<role>` (par exemple `agent-temporary` pour `subagentSpawn`), avec les mêmes champs `url`, `role`, `name` et `instructions` sous `template/root`. Le champ `agentTemplates` du manifeste d’une extension peut aussi lister les Libraries de modèle publiques du paquet pour le même point de résolution.

## S’abonner aux changements validés

Pour `memory` et `history` de la session en cours, selon les droits, les changements et leurs avis Inbox sont enregistrés dans la même transaction. La souscription peut réveiller l’agent et continue de livrer les avis après la réouverture de la même session.

```js
const url = await api.Storage.getLibraryAssetURL("memory", {})
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Les avis Inbox et les abonnements de `api.Communications.inboxStatus()` décrivent une source Library par `{type:"library", url:AssetURL}`. Si `source.type === "library"`, passez `source.url` directement à `api.Library.read`. La liste des abonnements appartient à l’Inbox, pas aux tâches Outbox ; le script lit la charge complète de l’abonnement via `Library.read` ou le Flow `Library.watch`.

Les avis Flow dans l’Inbox ne transportent que des informations de localisation : ID de notification, source, révision ou statut. Après réception, lisez la valeur d’origine avec `await api.Storage.getLibraryAssetURL("flows", {})` et `api.Library.read` : le magasin `values` conserve la valeur d’origine complète indexée par l’ID de notification, et `notifications` conserve `{id,source,mode,revision,status,value}`. La lecture revérifie les autorisations actuelles ; la valeur devient illisible après une révocation, un changement d’identité de signature ou une coupure de branche.

Lorsqu’un abonnement Shared de `Library.watch(url)` d’une Room ou d’une Preset Library rencontre un historique d’observation hors de la fenêtre de rétention, une réinitialisation d’epoch ou une discontinuité d’historique, il reçoit un avis de manque uniquement localisé : `kind: "gap"`, `needsResync: true` et `reason` vaut `"retention"`, `"epoch"` ou `"discontinuity"`. Il ne porte aucune charge métier et ni `values` ni `notifications` de la Library `flows` ne génèrent de fausse valeur pour ce manque. Après l’émission de l’avis de manque, le curseur de l’abonnement avance jusqu’à la révision courante ; relisez d’abord la Library courante, puis consommez les événements suivants. Que le `seq` global du Hook journal saute entre différentes sources est normal ; des nombres non contigus ne suffisent pas à signaler un manque.

L’import d’un historique ne génère pas d’avis rétroactifs. Une réponse déclenchée par un avis d’historique reste lisible dans l’historique et observable dans le Flow en direct. Elle ne déclenche pas de nouvel avis sur la même souscription d’historique, ce qui évite une boucle de réveil.

`world`, `knowledge` de la salle et `searchCache` de la salle observent la salle actuelle autorisée. `searchCache` du préréglage et la graine `knowledge` du contexte d’édition du préréglage observent ses ressources actuelles autorisées. Le `knowledge` de chaque salle est un instantané indépendant ; les modifications ultérieures de la graine du préréglage ne modifient pas cette salle et ne notifient pas ses souscriptions. Les souscriptions reprennent à la réouverture de la même session et émettent `invalidate` après la validation d’un changement pertinent. Les avis ne sont émis qu’après la validation par l’hôte d’enregistrements du cache. Chaque source d’observation de salle ou de préréglage conserve ses 64 dernières révisions pour le rattrapage. Après un avis, utilisez `await using` avec `Library.read` pour lire les enregistrements actuels.

La Library `chats` prend aussi en charge les souscriptions persistantes à `Library.watch(url)`. Les vues de répertoire et de gestion observent les changements des chats et des adhésions visibles par l’appelant. Une vue `history` observe également l’historique autorisé d’un Chat identifié par un UUID précis. Même avec `current:true`, l’URL renvoyée reste associée au Chat choisi à ce moment. Les filtres `query`, `before` et `limit` agissent uniquement sur la lecture. Les avis signalent les révisions validées de la projection autorisée, en préservant les chats privés des autres et les messages inaccessibles avant l’adhésion. La perte d’une permission, d’une adhésion ou d’un rôle autorisé invalide la souscription. Après avoir rejoint de nouveau, il faut se réabonner. Une souscription toujours autorisée rattrape les révisions à la réouverture de la même session. Les branches n’héritent pas des inscriptions d’observation.

Pour les autres projections, vérifiez le mode `watch` dans `Storage.listLibraries()`, les capacités du fournisseur et les droits actuels. Les souscriptions à l’Inbox exigent une source restaurable.

## Plongements de texte et index vectoriels

Dans les réglages des modèles, choisissez un fournisseur compatible avec OpenAI et un modèle dédiés aux plongements de texte. La fonction est désactivée par défaut et le réglage est commun aux deux modes d’affectation. L’hôte envoie le texte indiqué au fournisseur seulement lors d’un appel explicite. L’extension doit déclarer la permission `model`. Les agents utilisent `await api.Library.embed(text)`.

```ts
const vector = await api.Library.embed("Les marées du port")
return vector
```

## Conteneur de travail Linux

Le conteneur utilise Alpine Linux 3.25 ARM64 (`aarch64`). La mise à niveau conserve les fichiers, les points de restauration et les branches existants. Recompilez au besoin les binaires ELF x86-64, les extensions natives Python et les dépendances natives npm pour Linux ARM64.

Une extension signée qui déclare `workspace.execute` peut accéder au conteneur de travail pendant un appel d’Action effectué par un agent doté de ce conteneur. L’autorisation couvre tout le répertoire de travail Linux et l’exécution de commandes. N’accordez ce droit qu’à des extensions de confiance. Les aperçus, les notifications ordinaires en arrière-plan et les sessions sans conteneur ne peuvent exécuter aucune commande. Le ContainerURL du stockage privé d’une extension ne permet pas non plus d’exécuter des commandes.

`Workspace.shell(input)` attend dans l’exécution courante, fusionne stdout et stderr et livre la sortie complète jusqu’à la limite de l’invité ; la dépasser échoue explicitement. `Workspace.startShell(input)` renvoie `ValueTask<ShellController,ShellOutput>`. La tâche Shell est gérée par l’Outbox de la session qui l’a lancée ; terminer l’`exec` qui l’a créée n’annule pas la tâche. Utilisez `task.watch()` pour `SharedFlow<ShellOutput>`, `task.readHistory({cursor?,limit?})` pour l’historique (omettez les arguments pour l’historique par défaut) et `task.controller.cancel()` pour demander l’annulation ; avec `const outbox = await api.Skills.open("Outbox")`, `outbox.listTasks()` et `outbox.getTask({id})` renvoient la même référence de tâche. L’état terminal conserve l’AssetURL inhérente fixée au démarrage avec la sortie complète, soumise aux autorisations de ressources ; les valeurs de sortie ne sont jamais remplacées par un Asset selon leur taille. Les anciennes API `waitShell`, `watchShell` et `cancelShell` sont supprimées, et `startShell` n’expose plus de `StateFlow`.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainerAssetURL("workspace", {})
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

L’URL du conteneur de travail est liée à l’appel courant. La sauvegarder dans les données d’une extension ne prolonge pas les droits d’exécution. Chaque Skill appelé doit déclarer sa propre permission d’exécution.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · **Français** · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
