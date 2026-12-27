# Extensions et Skills

Toute capacité publique suit le modèle Skill standard. Les noms de Skill utilisent PascalCase. Les Actions, Hooks et paramètres utilisent camelCase. En cas de doute, utilisez `api.Skills.list()`, puis `inspect(url)` après activation pour vérifier le contrat. Appelez le service via `open(url)`. L’agent passe la SkillURL listée à l’outil de modèle `activateSkill`. Une extension découvre directement ses Skills autorisés. Assets est actif par défaut pour les agents autorisés.

## Ripgrep : recherche et modification

Le motif de recherche et `find` contiennent de 1 à 1 048 576 unités : unités UTF-16 pour le texte, octets pour les données binaires.

Utilisez `await api.Ripgrep.search(options)` et `await api.Ripgrep.replace(options)` avec exactement une source parmi `string`, `blob`, `asset` et `path`. Les positions de texte comptent les unités UTF-16 et les positions binaires les octets. Le MIME du Blob est conservé ; l’hôte vérifie les droits sur les Asset et PathURL.

Pour les fichiers volumineux, cherchez un littéral et transmettez `start`, `end` et `version` au remplacement. ContainerFS traite en flux les modifications par plage et vérifie la version avant publication. Les recherches par expression régulière et les remplacements avec `find` chargent en mémoire les fichiers ordinaires de 128 Mio maximum. Pour les fichiers `.library`, utilisez les clés et JSON Pointer. Une bibliothèque endommagée ne peut pas être modifiée comme texte.

La recherche accepte `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset` et `mode`. Les résultats comprennent `start`, `end` et les captures ; `mode: "files"` renvoie une liste `files` paginée et `fileCount`.

Chaque modification vise l’entrée d’origine : `{start,end,replace?,expect?}` remplace un intervalle semi-ouvert ; des positions égales insèrent et l’absence de remplacement supprime. `{find,replace?,all?}` exige par défaut une correspondance unique. Les expressions régulières utilisent `{find,regex:true,replace,all?}` et acceptent `$1`, `$<name>`, `$&` et `$$`. Les modifications invalides ou conflictuelles échouent au contrôle préalable ; `dryRun` ne publie rien. Un répertoire est entièrement vérifié avant validation atomique fichier par fichier. Une modification concurrente ou une interruption peut laisser les fichiers précédents validés ; l’erreur indique le PathURL en échec.

## Commencer par un appel

Les extensions se développent en TypeScript et sont compilées en JavaScript à la publication. En Code Mode, les agents utilisent PsychoScript pour appeler les Skills qu’ils ont activés. Les deux types de clients utilisent le même contrat de service.

Chaque fonctionnalité publique est exportée par un Skill. Une extension peut enregistrer des gestionnaires internes et des sources d’événements. Une autre extension ne peut appeler une fonctionnalité ou s’y abonner que si le Skill qui l’exporte lui en donne l’accès. Connaître l’URL n’accorde aucun droit.

## Déclarer un Skill réservé aux extensions

Modifiez l’enregistrement `root` du magasin `manifest` dans `manifest.library`. Cet extrait omet l’identité et le point d’entrée de l’extension. Le paquet d’exemple s’appelle `example.reports`.

```json
{
  "actions": {
    "services": { "reports": { "source": "index.ts", "interface": "Reports" } }
  },
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{
    "name": "Reports",
    "description": "Enregistrer et actualiser les rapports.",
    "important": "Ne placez pas d’identifiants dans les rapports.",
    "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" },
    "access": { "plugins": ["protected"] },
    "service": { "type": "action", "href": "minirp://actions/example.reports/reports" }
  }]
}
```

Chaque service public appartient à un seul Skill. Un service qui fournit uniquement des événements déclare des champs d’événement en lecture seule dans son interface. Le champ `access` du Skill définit les règles d’accès du service. La Library de documentation est publique. N’y placez pas de contenu privé.

## Migrer depuis une ancienne version

Les anciens champs `skills[].exports`, `skills[].tools`, `agents` et `instructions` empêchent la publication. Convertissez les opérations métier en méthodes de service TypeScript, placez les rôles dans `access.agents` et décrivez les procédures et les paramètres dans la Library de documentation. Appelez chaque méthode directement par son nom, comme `(await api.Skills.open({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })).report({line:"Relève terminée"})`. Le nom est résolu dans le Skill courant.

