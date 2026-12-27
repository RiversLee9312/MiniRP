<a id="topic-1"></a>

# Compétences et réglages

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · **Français** · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

```js
return (await api.Skills.list()).map(({url, active}) => ({url, active}))
```

Passez l’URL fournie par `api.Skills.list()` dans le tableau `names` de l’outil du modèle. Les gestionnaires d’extension utilisent l’`api` reçue pour leur appel et ouvrent les Skills autorisés directement avec `api.Skills.open(url)`. Dans les deux contextes, `api.Skills.inspect(url)` renvoie les Actions et les Hooks autorisés par nom. Les Actions décrivent les paramètres et résultats. Les Hooks décrivent le type d’état et l’URL d’abonnement. Lisez le champ Hook du Stub lié avec `current()`, `next()` ou un adaptateur Flow. La documentation partagée contient les membres que l’appelant peut lire.

Une propriété directe non ambiguë comme `api.Ripgrep` référence le même Stub que `await api.Skills.open("Ripgrep")` ou la SkillURL. Pour un Skill doté d’un service, `api.Actions.stub(service)` renvoie ce même Stub. Utilisez la SkillURL complète en cas de noms courts identiques.

Le champ de réflexion `kind` indique comment appeler un membre. Les Action RPC ordinaires renvoient une Promise, les Action de flux un AsyncIterable, et les membres déclarés StateFlow ou SharedFlow respectent leur contrat Flow respectif. Une Action standard peut aussi renvoyer un Flow : son type de résultat enregistre `format: "action-flow"` et `resultFlow`, et les scripts reçoivent un StateFlow ou SharedFlow lié à l’exécution courante ; un AsyncIterable ordinaire n’est pas un Flow. Une Action standard peut aussi utiliser le contrat Task unifié : `Task<Controller>` ou `ValueTask<Controller, State>` ; toutes les tâches fournissent `task.controller.cancel()`, et seules les tâches avec état fournissent `task.watch()` et `task.readHistory({cursor?,limit?})`. `kind` est un type de tâche enregistré et ouvert. Les seules opérations publiques d’Outbox sont `api.Outbox.listTasks()` et `api.Outbox.getTask({id})` : `listTasks()` renvoie le `Task[]` complet, y compris les tâches enregistrées par des extensions, et `getTask({id})` renvoie la même référence Task appelable sans intégrer d’état ni de tableau d’historique. Les `items` de l’historique et le `SharedFlow` exposent le même type State. Les State génériques sont `ShellOutput`, `ExecOutput` et `SubagentOutput`. `Workspace.startShell()` renvoie `ValueTask<ShellController,ShellOutput>` et n’expose plus de `StateFlow` ; les anciennes `Communications.outboxStatus`/`cancelCall` et `watchRun`/`cancelRun` de `Subagents` ne sont plus publics. Les fonctions auxiliaires locales du SDK comme `Actions.stub` sont synchrones. Le SDK déclare comme facultatives les capacités dépendant du rôle, de l’activation, du fournisseur ou des autorisations. Vérifiez-les avec `Skills.open`, `Skills.inspect` ou la présence du membre avant l’appel.

Harness et les extensions intégrées passent par le Skill propriétaire pour enregistrer et lier les Actions et les Hooks publics. La découverte, la documentation, la liaison, l’exécution et les abonnements utilisent le même contrat enregistré. Les raccourcis de l’hôte utilisent la même liaison autorisée. Voir [Extensions et Skills](foundations.md).

<a id="skill-description"></a>

La `description` des Skills activés par défaut figure dans les instructions système dès la première requête au modèle. Les Skills visibles encore inactifs fournissent un résumé. Utilisez l’outil distinct `activateSkill` pour les activer à partir de la requête suivante.

Indiquez en une phrase dans `description` quand utiliser le Skill. Ajoutez au besoin une courte liste de points.

- La séquence d’appels principale, avec la première Action et l’étape suivante.
- Le comportement qui prête le plus à confusion, par exemple le moment où une demande acceptée se termine.
- Les contraintes qui affectent son utilisation, comme la portée, les effets de bord et les droits. Réservez `important` aux rappels critiques.

