<a id="topic-1"></a>

# Empaqueter, installer et déboguer

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · [Español](../../es/plugins/packaging.md) · **Français** · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Créer un certificat, empaqueter et vérifier la signature

Exécutez les commandes ci-dessous à la racine du projet. Pour le développement, signez avec un certificat local. Pour une publication officielle, vous pouvez utiliser votre certificat PKCS#12. Si plusieurs extensions doivent partager des Assets `protected`, signez leurs paquets avec le même certificat. Sauvegardez le certificat et la clé privée : la mise à jour d’un paquet installé exige le même certificat.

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

- Sur Android, choisissez le `.plugin` signé dans « Paramètres → Extensions ». Vérifiez le nom du paquet, l’empreinte du certificat, les permissions et les origines réseau affichés avant l’installation. Une fois installé, lancez l’exemple ou ouvrez sa page Markdown depuis les réglages.
- Sur Android, touchez une extension dans « Paramètres → Extensions » pour afficher ses détails. Les extensions tierces peuvent être activées, désactivées, exportées, désinstallées ou limitées à certains scénarios. « Exporter » enregistre le paquet `.plugin` signé d’origine avec le sélecteur système. Sur ordinateur, utilisez `/plugin-export stream-example stream-example.plugin`. Les extensions intégrées restent actives et ne disposent pas d’un paquet séparé.
- Sur ordinateur, saisissez `/plugin-install path/to/stream-example.plugin`, consultez avec `/plugins`, exécutez avec `/plugin-run stream-example` et désinstallez avec `/plugin-remove stream-example`. Le sélecteur interactif nécessite une session graphique.
- Ouvrez une conversation avant de tester l’exemple. Il génère 1 000 003 octets, les consomme par blocs et écrit la taille dans `stream-example/last-size` de sa base chat. Vérifiez-la dans un autre Hook de débogage avec `api.db.get({scope:"chat",key:"stream-example/last-size"})`.
- Pour migrer un ancien paquet, ajoutez `packageName`, définissez `apiVersion:2`, enregistrez les rappels dans `actions.handlers`, convertissez toutes les déclarations d’événements et de rappels en Hook URL, puis signez à nouveau. L’API d’installation accepte les paquets v2 signés. Les paquets déjà installés par une ancienne version bénéficient d’une lecture compatible ; leurs anciennes bases non signées sont séparées de la nouvelle identité signée.

<a id="topic-4"></a>

## Scénario propriétaire

Avant de signer une extension liée à un scénario, écrivez `presetId` dans `manifest.json` avec l’UUID du scénario en minuscules. L’hôte renseigne ce champ pour les extensions créées par délégation. Le paquet du scénario et sa sauvegarde emportent les paquets originaux signés qu’il possède. L’import vérifie de nouveau la signature et limite par défaut les extensions nouvellement installées au scénario. L’appartenance détermine l’export ; l’hôte gère toujours la portée d’exécution. Pour les anciens brouillons publiés, les registres locaux de déploiement permettent de vérifier l’appartenance et la signature.

<a id="topic-5"></a>

## Déboguer et publier

