# Extensions et Skills

Toute capacité publique suit le modèle Skill standard. Les noms de Skill utilisent PascalCase. Les Actions, Hooks et paramètres utilisent camelCase. En cas de doute, utilisez `api.Skills.list()`, puis `inspect(url)` après activation pour vérifier le contrat. Appelez le Skill via `open(url)`. L’agent passe la SkillURL listée à l’outil de modèle `activateSkill`. Une extension découvre directement ses Skills autorisés. Assets est actif par défaut pour les agents autorisés.

## Noms publics

- Le nom de paquet d’une extension contient de 1 à 150 lettres ASCII minuscules, chiffres ou points. Il commence et se termine par une lettre ou un chiffre. `example.reports2`, `7tools` et `example..reports` sont valides. L’hôte réserve `base`, `minirp`, `minichat` et les espaces de noms sous ces deux derniers, séparés par un point.
- Les Skills, les types déclarés ou importés et leurs alias locaux s’écrivent en PascalCase (`[A-Z][A-Za-z0-9]*`), comme `RoomReports` et `SavedLine2`. Les Actions, Hooks, méthodes, paramètres et champs s’écrivent en camelCase (`[a-z][A-Za-z0-9]*`), comme `readReport`, `onReport` et `roomId`. Après la première lettre, seules les lettres ASCII et les chiffres sont admis. `room_reports`, `Saved_Line` et `room-id` sont invalides.
- Dans `api.Library`, `Library` est un nom de Skill. `Selector` désigne un type et son constructeur. `constructor`, `[Symbol.asyncIterator]` et les signatures d’index TypeScript sont des constructions du langage.
- L’hôte reconnaît toujours les paquets signés sous un ancien nom. Pour publier un paquet dont l’ancien nom contient un tiret bas, choisissez un nouveau nom conforme. Le nom du paquet fait partie de l’identité signée. Mettez aussi à jour les URL et les déclarations de dépendances.

## Ripgrep : recherche et modification

Le motif de recherche et `find` contiennent de 1 à 1 048 576 unités : unités UTF-16 pour le texte, octets pour les données binaires.

Utilisez `await api.Ripgrep.search(options)` et `await api.Ripgrep.replace(options)` avec exactement une source parmi `string`, `blob`, `asset` et `path`. Les positions de texte comptent les unités UTF-16 et les positions binaires les octets. Le MIME du Blob est conservé ; l’hôte vérifie les droits sur les Asset et PathURL.

Pour les fichiers volumineux, cherchez un littéral et transmettez `start`, `end` et `version` au remplacement. ContainerFS traite en flux les modifications par plage et vérifie la version avant publication. Les recherches par expression régulière et les remplacements avec `find` chargent en mémoire les fichiers ordinaires de 128 Mio maximum. Pour les fichiers `.library`, utilisez les clés et JSON Pointer. Une bibliothèque endommagée ne peut pas être modifiée comme texte.

La recherche accepte `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset` et `mode`. Les résultats comprennent `start`, `end` et les captures ; `mode: "files"` renvoie une liste `files` paginée et `fileCount`.

Chaque modification vise l’entrée d’origine : `{start,end,replace?,expect?}` remplace un intervalle semi-ouvert ; des positions égales insèrent et l’absence de remplacement supprime. `{find,replace?,all?}` exige par défaut une correspondance unique. Les expressions régulières utilisent `{find,regex:true,replace,all?}` et acceptent `$1`, `$<name>`, `$&` et `$$`. Les modifications invalides ou conflictuelles échouent au contrôle préalable ; `dryRun` ne publie rien. Un répertoire est entièrement vérifié avant validation atomique fichier par fichier. Une modification concurrente ou une interruption peut laisser les fichiers précédents validés ; l’erreur indique le PathURL en échec.

## Commencer par un appel

Les extensions se développent en TypeScript et sont compilées en JavaScript à la publication. En Code Mode, les agents utilisent PsychoScript pour appeler les Skills qu’ils ont activés. Les deux types de clients utilisent le même contrat de Skill.

Chaque fonctionnalité publique est exportée par un Skill. Une extension peut enregistrer des gestionnaires internes et des sources d’événements. Une autre extension ne peut appeler une fonctionnalité ou s’y abonner que si le Skill qui l’exporte lui en donne l’accès. Connaître l’URL n’accorde aucun droit.

## Déclarer un Skill réservé aux extensions

