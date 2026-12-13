# Extensions et Skills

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
    "name": "reports",
    "description": "Enregistrer et actualiser les rapports.",
    "important": "Ne placez pas d’identifiants dans les rapports.",
    "documentation": "minirp://assets/example.reports/guide",
    "access": { "plugins": ["same-signer"] },
    "service": "minirp://actions/example.reports/reports"
  }]
}
```

Chaque service public appartient à un seul Skill. Un service qui fournit uniquement des événements déclare des champs d’événement en lecture seule dans son interface. Le champ `access` du Skill définit les règles d’accès du service. La Library de documentation est publique. N’y placez pas de contenu privé.

## Migrer depuis une ancienne version

Les anciens champs `skills[].exports`, `skills[].tools`, `agents` et `instructions` empêchent la publication. Convertissez les opérations métier en méthodes de service TypeScript, placez les rôles dans `access.agents` et décrivez les procédures et les paramètres dans la Library de documentation. Appelez chaque méthode directement par son nom, comme `skills["room-status-status"].report({line:"Relève terminée"})`. Le nom est résolu dans le Skill courant.

Lors de la mise à jour d’un paquet signé installé, conservez son identifiant court, son nom de paquet et son certificat de signature. Les anciens paquets restent désactivés jusqu’à leur mise à jour. Après celle-ci, le premier accès via `storage.plugin(scope)` à un périmètre qui utilisait l’ancienne API `db` migre les données de ce périmètre. Ouvrez `data.library` via `containerFS`, puis lisez ou mettez à jour le magasin `entries` via `library` avec les clés d’origine. Les enregistrements migrés contiennent `content`, `revision` et `updatedAt`. L’hôte vérifie la migration avant de basculer et conserve l’ancienne base pour permettre un retour arrière. Le contexte de l’appel détermine `session`, `chat`, `room` et `preset`. Vous pouvez toujours ouvrir séparément la `state.library` existante.

Pour renvoyer des ressources autorisées, listez dans `assetResults` les méthodes qui renvoient un AssetURL ou un tableau d’AssetURL. L’hôte vérifie les ressources renvoyées et rend les ressources d’entrée accessibles seulement pendant l’appel courant. Pour renvoyer un fichier de stockage d’extension encore ouvert, son descripteur doit disposer de `read` et de `ownership`. Avant la fin de l’appel, l’hôte copie le contenu dans un instantané en lecture seule. L’agent courant peut le lire pendant sept jours. Les sorties temporaires produites par Media ou Network peuvent être renvoyées de la même manière. Les fichiers du conteneur de travail et les fichiers gérés par l’hôte ne peuvent pas être délégués ainsi.

Pour afficher des cartes, utilisez des noms de méthodes comme clés de `display` et configurez des titres traduits et des références `presentation` vers des cartes en lecture seule. `assetResults` et `display` doivent désigner des méthodes du contrat de service. `stateEntries` et `cards` continuent de limiter les projections d’état et cartes disponibles.

## Définir les accès

- `access.plugins` accepte `"same-signer"`, une paire `{packageName, signer}` précise et la valeur explicite `"*"`. L’empreinte de signature est une valeur SHA-256 de 64 chiffres hexadécimaux.
- `access.agents` énumère les rôles d’agent. En l’absence du champ, les agents ne voient pas le Skill. Un agent doit avoir un rôle de la liste et activer le Skill pour l’utiliser.
- Les deux groupes peuvent être combinés. L’environnement d’exécution vérifie aussi la signature, l’état d’installation et le périmètre du préréglage. Le passage d’un AssetURL reste soumis aux règles d’accès de l’Asset.

## Trouver et utiliser un Skill depuis une extension

Le service déclare ses Actions comme des méthodes qui renvoient des Promises et ses flux comme des champs en lecture seule. Importez explicitement `AsyncIterable` depuis le SDK. Ses seules méthodes sont `current()` et `next()`. Les adaptateurs Flow du SDK implémentent le protocole standard d’itération asynchrone.

```ts
import type { AsyncIterable } from "@minirp/plugin-sdk"

