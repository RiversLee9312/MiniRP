<a id="topic-1"></a>

# Empaqueter, installer et déboguer

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · [Español](../../es/plugins/packaging.md) · **Français** · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Créer un certificat, empaqueter et vérifier la signature

Exécutez les commandes à la racine du projet. Utilisez un certificat local pour le développement ou votre certificat PKCS#12 pour la publication. Pour partager des Assets `protected`, définissez le même groupId dans les manifestes et signez avec le même certificat. Sauvegardez le certificat et la clé privée : la mise à jour exige le même certificat.

Sur macOS ARM64, l’outil de création de paquets charge les fichiers PFX en mémoire. Utilisez un PFX contenant uniquement la clé privée de signature prévue. La chaîne de certificats complète peut être conservée. L’outil refuse les identités de signature multiples pour éviter l’utilisation du mauvais certificat lors d’une mise à jour.

1. Définissez `MINIRP_SIGNING_PASSWORD` dans le terminal courant ; l’outil de signature lit le mot de passe dans l’environnement. Gardez les clés hors du répertoire du paquet. Le `.gitignore` du dépôt ignore `.keys/` et `.pfx`.
2. Préparez le répertoire et générez le certificat avec sa clé privée. Exemple PowerShell :

       New-Item -ItemType Directory -Force .keys, artifacts/plugins
       dotnet run --project sdk/MiniRP.Plugin.Tool -- certificate .keys/dev.pfx

3. Empaquetez puis vérifiez le nom du paquet et l’empreinte SHA-256 du certificat.

       dotnet run --project sdk/MiniRP.Plugin.Tool -- pack examples/stream-assets/plugin .keys/dev.pfx artifacts/plugins/stream-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- verify artifacts/plugins/stream-example.plugin

L’outil refuse d’écraser un fichier existant. Choisissez un nouveau nom ou déplacez le paquet précédent. Le ZIP est limité à 128 MiB compressé et décompressé, et à 256 entrées. La signature CMS détachée est stockée dans `META-INF/minichat.p7s`. Son entrée est une suite d’octets UTF-8 dont la première ligne est `MCPLUGIN/2`. Les entrées suivent, triées par nom en ordre ordinal croissant. Chaque ligne contient le SHA-256 hexadécimal en majuscules, une tabulation, le nom exact et un LF ; le dernier LF est obligatoire. L’entrée de signature est exclue du calcul. Le certificat prouve l’identité du signataire ; les certificats autosignés sont acceptés.