Après avoir activé `plugin-dev`, PluginAgent utilise `plugin_debug({})` pour signer, vérifier et charger le brouillon. Pour vérifier un comportement, indiquez l’Action URL déclarée comme `handler` et placez dans `event` les champs lus par le gestionnaire. Le nom d’événement vaut `actions.invoke` par défaut. Le `result` renvoyé est le résultat de cet appel direct. L’hôte produit les événements `skill.tool` lors de vrais appels d’outils par un agent ; il vérifie alors le rôle, l’activation de la Skill et les droits sur les ressources. Voir [premier brouillon](getting-started.md#topic-2) pour les arguments et résultats attendus.

Le débogage ordinaire d’un brouillon fournit `preset` et le `session` de l’appel courant. Il donne accès aux réglages et bases isolés ainsi qu’aux ressources et Actions du projet. Pour une carte utilisant l’état `chat` ou `room`, utilisez un seul appel `plugin_card_preview` avec `handler` pour initialiser les données avant le rendu. Les fonctionnalités nécessitant le réseau réel, le sélecteur de fichiers, un modèle, le Harness ou une autre extension se vérifient après installation depuis leur point d’entrée réel.

Si une portée de base est indisponible, l’accusé mentionne la portée demandée et celle fournie par l’événement. Testez les Actions exigeant `chat` ou `room` depuis un point d’entrée offrant ce contexte. L’aperçu de carte permet d’initialiser des données de chat isolées.

<a id="topic-6"></a>

### Vérifier l’extension déployée

1. Si le mandat inclut le déploiement, appelez `plugin_publish`. Pour un test autonome, transmettez les `handler`, `event` et `expected_result_json` validés dans le brouillon. L’hôte teste le brouillon signé avec des données isolées avant de l’installer. Sans `handler`, il vérifie que le script se charge. Une mise à jour conserve les réglages ; vérifiez en particulier l’accès du scénario actuel à l’extension.

   À la première exécution de `plugin_debug`, omettez le résultat attendu et vérifiez la valeur réelle. Si le résultat est `{"ok":true,"result":{"count":2}}`, transmettez `"expected_result_json":"{\"count\":2}"` à la publication. L’hôte analyse le JSON et compare exactement les champs, types et ordre des tableaux. Les appels existants peuvent aussi utiliser `expected_result` avec une valeur JSON directe. Ne transmettez qu’un des deux champs.
2. Choisissez un point d’entrée réel et des données de test. Pour une Skill de ChatAgent, demandez au personnage de signaler « relève effectuée » puis de montrer la carte dans un chat de test du scénario cible. Vérifiez trace et texte de la carte. PresetAgent peut activer et appeler ses propres compétences. Une extension avec `plugin.command` se lance depuis ses détails Android ou avec `/plugin-run <插件短 ID>` sur ordinateur. Pour les réglages, pièces jointes ou événements hôte, ouvrez les réglages, sélectionnez une pièce de test ou déclenchez l’événement correspondant.
3. Vérifiez le résultat attendu par l’utilisateur. Relisez l’état après une sauvegarde ; pour une notification, observez la réception ou le changement effectif chez l’autre agent. Notez le point d’entrée, l’entrée, le résultat attendu et celui constaté. Les accusés `queued` et `accepted` indiquent uniquement la mise en file.

La publication renvoie `id`, `packageName`, `enabled`, `scope` et `verification`. Après installation, l’hôte répète le même test avec de nouvelles données isolées et indique dans `verification` le `generation` effectivement testé et le résultat. `verification.ok:false` signifie que l’installation a réussi mais que le contrôle après installation a échoué. Soumettez les mêmes arguments à `plugin_verify` pour retester le code installé, avec les mêmes contraintes d’isolation que pour le débogage du brouillon.

En cas de différence, l’accusé précise l’étape en échec, les types JSON et un aperçu du contenu attendu et réel. Vérifiez champs, types et ordre des tableaux. Si une chaîne était attendue mais qu’un objet ou tableau a été obtenu, vérifiez si du texte JSON sérialisé a été transmis à `expected_result`. Pour un résultat très long, appelez `plugin_debug` ou `plugin_verify` avec les mêmes arguments sans les champs de résultat attendu.

La session de PluginAgent fournit les compétences d’extension intégrées. Communiquez à PresetAgent le résultat du déploiement et les étapes de vérification du point d’entrée réel. PresetAgent teste lui-même les entrées auxquelles il a accès. Pour un autre rôle ou une action dans le client, indiquez où intervenir et quoi observer. Signalez comme restant à vérifier les comportements non essayés. En cas d’écart, renvoyez la valeur réelle ou le symptôme visible au PluginAgent d’origine pour qu’il corrige et reteste le même projet.

<a id="topic-7"></a>

### Diagnostic manuel

Commencez par détecter les erreurs de manifeste et de signature avec l’outil d’empaquetage, puis vérifiez séparément installation, Hooks, lecture et annulation. Pour les ressources volumineuses, préférez `assets.open`, traitez par blocs et annulez le lecteur en quittant. Conservez les données entre appels ou processus avec `api.db` et les caches reconstructibles dans des variables de module. Pour le partage entre deux extensions, testez même certificat, certificats différents et Asset privé.

L’hôte signale les échecs par `plugin_error`, avec l’identifiant court de l’extension et le message d’erreur. Traitez explicitement les rejets de Promise des API hôte dans les rappels. Un Hook et la génération de ressources d’une même extension peuvent s’entrelacer. Tenez compte de l’ordre entre les `await` lors des mises à jour d’état partagé. Pour les mises à niveau et les reproductions, notez la version d’API du SDK, le nom du paquet, l’empreinte du certificat et les Hook URL concernées.