interface Reports {
    /** Enregistrer un rapport et renvoyer la valeur enregistrée. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Émettre le dernier rapport après l’enregistrement. */
    readonly ready: AsyncIterable<{ line: string }>
}
```

L’extension émettrice implémente `report` dans `globalThis.services.reports`. Le producteur obtient un `StateSource<T>` en écriture seule via l’URL de son service. Chaque champ dispose uniquement de `emit`. La Promise se résout lorsque l’hôte accepte l’état, sans attendre les consommateurs.

```ts
const service = "minirp://actions/example.reports/reports"
const output = api.hooks.source<Reports>(service)
await output.ready.emit({ line: "Relève terminée" })
```

L’extension consommatrice obtient le même Stub via `api.actions.stub<Reports>(service)` ou `await api.skills.open<Reports>(skill.url)`. Utilisez `async` et `await` pour traiter les résultats et les erreurs des Actions.

```ts
const reports = api.actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "Relève terminée" })
const after = await update
```

`current()` lit la valeur actuelle et renvoie `undefined` avant la première émission. `next()` attend une valeur émise après l’appel. L’état est isolé par préréglage, instance d’installation et champ. Il est conservé en mémoire uniquement. Un rechargement ou un redémarrage l’efface. Écrivez dans une Library pour le conserver.

## Choisir le type de consommation

```ts
for await (const report of api.hooks.stateFlow(reports.ready)) {
    if (report.line === "Relève terminée") break
}
```

- `stateFlow(field)` propose `current()`. La première itération lit l’état existant. Ensuite, les valeurs identiques sont fusionnées et un consommateur lent ne reçoit que le dernier état.
- `sharedFlow(field)` reçoit les nouvelles valeurs à partir de la première demande de l’élément suivant. Il conserve les doublons et ne rejoue pas l’état courant. Chaque itérateur dispose d’un tampon de 64 valeurs et abandonne la plus ancienne lorsqu’il est plein.
- Quittez la lecture avec `break` ou avec `return()` sur l’itérateur. L’hôte libère les lecteurs restants à la fin d’un appel d’extension ou d’une exécution d’`exec`. Un flux à chaud ne se termine pas seul.

Après l’activation du Skill, les agents utilisent les mêmes champs et le même Stub. Dans Code Mode, utilisez `hooks.stateFlow` et `hooks.sharedFlow`. Pour recevoir des notifications entre les tours, abonnez-vous ou désabonnez-vous explicitement via le Skill communications. Les notifications et l’état courant sont gérés séparément.

```ts
const info = await inspect_skill("example-reports")
const reports = actions.stub(info.service)
await hooks.watch(reports.ready)
// Pour se désabonner, appeler await hooks.unwatch(reports.ready)
```

## Abonnements statiques

Dans `actions.subscriptions` du récepteur, associez l’URL du champ à une Action déclarée dans son paquet. Le nom du service et l’URL du champ figurent dans le magasin `methods` de la Library de documentation. La clé du champ dans l’exemple est `event:ready`. Dans cet exemple, `receive(input: {line: string}): Promise<void>` appartient au service `archive` du récepteur. Ce service doit disposer de son propre Skill, de règles d’accès et d’une documentation. Les valeurs primitives et les tableaux sont transmis à l’Action sous la forme `{value: T}`.

```json
{
  "minirp://hooks/example.reports/ready": {
    "service": "minirp://actions/example.reader/archive",
    "method": "receive"
  }
}
```

L’environnement d’exécution gère les files de livraison, les délais et les exceptions séparément pour chaque extension. Une file saturée entraîne l’abandon de la livraison statique. Un abonnement n’accorde ni permission RPC à l’émetteur ni droit supplémentaire sur les Assets.

Vous pouvez aussi associer les événements du cycle de vie de l’hôte, via `actions.subscriptions`, à une Action du paquet qui renvoie `Promise<void>`. Par exemple, associez `minirp://hooks/minirp.app/chat-loaded` à `observe(input: {name: string})`. L’hôte détermine les champs accessibles en fonction du périmètre du préréglage et des permissions, puis livre les champs demandés par le paramètre du gestionnaire. Les anciennes liaisons `hooks` du manifeste restent utilisables pour les appels locaux. Si les deux existent pour un événement, l’abonnement typé est prioritaire.

## Lire la documentation au besoin

La Library de documentation doit contenir une description non vide dans l’enregistrement `root` du magasin `documentation`, par exemple `{"body":"L’événement ready avertit les abonnés après une actualisation."}`. Placez-y les instructions d’usage, les contraintes et les exemples. À la publication, l’hôte écrit l’interface TypeScript, JSDoc et les références aux Hooks dans `methods` de la copie signée et conserve les autres magasins de l’auteur. Réservez `methods` au compilateur. Recherchez les entrées RPC par le nom de la méthode et les Hooks par des clés telles que `event:ready`.

```ts
const doc = await api.library.open(skill.documentation)
try {
    return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("report"))
} finally {
    await doc.close()
}
```

L’agent appelle d’abord `activate_skill`, puis utilise `await inspect_skill(id)` dans son prochain `exec` pour obtenir l’URL de la documentation. `skills.library.transaction` permet de lire les enregistrements nécessaires. Seuls les méta-Skills skill-management et codemode fournissent des outils au modèle.

Consultez aussi le [répertoire des Skills intégrés](host-skills.md), les [fichiers et Libraries](library.md) et les [instructions d’empaquetage et de vérification](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · **Français** · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