Lors de la mise à jour d’un paquet signé installé, conservez son identifiant court, son nom de paquet et son certificat de signature. Les anciens paquets restent désactivés jusqu’à leur mise à jour. Après celle-ci, le premier accès via `api.Storage.getContainer("plugin", scope)` à un périmètre qui utilisait l’ancienne API `db` migre les données de ce périmètre. Ouvrez `data.library` via `api.ContainerFS`, puis lisez ou mettez à jour le magasin `entries` via `api.Library` avec les clés d’origine. Les enregistrements migrés contiennent `content`, `revision` et `updatedAt`. L’hôte vérifie la migration avant de basculer et conserve l’ancienne base pour permettre un retour arrière. Le contexte de l’appel détermine `session`, `chat`, `room` et `preset`. Vous pouvez toujours ouvrir séparément la `state.library` existante.

Pour renvoyer des ressources autorisées, listez dans `assetResults` les méthodes qui renvoient un AssetURL ou un tableau d’AssetURL. L’hôte vérifie les ressources renvoyées et rend les ressources d’entrée accessibles seulement pendant l’appel courant. Pour renvoyer un fichier de stockage d’extension encore ouvert, son descripteur doit disposer de `read` et de `ownership`. Avant la fin de l’appel, l’hôte copie le contenu dans un instantané en lecture seule. L’agent courant peut le lire pendant sept jours. Les sorties temporaires produites par Media ou Network peuvent être renvoyées de la même manière. Les fichiers du conteneur de travail et les fichiers gérés par l’hôte ne peuvent pas être délégués ainsi.

Pour afficher des cartes, utilisez des noms de méthodes comme clés de `display` et configurez des titres traduits et des références `presentation` vers des cartes en lecture seule. `assetResults` et `display` doivent désigner des méthodes du contrat de service. `stateEntries` et `cards` continuent de limiter les projections d’état et cartes disponibles.

## Définir les accès

- `access.plugins` accepte `private`, `protected`, `public` et un `{packageName, signer}` précis. signer est l’empreinte SHA-256 hexadécimale à 64 chiffres du certificat. L’ancien `*` signifie public. `same-signer` applique l’ancienne comparaison seulement si aucune partie ne précise de groupe ; sinon, le groupe doit aussi correspondre.
- `access.visibility` ajoute une restriction : `private` limite au propriétaire, `protected` exige le même groupe de confiance et `public` exige toujours l’autorisation du rôle ou plugin, la portée du preset et les droits sur la ressource.
- Le `groupId` du plugin utilise un domaine inversé et vaut par défaut le nom du paquet. L’hôte vérifie les empreintes et refuse un même groupe signé par un autre certificat. Un preset peut déclarer un groupe de même format, fiable uniquement dans ce preset ; par défaut son UUID l’isole. Copier un preset ou reprendre un nom ne donne pas les droits du groupe. `base` est réservé.
- Les méthodes reçoivent `(input, api)`. `api.Harness.selfUUID` et `callerUUID` identifient le sujet courant et l’appelant direct ; `execution` et `callerExecution` identifient leurs exécutions. Utilisez `await api.Harness.getCaller()` ou `await api.Harness.getExecution(id)` pour consulter l’exécution actuelle ou directement en amont. Les appels imbriqués n’héritent pas des droits plus en amont. Un UUID n’est pas un justificatif.
- `access.agents` énumère les rôles d’agent. En l’absence du champ, les agents ne voient pas le Skill. Un agent doit avoir un rôle de la liste et activer le Skill pour l’utiliser.
- Les deux groupes peuvent être combinés. L’environnement d’exécution vérifie aussi la signature, l’état d’installation et le périmètre du préréglage. Le passage d’un AssetURL reste soumis aux règles d’accès de l’Asset.

## Trouver et utiliser un Skill depuis une extension

Le service déclare ses Actions comme des méthodes qui renvoient des Promises et ses flux comme des champs en lecture seule. Importez explicitement `HookField` depuis le SDK. Ses seules méthodes sont `current()` et `next()`. Les adaptateurs Flow du SDK implémentent le protocole standard d’itération asynchrone.

L’hôte recherche les littéraux texte en flux avec options de casse, de contexte et de pagination ; les lignes de contexte très longues restent en mémoire. Les recherches par expression régulière et les remplacements restent soumis à la limite par ressource. La syntaxe est de type JavaScript, avec de possibles différences dans certains cas limites entre l’hôte et l’exécution locale.