Indiquez l’AssetURL de la Library publique de documentation dans `documentation`. L’hôte le fournit avec le Skill actif. Documentez chaque Action, Hook et propriété locale dans `actions/<actionName>`, `hooks/<fieldName>` et `properties/<propertyName>` avec `description`, `usage` facultatif et `examples` ; placez le guide dans `documentation/root`. Décrivez les membres dans le JSDoc TypeScript. À la publication, l’empaqueteur remplit les champs de contrat depuis le service TypeScript et refuse tout enregistrement absent, superflu ou divergent.

```json
{
  "name": "Reports",
  "description": "Record a shift handoff.\n- Submit it with report.\n- Read ready for the saved status. It starts empty.",
  "important": "Keep credentials out of reports.",
  "access": {"agents":["chat"]},
  "service": { "type": "action", "href": "minirp://actions/example.reports/reports" },
  "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" }
}
```

Dans le Code Mode de l’agent, appelez `activateSkill` avec `{"names":[{"type":"skill","href":"minirp://skills/example.reports/Reports"}]}`. Lisez l’entrée voulue au prochain `exec`.

```js
const skill = { type: "skill", href: "minirp://skills/example.reports/Reports" }
const {documentation: url} = await api.Skills.inspect(skill)
await using db = await api.Library.read(url)
return await db.get("actions", "report")
```


[TypeScript → Skill](getting-started.md) · [SDK](README.md)

<a id="topic-3"></a>

## Présentation des traces d’outils

Complétez la déclaration `skills[].display.<method>` avec `presentation` pour afficher des cartes OpenUI en lecture seule dans les traces sur Android et WebUI. `arguments` et `result` désignent les cartes d’arguments et de résultat ; une seule suffit. Dans la liste `cards` au premier niveau du même manifeste signé, ces valeurs désignent le champ `id`. Vous pouvez les déclarer séparément des cartes de réponse ordinaire. Omettez `state` sur les cartes de trace.