Modifiez l’enregistrement `root` du magasin `manifest` dans `manifest.library`. Cet extrait omet l’identité et le point d’entrée de l’extension. Le paquet d’exemple s’appelle `example.reports`.

```json
{
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{"type": "asset", "href": "minirp://assets/example.reports/guide"}]
}
```

Chaque Skill possède sa propre Library publique en lecture seule dans le paquet. `manifest.skills` contient uniquement les AssetURL de ces bibliothèques. Chaque Library comprend six tables.

Précisez le nom et les droits dans `metadata/root`. Les contrats vont dans `actions` et `hooks`, les types locaux et externes dans `exportedTypes` et `importedTypes`, les cartes dans `cards`. Le champ `guide` peut référencer une autre Library avec `{library,table}`.

Déclarez et référencez les types sous la forme `package.Skill.Type`. Dans les deux tables, la clé est le champ `id`, par exemple `example.reports.Reports.ShiftReport`. Les alias restent locaux au code TypeScript.

Pour le SDK et le même paquet, utilisez `{id}`. Pour un paquet tiers, `dotnet run --project sdk/MiniRP.Plugin.Tool -- type identify <provider.plugin> <package.Skill.Type>` produit `{id, signer, version, digest}`. Placez l’archive signée originale dans `type-dependencies/<package>.plugin`. L’empaqueteur et le runtime vérifient l’identité du signataire, `metadata.version` et l’empreinte des dépendances de types signées pour générer la validation RPC des arguments et résultats d’Action et des valeurs de Hook. `dependencies` référence les paquets utilisés aussi à l’exécution.

`metadata/root`

```json
{
  "name": "Reports", "version": 1, "title": "Reports", "summary": "Save and refresh reports.",
  "important": "Keep credentials out of reports.",
  "access": { "plugins": ["protected"] }
}
```

## Migrer depuis une ancienne version

Enregistrez le code dans `globalThis.skills.Reports` et les rappels locaux dans `globalThis.handlers`. Le propriétaire publie les Hooks via `api.Hooks.source(skillUrl)`.

Lors de la mise à jour d’un paquet signé installé, conservez son identifiant court, son nom de paquet et son certificat de signature. Les anciens paquets restent désactivés jusqu’à leur mise à jour. Après celle-ci, le premier accès via `api.Storage.getContainerAssetURL("plugin", {scope:scope})` à un périmètre qui utilisait l’ancienne API `db` migre les données de ce périmètre. Ouvrez `data.library` via `api.ContainerFS`, puis lisez ou mettez à jour le magasin `entries` via `api.Library` avec les clés d’origine. Les enregistrements migrés contiennent `content`, `revision` et `updatedAt`. L’hôte vérifie la migration avant de basculer et conserve l’ancienne base pour permettre un retour arrière. Le contexte de l’appel détermine `session`, `chat`, `room` et `preset`. Vous pouvez toujours ouvrir séparément la `state.library` existante.

`actions/<name>.assetResult` → `true` · `AssetURL` / `AssetURL[]`

Dans `actions/report`, utilisez `"presentation":{"arguments":"report-input","result":"report-output"}` pour référencer les cartes en lecture seule de la table `cards` du même Skill. Un seul champ suffit.

## Définir les accès

- `access.plugins` accepte `private`, `protected`, `public` et un `{packageName, signer}` précis. signer est l’empreinte SHA-256 hexadécimale à 64 chiffres du certificat. L’ancien `*` signifie public. `same-signer` applique l’ancienne comparaison seulement si aucune partie ne précise de groupe ; sinon, le groupe doit aussi correspondre.
- `access.visibility` ajoute une restriction : `private` limite au propriétaire, `protected` exige le même groupe de confiance et `public` exige toujours l’autorisation du rôle ou plugin, la portée du preset et les droits sur la ressource.
- Le `groupId` du plugin utilise un domaine inversé et vaut par défaut le nom du paquet. L’hôte vérifie les empreintes et refuse un même groupe signé par un autre certificat. Un preset peut déclarer un groupe de même format, fiable uniquement dans ce preset ; par défaut son UUID l’isole. Copier un preset ou reprendre un nom ne donne pas les droits du groupe. `base` est réservé.
- Les méthodes reçoivent `(input, api)`. `api.Harness.selfUUID` et `callerUUID` identifient le sujet courant et l’appelant direct ; `execution` et `callerExecution` identifient leurs exécutions. Utilisez `await api.Harness.getCaller()` ou `await api.Harness.getExecution(id)` pour consulter l’exécution actuelle ou directement en amont. Les appels imbriqués n’héritent pas des droits plus en amont. Un UUID n’est pas un justificatif.
- `access.agents` énumère les rôles d’agent. En l’absence du champ, les agents ne voient pas le Skill. Un agent doit avoir un rôle de la liste et activer le Skill pour l’utiliser.
- Les deux groupes peuvent être combinés. L’environnement d’exécution vérifie aussi la signature, l’état d’installation et le périmètre du préréglage. Le passage d’un AssetURL reste soumis aux règles d’accès de l’Asset.