Harness et les plugins intégrés suivent le même contrat. Enregistrez les Actions C# publiques et les champs `SkillHook<T>` en lecture seule dans le Skill propriétaire. La découverte, la liaison, l’exécution, la lecture et les abonnements utilisent ce contrat et vérifient les droits de l’appelant. Les raccourcis utilisent le même Stub autorisé. Les adresses internes et les accès privilégiés ne peuvent contourner ni l’enregistrement ni l’autorisation.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** Enregistrer un rapport et renvoyer la valeur enregistrée. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Émettre le dernier rapport après l’enregistrement. */
    readonly ready: HookField<{ line: string }>
}
```

L’extension émettrice implémente `report` dans `globalThis.services.reports`. Le producteur obtient un `StateSource<T>` en écriture seule via l’URL de son service. Chaque champ dispose uniquement de `emit`. La Promise se résout lorsque l’hôte accepte l’état, sans attendre les consommateurs.

```ts
const service = {type:"action", href:"minirp://actions/example.reports/reports"} as const
const output = api.Hooks.source<Reports>(service)
await output.ready.emit({ line: "Relève terminée" })
```

L’extension consommatrice obtient le même Stub via `api.Actions.stub<Reports>(service)` ou `await api.Skills.open<Reports>(skill.url)`. Utilisez `async` et `await` pour traiter les résultats et les erreurs des Actions.

```ts
const reports = api.Actions.stub<Reports>(service)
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

Dans `actions.subscriptions` du récepteur, associez l’URL du champ à une Action déclarée dans son paquet. L’URL du champ et son contrat figurent dans `hooks/<fieldName>` de la Library de documentation. Le champ de l’exemple utilise la clé `hooks/ready`. Dans cet exemple, `receive(input: {line: string}): Promise<void>` appartient au service `archive` du récepteur. Ce service doit disposer de son propre Skill, de règles d’accès et d’une documentation. Les valeurs primitives et les tableaux sont transmis à l’Action sous la forme `{value: T}`.

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"service":{ "type": "action", "href": "minirp://actions/example.reader/archive" },"method":"receive"}
}]
```

L’environnement d’exécution gère les files de livraison, les délais et les exceptions séparément pour chaque extension. Avant de publier une notification Hook statique, il réserve une place dans la file pour chaque abonné à livrer ; si une file est pleine, la publication échoue avant de produire des effets, afin que l’appelant puisse réessayer, et une notification n’est plus acceptée tout en ignorant un abonnement statique. Un abonnement n’accorde ni permission RPC à l’émetteur ni droit supplémentaire sur les Assets.

Vous pouvez aussi associer les événements du cycle de vie de l’hôte, via `actions.subscriptions`, à une Action du paquet qui renvoie `Promise<void>`. Par exemple, associez `minirp://hooks/minirp.app/chat-loaded` à `observe(input: {name: string})`. L’hôte détermine les champs accessibles en fonction du périmètre du préréglage et des permissions, puis livre les champs demandés par le paramètre du gestionnaire. Les anciennes liaisons `hooks` du manifeste restent utilisables pour les appels locaux. Si les deux existent pour un événement, l’abonnement typé est prioritaire.

## Lire la documentation au besoin

La Library de documentation utilise quatre magasins : `documentation/root` contient un guide non vide, `actions/<actionName>` les contrats d’Action, `hooks/<fieldName>` les contrats de Hook sans préfixe `event:` et `properties/<propertyName>` les propriétés locales. L’auteur fournit `description`, éventuellement `usage`, et le tableau de chaînes `examples` ; à la publication, l’empaqueteur remplit les champs de contrat depuis le service TypeScript compilé et refuse tout enregistrement absent, superflu, renommé ou divergent. La version 3 ne lit jamais l’ancien magasin `methods`.

```ts
await using doc = await api.Library.read(skill.documentation)
return await doc.get("actions", "report")
```

Utilisez `await using` pour gérer une portée Library. Appelez `api.Library.read(url)` pour lire ou `api.Library.transform(url)` pour modifier. À la sortie de la portée, `await using` appelle automatiquement `finish()` et valide les modifications réussies. Une opération Library en échec annule la transaction. Récupérez l’URL via `api.Storage.getLibrary(kind, scope)` ou une référence de documentation. L’hôte revérifie l’accès à chaque utilisation.

Consultez aussi le [répertoire des Skills intégrés](host-skills.md), les [fichiers et Libraries](library.md) et les [instructions d’empaquetage et de vérification](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · **Français** · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