Par exemple, l’outil `report` déclare `"presentation": {"arguments":"report-input", "result":"report-output"}`. Déclarez les cartes correspondantes dans le même manifeste.

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` contient les arguments ou le résultat de cet appel. Après analyse JSON, la valeur est transmise comme objet, tableau, nombre, booléen, chaîne ou `null`. Un outil renvoyant du texte simple fournit une chaîne. Dans l’exemple, les arguments contiennent `line` et le résultat `value.line`.
- `$tool` est le nom d’outil complet fourni par l’hôte, par exemple `report`. `$phase` vaut `arguments` ou `result`.
- `$title` est le titre résolu dans la langue actuelle, directement affichable. `$locale` est l’étiquette de langue demandée, ou une chaîne vide si elle est absente.
- Déclarez `labels` dans la carte puis lisez les titres de champs et indications traduits avec `$labels.<key>`. Les cartes de réponse ordinaires utilisent le même [contrat de localisation](state.md#topic-4).
- Composants de trace : `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title` et `ToolFacts`. La page en lecture seule désactive les interactions ; la politique de sécurité bloque réseau, images, Assets et Workers. Les expressions pures peuvent calculer des valeurs à afficher. Passez arguments et résultats comme données et gardez le programme OpenUI signé fixe.
- Le modèle reçoit les définitions et valeurs de retour originales. La trace conserve le texte brut des arguments et du résultat pour la copie. Sans présentation déclarée, si la carte est indisponible ou ne se rend pas, si l’outil échoue ou si les limites de taille sont dépassées, l’hôte affiche le texte ou le JSON original.

Testez depuis une vraie conversation. Déployez la trace, vérifiez les arguments, le résultat et la copie des données brutes. Provoquez une erreur ou utilisez une carte impossible à rendre ; le texte brut doit rester lisible et copiable. Vérifiez les champs longs dans une fenêtre étroite ou sur téléphone. Manifeste complet dans l’[exemple d’état du terminal](../../../../examples/room-status/plugin/manifest.jsonl).

`ToolFacts(rows, status, note, more, less)` est destiné aux traces en lecture seule. Fournissez au plus 18 champs de forme `{label, value, mono?}`. Titres et valeurs sont des chaînes en texte brut ; `mono` affiche une valeur à chasse fixe. Le texte est sélectionnable et les champs longs peuvent se déployer séparément. `status` et `note` disparaissent s’ils sont vides ; `more` et `less` libellent le déploiement et le repli. Utilisez le `$labels` de la carte pour traduire ces textes.

<a id="topic-4"></a>

## Réglages

[`api.Storage.getContainer("plugin")` → `settings.library` → `settings`](state.md) · `settings.changed`

<a id="topic-5"></a>

### Secrets API

Configurez l’identifiant, l’URL HTTPS de confiance et la méthode HTTP dans la fiche du module. Déclarez secrets, http et chaque origine. L’hôte isole les clés par paquet et signature. Le module ne peut ni lire ou écrire la clé, ni changer la destination. Évitez les services qui renvoient les en-têtes reçus.

```ts
const id = "reports"
const status = await api.Secrets.status({ id })
if (status.authorized) {
  const { status, body } = await api.Secrets.request({ id })
}
```

[OAuth 2.0 Device Authorization Grant](https://www.rfc-editor.org/rfc/rfc8628) · `api.Secrets.authorize({id})` → `{ verificationUri, userCode, interval, expiresIn }` → `await api.Secrets.waitForAuthorization({id})` → `{ authorized: true }` · `api.Secrets.poll({id})` → `{ authorized, interval? }` · [`api.Secrets.refresh({id})`](https://www.rfc-editor.org/rfc/rfc6749#section-6) · [`api.Secrets.revoke({id})`](https://www.rfc-editor.org/rfc/rfc7009)

La recherche et la récupération Web de Base utilisent le même stockage, avec le nom du service comme identifiant. Windows utilise DPAPI pour l’utilisateur courant, Android utilise Android Keystore et Linux chiffre avec une clé dans le répertoire privé de configuration de l’utilisateur.

Android et le bureau partagent la déclaration de réglages `minirp.base` intégrée à HarnessCore pour les groupes, l’ordre des pages, les options de récupération et les licences libres. Les liens du manifeste ouvrent les éditeurs hôtes pour les modèles, fournisseurs et réglages spécifiques à la plateforme.

| Nœud `type` | Champs et comportement |
| --- | --- |
| `group` | `items` déclare les enfants sous le même titre. |
| `page` | `items` déclare une sous-page ouvrable séparément. |
| `boolean` | `default` est un booléen affiché sous forme d’interrupteur. |
| `choice` | `options:[{value,title}]`, de 1 à 20 entrées. `default` peut définir la valeur par défaut. |
| `text` | `default` est une chaîne ; `multiline:true` active le multiligne. Maximum 16 000 caractères. |
| `link` | `url: {handler:"open-report"}` relie un gestionnaire enregistré dans `actions.handlers` du paquet. Au clic, le client envoie l’identifiant de l’extension et la clé `key` du réglage. L’hôte vérifie les droits avant d’appeler le gestionnaire. |
| `markdown` | `content` désigne un identifiant d’Asset de type MIME `text/markdown` ; `markdown` permet aussi du texte en ligne. Chargement limité à 256 KiB sur Android. |
| `openui` | `assetUrl` est un objet AssetURL pour un Asset `text/plain` déclaré dans ce paquet. L’hôte lit la ressource statique ou dynamique et affiche OpenUI dans la liste. |

Les liaisons aux gestionnaires tiers restent dans leur paquet. Le client reçoit les identifiants requis pour l’interaction. L’hôte expose les liens de réglages intégrés en HookURL. Lors de la migration, l’outil d’empaquetage reconnaît les anciens champs texte `icon` et `assetUrl` et les anciens liens, puis écrit le format actuel dans le nouveau manifeste signé.

Chaque nœud a un `key` unique dans le paquet et, sauf pour Markdown, un `title`. Traduisez titres, descriptions, Markdown en ligne et titres d’options avec la [localisation du manifeste](runtime.md#topic-6). Les tables de langue `titles` existantes restent prises en charge. Maximum 50 entrées par groupe et 5 niveaux d’imbrication. Seules les extensions intégrées accèdent aux liaisons de réglages internes de l’hôte.

Sur Android, le champ facultatif `icon` affiche une icône, par exemple `"icon": {"type":"asset", "href":"minirp://assets/example.minichat.roomstatus/settings-icon"}`. L’URL désigne une ressource PNG, JPEG ou WebP déclarée dans `Assets` du paquet ; les Assets privés sont autorisés. Fichiers statiques et Assets dynamiques passent par le flux Asset de l’hôte et la vérification de portée. Android lit au maximum 256 KiB.

Les réglages OpenUI suivent la portée et la visibilité de l’Asset. L’hôte fournit à la carte les chaînes d’état `$appPlatform` et `$appVersion` pour afficher la plateforme et la version de l’application.