## Trouver et utiliser un Skill depuis une extension

Ouvrez le Skill avec `await api.Skills.open(nameOrURL)`. En cas d’homonymie, utilisez la SkillURL complète. Les Hooks sont des champs en lecture seule du client.

L’hôte recherche les littéraux texte en flux avec options de casse, de contexte et de pagination ; les lignes de contexte très longues restent en mémoire. Les recherches par expression régulière et les remplacements restent soumis à la limite par ressource. La syntaxe est de type JavaScript, avec de possibles différences dans certains cas limites entre l’hôte et l’exécution locale.

Harness et les plugins intégrés suivent le même contrat. Enregistrez les Actions C# publiques et les champs `SkillHook<T>` en lecture seule dans le Skill propriétaire. La découverte, la liaison, l’exécution, la lecture et les abonnements utilisent ce contrat et vérifient les droits de l’appelant. Les raccourcis utilisent le même client de Skill autorisé. Les adresses internes et les accès privilégiés ne peuvent contourner ni l’enregistrement ni l’autorisation.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** Enregistrer un rapport et renvoyer la valeur enregistrée. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Émettre le dernier rapport après l’enregistrement. */
    readonly ready: HookField<{ line: string }>
}
```

Enregistrez le code dans `globalThis.skills.Reports` et les rappels locaux dans `globalThis.handlers`. Le propriétaire publie les Hooks via `api.Hooks.source(skillUrl)`.

```ts
const skillUrl = {type:"skill",href:"minirp://skills/example.reports/Reports"} as const
const output = api.Hooks.source<Reports>(skillUrl)
await output.ready.emit({ line: "Relève terminée" })
```

Ouvrez le Skill avec `await api.Skills.open(nameOrURL)`. En cas d’homonymie, utilisez la SkillURL complète. Les Hooks sont des champs en lecture seule du client.

```ts
const reports = await api.Skills.open<Reports>(skillUrl)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "Relève terminée" })
const after = await update
```

`current()` lit la valeur actuelle et renvoie `undefined` avant la première émission. `next()` attend une valeur émise après l’appel. L’état est isolé par préréglage, instance d’installation et champ. Il est conservé en mémoire uniquement. Un rechargement ou un redémarrage l’efface. Écrivez dans une Library pour le conserver.

## Choisir le type de consommation

```ts
for await (const report of api.Hooks.stateFlow(reports.ready)) {
    if (report.line === "Relève terminée") break
}
```

- `stateFlow(field)` propose `current()`. La première itération lit l’état existant. Ensuite, les valeurs identiques sont fusionnées et un consommateur lent ne reçoit que le dernier état.
- `sharedFlow(field)` reçoit les nouvelles valeurs à partir de la première demande de l’élément suivant. Il conserve les doublons et ne rejoue pas l’état courant. Chaque itérateur dispose d’un tampon de 64 valeurs et conserve l’ordre et le préfixe d’origine ; si de nouvelles valeurs arrivent une fois le tampon plein, la consommation du préfixe mis en tampon se termine par un `FlowGapError` (`code: "flow_gap"`, `needsResync: true`, `skipped` est le nombre de valeurs sautées) et ferme cet itérateur, sans yield du manque comme valeur métier. `stateFlow` fusionne toujours vers le dernier état.
- Quittez la lecture avec `break` ou avec `return()` sur l’itérateur. L’hôte libère les lecteurs restants à la fin d’un appel d’extension ou d’une exécution d’`exec`. Un flux à chaud ne se termine pas seul.

`current()` lit le dernier état, ou `undefined` avant la première émission. `next()` attend une nouvelle valeur. `api.Hooks.stateFlow(field)` transmet l’état courant puis les mises à jour fusionnées. `api.Hooks.sharedFlow(field)` transmet les nouveaux événements, y compris les doublons. Pour recevoir les résultats entre les tours, passez un Flow pris en charge par l’hôte à `api.Communications.subscribeFlow({flow})` et conservez son `id` pour `unsubscribeFlow({id})`. La réouverture de la même session restaure l’abonnement. Un nouvel avis demande le réveil de l’agent, sous réserve des pauses et des autorisations.

```ts
const reports = await api.Skills.open({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const flow = api.Hooks.sharedFlow(reports.ready)
const {id} = await api.Communications.subscribeFlow({flow})
return id
```

Lorsqu’un abonnement Shared de `Library.watch` d’une Room ou d’une Preset Library rencontre un historique d’observation hors de la fenêtre de rétention, une réinitialisation d’epoch ou une discontinuité d’historique, l’Inbox reçoit un avis de manque uniquement localisé : `kind: "gap"`, `needsResync: true` et `reason` vaut `"retention"`, `"epoch"` ou `"discontinuity"`. Il ne porte aucune charge métier et la Library `flows` ne contient aucune fausse valeur pour ce manque. Après l’émission de l’avis, l’hôte avance le curseur de l’abonnement jusqu’à la révision courante ; l’appelant relit la Library courante, puis consomme les événements suivants. Que le `seq` global du Hook journal saute entre différentes sources est normal ; des nombres non contigus ne suffisent pas à signaler un manque.

## Distinguer les variantes des paramètres et des résultats

Déclarez de 2 à 32 variantes d’objet dans une seule signature de méthode. Donnez à chaque variante un champ obligatoire exclusif ou utilisez un champ obligatoire commun avec une valeur littérale distincte par variante.

```ts
type Source = { string: string } | { blob: Blob } | { asset: AssetURL } | { path: PathURL }
type Result = { kind: "ok", size: number } | { kind: "error", message: string }
interface Inspector {
  inspect(input: Source): Promise<Result>
}
```

Les plugins et Code Mode utilisent le même contrat. Les champs obligatoires manquants, les mélanges de variantes et les champs supplémentaires sont refusés. Les URL indiquent le type de ressource sans accorder de droits. Transmettez les données binaires directement sous forme de Blob, Uint8Array ou ArrayBuffer.

## Abonnements statiques

`actions.subscriptions` · `source: HookURL` → `target: {skill: SkillURL, method: string}`

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"skill":{"type":"skill","href":"minirp://skills/example.reader/Archive"},"method":"receive"}
}]
```

L’environnement d’exécution gère les files de livraison, les délais et les exceptions séparément pour chaque extension. Avant de publier une notification Hook statique, il réserve une place dans la file pour chaque abonné à livrer ; si une file est pleine, la publication échoue avant de produire des effets, afin que l’appelant puisse réessayer, et une notification n’est plus acceptée tout en ignorant un abonnement statique. Un abonnement n’accorde ni permission RPC à l’émetteur ni droit supplémentaire sur les Assets.

Vous pouvez aussi associer les événements du cycle de vie de l’hôte, via `actions.subscriptions`, à une Action du paquet qui renvoie `Promise<void>`. Par exemple, associez `minirp://hooks/minirp.app/chat-loaded` à `observe(input: {name: string})`. L’hôte détermine les champs accessibles en fonction du périmètre du préréglage et des permissions, puis livre les champs demandés par le paramètre du gestionnaire. Les anciennes liaisons `hooks` du manifeste restent utilisables pour les appels locaux. Si les deux existent pour un événement, l’abonnement typé est prioritaire.

## Lire la documentation au besoin

Consultez `await api.Skills.inspect("CodeMode")` pour les types communs du SDK ou indiquez le nom d’un Skill autorisé. Recherchez l’entrée dans `exportedTypes` ou `importedTypes` par sa clé complète `package.Skill.Type`.

```ts
await using doc = await api.Library.read(skill.documentation)
return (await Selector.where(Selector.key().eq("report")).select(doc.tables.actions).result())[0]
```

Utilisez `await using` pour gérer une portée Library. Appelez `api.Library.read(url)` pour lire ou `api.Library.modify(url)` pour modifier. À la sortie de la portée, `await using` appelle automatiquement `finish()` et valide les modifications réussies. Une opération Library en échec annule la transaction. Récupérez l’URL via `api.Storage.getLibraryAssetURL(kind, scope)` ou une référence de documentation. L’hôte revérifie l’accès à chaque utilisation.

Consultez aussi le [répertoire des Skills intégrés](host-skills.md), les [fichiers et Libraries](library.md) et les [instructions d’empaquetage et de vérification](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · **Français** · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