Avec un point d’entrée `.mjs`, placez les fichiers importés aux chemins correspondants dans les sources ou associez-les aux chemins du paquet dans le brouillon. Chaque module est signé. L’empaquetage vérifie le manifeste et les limites des fichiers ; les imports et l’exécution sont vérifiés au débogage ou lors de l’exécution de l’extension installée. Appelez une Action utilisant le code importé et vérifiez son résultat. Voir [JavaScript en plusieurs fichiers](getting-started.md#topic-4).

<a id="topic-3"></a>

## Installer et vérifier

- Sur Android ou dans la WebUI de bureau, ouvrez Paramètres → Extensions et sélectionnez un fichier `.plugin` signé. Vérifiez le nom du paquet, l’empreinte de signature, les permissions et les origines réseau autorisées avant de confirmer.
- Dans les détails d’une extension tierce, activez-la ou désactivez-la, modifiez le périmètre du préréglage, exportez le paquet signé d’origine ou désinstallez-le. Les extensions intégrées restent actives et n’ont pas de paquet séparé. Si une extension active et disponible dans le préréglage déclare une entrée d’exécution, lancez-la depuis ses détails. Les réglages et pages Markdown déclarés sont aussi accessibles ici.
- `stream-example` → `sizes.library` → `sizes` → `api.environment.chat + "/last-size"`
- Pour migrer un ancien paquet, utilisez `manifest.library` et conservez le nom, l’identifiant court et le certificat. Mettez à jour les Skills et leur documentation selon les [instructions de migration](foundations.md), puis signez à nouveau. Les anciennes bases non signées restent séparées des identités signées.

<a id="topic-4"></a>

## Scénario propriétaire

Avant de signer une extension liée à un scénario, écrivez `presetId` dans `manifest.library` avec l’UUID du scénario en minuscules. L’hôte renseigne ce champ pour les projets d’extension créés et publiés par PresetAgent. Le paquet du scénario et sa sauvegarde emportent les paquets originaux signés qu’il possède. L’import vérifie de nouveau la signature et limite par défaut les extensions nouvellement installées au scénario. L’appartenance détermine l’export ; l’hôte gère toujours la portée d’exécution. Pour les anciens brouillons publiés, les registres locaux de déploiement permettent de vérifier l’appartenance et la signature.

<a id="topic-5"></a>

## Déboguer et publier

PresetAgent gère les brouillons du scénario actuel avec `PluginDev.projectList`, `projectOpen` et `projectCreate`. Si nécessaire, appelez séparément `activateSkill` avec `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`, puis ouvrez le brouillon voulu lors de la requête suivante au modèle. Fermez tous les fichiers du brouillon avant de changer de projet ou de lancer les vérifications ci-dessous.

```js
const dev = await api.Skills.open("PluginDev")
return await dev.pluginDebug({})
```

Cet appel signe, vérifie et charge le brouillon. Un chargement réussi prouve seulement que le point d’entrée se charge ; appelez le Skill pour vérifier le comportement. Pour tester un gestionnaire interne, passez son URL Hook déclarée dans le brouillon comme `handler` et fournissez les champs nécessaires dans `event`. Le nom d’événement par défaut est `actions.invoke`. `result` contient le résultat de l’appel direct. Vérifiez un Skill depuis son client de Skill dans une extension autorisée ou activez le Skill dans un agent de rôle compatible et appelez-le en Code Mode. Voir [développer dans un projet d’extension du scénario](getting-started.md#topic-2).

Le paramètre facultatif `handler` d’un appel de débogage est une HookURL d’un gestionnaire déclaré dans le même paquet. Utilisez `parseURL("minirp://hooks/<owner>/<handler>", "hook")` avec le nom du paquet et l’identifiant réels, ou réutilisez l’objet HookURL correspondant déjà obtenu. L’hôte renseigne `event.url` de l’événement de débogage avec un objet HookURL.

Le débogage ordinaire d’un brouillon fournit `preset` et le `session` de l’appel courant. Il donne accès aux réglages et bases isolés ainsi qu’aux ressources et Actions du projet. Pour une carte utilisant l’état `chat` ou `room`, utilisez un seul appel `api.OpenUI.preview` avec `handler` pour initialiser les données avant le rendu. Les fonctionnalités nécessitant le réseau réel, le sélecteur de fichiers, un modèle, le Harness ou une autre extension se vérifient après installation depuis leur point d’entrée réel.

Si la capture réussit, `api.OpenUI.preview` peut renvoyer l’`assetUrl` du PNG. Lisez le fichier avec `api.Assets.openRead` et fermez-le ensuite.

Si une portée de base est indisponible, l’accusé mentionne la portée demandée et celle fournie par l’événement. Testez les Actions exigeant `chat` ou `room` depuis un point d’entrée offrant ce contexte. L’aperçu de carte permet d’initialiser des données de chat isolées.

<a id="topic-6"></a>

### Vérifier l’extension déployée

1. Si l’utilisateur demande explicitement de publier, appelez `pluginPublish`. Pour un test autonome, transmettez les `handler`, `event` et `expectedResultJson` validés dans le brouillon. L’hôte teste le brouillon signé avec des données isolées avant de l’installer. Sans `handler`, il vérifie que le script se charge. Une mise à jour conserve les réglages ; vérifiez en particulier l’accès du scénario actuel à l’extension.

   À la première exécution de `pluginDebug`, omettez le résultat attendu et vérifiez la valeur réelle. Si le résultat est `{"ok":true,"result":{"count":2}}`, transmettez `"expectedResultJson":"{\"count\":2}"` à la publication. L’hôte analyse le JSON et compare exactement les champs, types et ordre des tableaux. Les appels existants peuvent aussi utiliser `expectedResult` avec une valeur JSON directe. Ne transmettez qu’un des deux champs.
2. Choisissez un point d’entrée réel et des données de test. Pour une Skill de ChatAgent, demandez au personnage de signaler « relève effectuée » puis de montrer la carte dans un chat de test du scénario cible. Vérifiez trace et texte de la carte. PresetAgent peut activer et appeler ses propres compétences. Une extension munie de `plugin.command` se lance depuis ses détails sur Android ou dans la WebUI de bureau. Pour les réglages, pièces jointes ou événements hôte, ouvrez les réglages, sélectionnez une pièce de test ou déclenchez l’événement correspondant.
3. Vérifiez le résultat attendu par l’utilisateur. Relisez l’état après une sauvegarde ; pour une notification, observez la réception ou le changement effectif chez l’autre agent. Notez le point d’entrée, l’entrée, le résultat attendu et celui constaté. Les accusés `queued` et `accepted` indiquent uniquement la mise en file.

La publication renvoie `id`, `packageName`, `enabled`, `scope` et `verification`. Après installation, l’hôte répète le même test avec de nouvelles données isolées et indique dans `verification` le `generation` effectivement testé et le résultat. `verification.ok:false` signifie que l’installation a réussi mais que le contrôle après installation a échoué. Soumettez les mêmes arguments à `pluginVerify` pour retester le code installé, avec les mêmes contraintes d’isolation que pour le débogage du brouillon.

En cas de différence, l’accusé précise l’étape en échec et inclut intégralement les types et contenus JSON attendus et réels sans tronquer le diagnostic. Vérifiez champs, types et ordre des tableaux. Si une chaîne était attendue mais qu’un objet ou tableau a été obtenu, vérifiez si du texte JSON sérialisé a été transmis à `expectedResult`. Lorsqu’une erreur est renvoyée comme résultat d’`exec`, seule la projection d’`exec` vers le modèle la compresse au budget et fournit une URL d’Asset du résultat intégral.

La publication et la réparation du projet sont assurées par PresetAgent dans le même scénario. PresetAgent teste lui-même les entrées auxquelles il a accès. Pour un autre rôle ou une action dans le client, indiquez où intervenir et quoi observer. Signalez comme restant à vérifier les comportements non essayés. En cas d’écart, corrigez et retestez dans le même projet d’extension à partir de la valeur réelle ou du symptôme visible.

<a id="topic-7"></a>

### Diagnostic manuel

Commencez par détecter les erreurs de manifeste et de signature avec l’outil d’empaquetage, puis vérifiez séparément installation, Hooks, lecture et annulation. Pour les ressources volumineuses, préférez `api.Assets.openRead`, traitez par blocs et annulez le lecteur en quittant. Conservez les données entre appels ou processus avec `api.Library` et les caches reconstructibles dans des variables de module. Pour le partage entre deux extensions, testez même certificat, certificats différents et Asset privé.

L’hôte signale les échecs par `plugin_error`, avec l’identifiant court de l’extension et le message d’erreur. Traitez explicitement les rejets de Promise des API hôte dans les rappels. Un Hook et la génération de ressources d’une même extension peuvent s’entrelacer. Tenez compte de l’ordre entre les `await` lors des mises à jour d’état partagé. Pour les mises à niveau et les reproductions, notez la version d’API du SDK, le nom du paquet, l’empreinte du certificat et les Hook URL concernées.

## Mettre à niveau les anciennes extensions

L’empaqueteur écrit toujours `skillContractVersion: 5` dans le manifeste signé ; les runtimes et lecteurs de paquets ordinaires refusent les versions antérieures avant de lire l’ancien guide ou d’exécuter du JavaScript. L’archive signée d’origine et l’identité du signataire ne changent pas. Pour obtenir un brouillon v5 modifiable à partir d’une authentique archive signée ancienne, utilisez la commande explicite de migration hors ligne tant que l’ancien plugin reste désactivé :

```sh
dotnet run --project sdk/MiniRP.Plugin.Tool -- migrate <legacy.plugin> <new-draft-dir> [expected-signer-fingerprint]
```

Seule cette entrée explicite lit l’ancien guide ; elle refuse les mauvaises signatures, les guides endommagés et les destinations occupées, et n’exécute jamais l’ancien JavaScript. Empaquetez et vérifiez le brouillon avec le signataire d’origine ; un autre signataire est refusé. Conservez l’archive d’origine et les données. Si un ancien abonnement n’a pas le contrat actuel ou une autorisation vérifiable, réenregistrez-le avec un Flow standard ; les messages déjà remis dans l’Inbox restent. L’entrée de réparation et de réglages du preset reste disponible pendant que l’ancien plugin est désactivé ; les autres presets continuent sans être affectés.

Les anciens workers `PluginAgent` et leurs traces restent un historique en lecture seule : ils ne peuvent plus recevoir de messages, reprendre, être archivés ni recréés, et l’ancien modèle `agent-plugin` ne peut pas non plus créer de sous-agents. À l’ouverture d’un scénario ou de sa liste de projets d’extension, l’hôte enregistre les brouillons reconnaissables des anciens workers comme copies en conservant le nom du paquet, les sources, le matériel de signature et l’enregistrement de déploiement existant ; le répertoire d’origine du worker reste inchangé. PresetAgent repère les entrées marquées `legacy: true` avec `PluginDev.projectList()` et ouvre le brouillon à réparer avec `projectOpen({id})`.

Vérifiez d’abord les sources, le nom du paquet, la signature et la portée du projet d’origine. Laissez l’ancien paquet désactivé et n’exécutez jamais son ancien point d’entrée pour qu’il se migre lui-même. Un ancien `manifest.json` analysable est converti en `manifest.library` ; lorsqu’un manifeste est endommagé ou entre en conflit avec un `manifest.library` existant, examinez-le, sauvegardez-le et réparez-le avec ContainerFS — la compilation échoue tant que le conflit n’est pas résolu. Si les sources manquent, l’hôte crée un point de départ minimal de réparation dans la copie enregistrée ; si le matériel de signature manque, signalez le manque et conservez le paquet d’origine au lieu de re-signer ou d’élargir les droits pour contourner la validation. Continuez d’utiliser le signataire d’origine enregistré dans le projet et republiez avec le même identifiant d’extension et la même identité de paquet, en préservant les autres extensions, les données utilisateur, les mondes et l’historique.

Pour les changements incompatibles, migrez par extension et par scénario. Vérifiez que la nouvelle version se lit, que les anciennes données restent récupérables et que le point d’entrée installé fonctionne avant de restaurer les fonctions dépendantes. Testez des paquets endommagés avec des paquets valides, une interruption pendant une mise à jour et la répétition de la même mise à niveau.
