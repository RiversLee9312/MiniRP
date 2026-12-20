<a id="topic-1"></a>

# MiniRP

<!-- doc-languages -->
[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Español](README.es.md) · **Français** · [Deutsch](README.de.md)
<!-- /doc-languages -->

MiniRP est une application de jeu de rôle. Décrivez un monde avec vos propres mots ou apportez une fiche de personnage ou un document de référence. Les agents vous aident à définir les personnages et la scène d'ouverture. Ils peuvent aussi transformer vos règles en extensions qui entrent en jeu au fil de la conversation.

[Télécharger pour Android, Windows ou Linux](https://github.com/RiversLee9312/MiniRP/releases) · [Guide des scénarios](docs/i18n/fr/presets/workflows.md) · [Développer une extension](docs/i18n/fr/plugins/getting-started.md)

<a id="topic-2"></a>

## Une partie de *La Dernière Traversée*

_Lors de cette partie sur Android, DeepSeek V4.1 Flash 1017 a généré les réponses des agents et l’extension en chinois simplifié via OpenCode Go. L’exemple et le texte des captures d’écran sont traduits en français._

> Je suis gardien de phare. Ce soir, je dois guider une barque égarée jusqu'au port.

Le joueur veut communiquer par radio avec Lan, qui tient la barre dans le brouillard. L'agent chargé du scénario écrit le personnage et la scène d'ouverture. Il tient compte d'une contrainte de la radio : Lan entend le gardien, mais ne voit pas ses gestes à l'intérieur du phare.

Le joueur veut corser un peu la traversée.

> Au début de chaque manche, il reste trois mesures d'huile et deux tronçons à parcourir. Quand je dis à Lan d'allumer le feu, on dépense une mesure et la barque avance d'un tronçon. Il faut l'empêcher d'accoster avant d'atteindre le port.

Le joueur veut aussi garder une trace de la traversée précédente. L'agent du scénario confie le travail à l'agent de développement des extensions. Celui-ci programme la gestion de l'huile et tente d'accoster trop tôt. La barque reste sur place. Une nouvelle lecture confirme qu'il reste trois mesures et deux tronçons. L'extension testée est alors installée dans le scénario.

<p>
  <img src="docs/screenshots/fr/tide-preset.webp" width="32%" alt="Création du scénario sur Android : personnages, règles radio et scène d’ouverture enregistrés." />
  <img src="docs/screenshots/fr/tide-request.webp" width="32%" alt="Le joueur précise les règles de l’huile, de la traversée, de l’accostage et de la sauvegarde." />
  <img src="docs/screenshots/fr/tide-plugin.webp" width="32%" alt="Le test bloque un accostage prématuré ; huile, distance et manche restent inchangées." />
</p>

Une fois dans la partie, le joueur demande exprès à Lan d'accoster trop tôt. La radio grésille : « J'ai essayé. Impossible. » Ce n'est qu'au premier signal du gardien que Lan aperçoit la lumière à tribord. Quand on lui demande combien il reste d'huile, l'état du phare s'affiche dans la conversation : deux mesures et un tronçon jusqu'au quai.

<img src="docs/screenshots/fr/tide-light.webp" width="340" alt="La carte Android affiche deux mesures d’huile et un tronçon restant. Lan confirme que le premier signal a compté." />

Le deuxième signal conduit la barque au port. Le joueur importe la sauvegarde du téléphone dans la WebUI sur ordinateur et ouvre le journal de quart. La première traversée y figure toujours : deux signaux, une mesure d'huile à l'arrivée.

![Le journal dans la WebUI retrace le refus initial, les deux signaux, l’accostage et la nouvelle manche.](docs/screenshots/fr/tide-log.webp)

<a id="topic-3"></a>

## Installation

- **Android ARM64.** Téléchargez `MiniRP.apk`. Au premier lancement, suivez le guide pour ajouter un fournisseur et choisir un modèle par défaut. Installez la mise à jour par-dessus une version existante.
- **Windows x64:** Installez le MSI et ouvrez MiniRP depuis le menu Démarrer. L’espace de travail par défaut se trouve dans `%LOCALAPPDATA%\MiniRP`.
- **Linux x86-64.** Exécutez `sudo apt install ./minirp_<版本>_amd64.deb` sur Debian ou Ubuntu, ou `sudo dnf install ./minirp-<版本>-1.x86_64.rpm` sur une distribution RPM. L’espace de travail du bureau utilise `$XDG_DATA_HOME/minirp`, qui vaut `~/.local/share/minirp` par défaut.
- **macOS ARM64.** Compilez `MiniRP.app` à partir des sources. L’espace de travail par défaut est `~/Library/Application Support/MiniRP`. Voir [compiler et exécuter sous macOS](docs/i18n/fr/project/macos.md).

La version de bureau accepte le chemin d’un espace de travail existant pour retrouver les conversations, scénarios et modèles. Les anciens ZIP et TAR.GZ peuvent être décompressés puis exécutés. Les clés de configuration `MINICHAT_*` sont toujours lues ; les nouvelles utilisent `MINIRP_*`.

<a id="topic-4"></a>

## Conversations et jeu

- **Se documenter.** Les personnages peuvent charger un agent de recherche de trouver des sources. Déployez la trace pour voir les pages qu’il a cherchées ou lues.
- **Faire évoluer le monde.** Dans le panneau du monde, dites par exemple « Le port est privé de courant, avance jusqu’à la prochaine relève ». L’agent actualise les faits et l’intrigue selon les règles du scénario.
- **Interagir dans une réponse.** Sur Android et dans la WebUI, les composants OpenUI permettent de consulter un état, remplir un formulaire ou ajuster une valeur directement dans la réponse.
- **Explorer une autre intrigue.** Créez une branche à partir d’un message muni d’un instantané pour reprendre avec le monde et les agents de cet instant. Vous pouvez interrompre une réponse en cours à tout moment. Sur Android et dans la WebUI, Réessayer génère une autre réponse à partir de l’état précédant l’envoi. Les flèches de chaque côté du compteur permettent de parcourir les branches locales sans solliciter à nouveau le modèle. Une branche explicite reçoit un nom localisé d’après le titre de la conversation ou du scénario actuel, par exemple « Branche de Port ». Les variantes issues des nouvelles tentatives partagent une entrée dans la barre latérale et restent accessibles par les flèches du message d’origine.

<a id="topic-5"></a>

## Rôles des agents

- **ChatAgent** mène la conversation et appelle les outils Web et de recherche déléguée. Son invite système se configure par scénario et prend en charge `{date}`.
- **EnvAgent** décide quand faire progresser l’intrigue selon les échanges, les faits confirmés et les règles. Il peut modifier les faits, l’état du monde et la date narrative puis valider les changements.
- **PresetAgent** édite le scénario avec des outils précis et lit documents de référence et fiches de personnage pour organiser personnages, règles et ouverture. Sur Android et sur ordinateur, ajoutez les fichiers depuis le sélecteur de pièces jointes dans la conversation du scénario. Un scénario inachevé se rouvre dans PresetAgent jusqu’à la finalisation par l’outil.
- **SearchAgent** effectue une recherche ou une requête Web par tour. Il choisit s’il faut chercher, le nombre de tours, les pages à récupérer et les documents à rappeler, modifier ou mettre en cache. Le nombre de résultats finaux n’est pas limité.
- **BrowserAgent** est temporaire. Il manipule les pages, en recueille le contenu intégral, affine le Markdown en base et soumet le texte et un résumé distinct.
- **PluginAgent** prend en charge les extensions déléguées par PresetAgent. Il écrit, débogue, signe et déploie les extensions du scénario.

Les agents partagent les événements en flux, la boucle d’outils, l’annulation, la compression du contexte et les outils de mémoire de `AgentSession`. Déployer ou replier un élément de l’interface ne modifie pas les paramètres de raisonnement envoyés au modèle.

ChatAgent, PresetAgent et PluginAgent peuvent activer `Workspace` pour exécuter des commandes Alpine 3.25 ARM64 et échanger des données entre Assets et fichiers invités. PresetAgent et PluginAgent d’un scénario partagent les Asset URL et le répertoire de travail du conteneur. Android et Windows x64 distribuent le moteur et l’image ; le répertoire suit branches et sauvegardes. Avant compilation, préparez la même [image de conteneur et les moteurs des différentes plateformes](docs/i18n/fr/project/agent-container.md).

Les agents peuvent activer séparément `FFprobe` et `FFmpeg` pour lire les métadonnées, transcoder ou découper des médias. Ces compétences tournent sur l’hôte et échangent directement les Assets de session. [Compétences multimédia de l’hôte](docs/i18n/fr/project/agent-container.md#topic-2)

<a id="topic-6"></a>

## Lancer la version de bureau

Sous Windows et Linux, `minirp` ouvre la WebUI dans une fenêtre indépendante. `minirp --web` utilise le navigateur par défaut. Ajoutez `--no-open` pour démarrer uniquement le service local et afficher le lien d’accès, y compris sans bureau ou depuis WSL. Chaque lancement utilise un port de bouclage local. Un seul processus de bureau peut ouvrir un espace de travail à la fois. `Ctrl+C` arrête un service lancé depuis la ligne de commande.

La compilation exige .NET SDK 10.0.405, Node.js 26 LTS, Python 3 et CMake. Sur Windows, ajoutez les outils de compilation C++ pour bureau de Visual Studio. Linux ou WSL nécessitent clang, les en-têtes de développement zlib et les outils d’édition de liens C/C++ standard. Les scripts compilent un hôte léger avec une version fixe du SDK CEF ; il est inclus dans le paquet. Les accès via API ou cache ne démarrent pas le navigateur de récupération.

<a id="topic-7"></a>

### Construire les paquets de bureau

Avant de créer un MSI, un DEB, un RPM ou un APK de distribution, suivez les [instructions de compilation du conteneur et des outils multimédias](docs/i18n/fr/project/agent-container.md). Placez le même fichier `ffmpeg-source.zip` dans le répertoire FFmpeg de chaque plateforme.

Sur Windows, WiX Toolset 6 construit le MSI. Le script copie le moteur et les licences depuis la distribution Node.js x64 courante ; indiquez son répertoire avec `-NodeRuntime`.

```powershell
dotnet tool install --global wix --version 6.0.2
pwsh -File eng/package-windows.ps1
```

Sous Linux, utilisez `dpkg-deb` ou `rpmbuild` sur l’architecture cible ; construisez le RPM sur la distribution cible. Les paquets sont écrits par défaut dans `artifacts/installers`. Les builds Release autonomes pour Windows x64 et Linux x64 suppriment le code inutilisé de l’hôte .NET. La création de DEB amd64 nécessite aussi GNU `ar` et `xz` pour compresser sans perte le code natif, notamment ClearScript V8.

```sh
sh eng/package-linux.sh deb
sh eng/package-linux.sh rpm
```

Avant la création des paquets, les scripts vérifient l’espace libre sur les volumes utilisés pour les fichiers temporaires, les installateurs et les caches de dépendances. L’empaquetage de Windows et d’Android utilise `artifacts/.scratch` par défaut. Sous Linux, il utilise `TMPDIR` ou `/tmp`. Définissez `MINIRP_BUILD_SCRATCH` pour choisir un volume disposant de plus d’espace. Cette variable s’applique aussi aux tests du noyau et aux tests de bon fonctionnement du bureau, qui utilisent par défaut le dossier temporaire du système. L’empaquetage et les tests du noyau nettoient leur dossier de travail à la fin, puis suppriment au lancement suivant les dossiers de plus d’un jour qui ne sont pas utilisés. Le script d’empaquetage Android pour PowerShell et la compilation des tests du noyau nécessitent aussi Python 3. Si WSL ne peut pas lancer de programmes Windows, indiquez dans `MINIRP_WSL_HOST_PATH` le point de montage du volume Windows qui contient le disque virtuel, par exemple `/mnt/c`, pour vérifier aussi l’espace disponible sur l’hôte.

<a id="topic-8"></a>

### Exécuter depuis les sources

Les conversions d’images et de médias sur ordinateur utilisent `ffmpeg` et `ffprobe` fournis avec l’application. Les métadonnées et le rendu PDF utilisent `pdfinfo` et `pdftoppm` ; la création d’un PDF depuis une image utilise `img2pdf`. La lecture de texte et le transfert d’Asset URL fonctionnent indépendamment.

```powershell
pwsh -File eng/build-desktop.ps1
.\artifacts\desktop\win-x64\minirp.exe .
.\artifacts\desktop\win-x64\minirp.exe --web .
```

Pour compiler et exécuter sous Linux ou WSL :

```sh
sh eng/build-desktop.sh
./artifacts/desktop/linux-x64/minirp .
./artifacts/desktop/linux-x64/minirp --web .
```

Sous Windows et Linux, `MINIRP_WEB_PREBUILT` permet de désigner un répertoire de ressources statiques déjà construites. Il doit contenir le `index.html` de la WebUI et le `openui/index.html` d’OpenUI pour bureau.

Sur Linux ARM64, la sortie se trouve dans `linux-arm64`. La compilation inclut l’image Alpine Room préparée et le curl autonome Linux. Utilisez `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME` et `MINIRP_CURL_RUNTIME` pour indiquer d’autres emplacements. Linux peut employer le `qemu-system-aarch64` du système. Pour préparer image et curl, voir [conteneur d’agent](docs/i18n/fr/project/agent-container.md).

La fenêtre WebUI et BrowserAgent utilisent le même exécutable de navigateur vérifié, mais chaque fenêtre et tâche de récupération possède son profil, ses cookies et son cache. Windows essaie d’abord WebView2 Evergreen, puis Chrome et Edge installés. Linux privilégie une installation complète de Playwright Chromium, puis Chromium, Chrome ou Edge du système, y compris Snap Chromium s’il démarre correctement. Le shell headless seul ne fournit pas de fenêtre. Lancez sous un utilisateur Linux ordinaire pour activer le bac à sable.

Sans moteur adapté, MiniRP cherche d’abord un CEF local compatible. Au premier téléchargement, il indique le rôle et la taille du composant ; après confirmation, la progression s’affiche et l’opération reste annulable. Après vérification, il enregistre le composant dans un cache versionné de l’utilisateur et reprend l’opération. Choisissez « Plus tard » pour reporter. Linux utilise Zenity pour l’invite graphique. `MINIRP_BROWSER` règle la préférence et `MINIRP_BROWSER=cef` impose CEF. En mode portable, la variable `MINIRP_BROWSER_DATA_DIR` peut indiquer une racine de cache absolue.

Créez ou importez un scénario au premier lancement. Gérez les modèles et les fournisseurs dans les paramètres de la WebUI, enregistrés dans `.minirp-desktop.json` dans l’espace de travail. Les fichiers `.env` existants peuvent toujours configurer le fournisseur d’environnement. Le format est décrit dans `.env.example`. Les clés API sont masquées.

Installez les dépendances Playwright du dépôt avec `npm ci` puis exécutez `node tests/desktop-web-smoke.mjs <minirp 路径>` pour tester la WebUI empaquetée dans un espace isolé. Le test utilise un modèle simulé local et Playwright Chromium par défaut. Avec `MINIRP_TEST_BROWSER=chrome`, sélectionnez un Chrome déjà installé.

<a id="topic-9"></a>

## Android

Une compilation Android ARM64 est disponible. Prévoyez Android Studio ou le JDK 25, SDK 37, NDK 30.0.16248370 et Node.js 26 LTS. Sélectionnez le JDK via `JAVA_HOME` ou le PATH et le SDK Android via `ANDROID_HOME`. Gradle utilise le fichier de verrouillage pour construire les ressources OpenUI distribuées dans l’APK.

```powershell
pwsh -File eng/build-android.ps1 -Install
```

Si plusieurs appareils sont connectés, listez leurs numéros de série avec `adb devices` puis choisissez la cible avec `-Device`. Ajoutez `-Optimized` pour obtenir un APK signé avec la clé de débogage, avec réduction du code et des ressources comme en production, installable par-dessus l’existant pour vérification.

Sortie : `artifacts/MiniRP.apk`. Vous pouvez aussi ouvrir `apps/android` dans Android Studio. Exécutez d’abord `eng/build-native.ps1 -Runtime linux-bionic-arm64` pour générer la bibliothèque native.

Sur Android, les conversations du monde et du scénario ont leur propre page plein écran. Le chat prend en charge Markdown en flux, traces d’outils repliables et pièces jointes. Les traces de recherche sont indentées. Un appui long sur un message utilisateur compatible crée une branche reprenant le monde et les agents avant l’envoi. Les anciens messages sans instantané ne permettent pas cette opération. EnvAgent actualise les titres des salles ordinaires et en distribution via la Library du monde. EnvAgent nomme une salle ordinaire sans nom après le premier tour de conversation terminé. Demandez à EnvAgent d’actualiser le titre dans la conversation du monde ou modifiez-le manuellement dans les réglages du chat.

Un scénario peut définir pour ChatAgent un message système d’ouverture masqué. L’accueil affiche alors « Nouvelle conversation » ; ChatAgent génère le message de bienvenue après la création. Voir [choisir l’ouverture d’une nouvelle conversation](docs/i18n/fr/presets/workflows.md#topic-2).

ChatAgent peut activer `OpenUI` pour insérer dans Markdown des interfaces interactives diffusées en continu : graphiques, tableaux, formulaires, calculs locaux, filtres, images et cartes. Essayez « Crée un calculateur de budget de voyage où je peux changer le nombre de personnes et de jours ». L’interface est enregistrée avec le chat ; les saisies de la session sont conservées au défilement et au déploiement. Voir [interface générative Android](docs/i18n/fr/android/generated-ui.md).

Au premier lancement sur Android, le guide aide à ajouter un fournisseur, obtenir les modèles et choisir celui par défaut. L’option « Je ne comprends pas » copie une demande d’aide sur les modèles ou la recherche et la récupération Web. Demandez à votre assistant de trouver un service disponible dans votre région, de vérifier les tarifs d’abonnement et d’API et de vous guider selon la documentation officielle.

Dans « Fournisseurs », configurez nom, protocole, adresse et clé API. Dans « Modèles », récupérez les modèles, enregistrez vos favoris et affectez-les aux agents. Les sélecteurs sous la saisie permettent aussi de changer le modèle des agents associés à la page. Les fournisseurs sont conservés dans DataStore et les clés chiffrées en AES-GCM via Android Keystore. Le sélecteur permet de joindre des fichiers ordinaires de tout type. Les agents y accèdent via leur Asset URL. La transmission directe d’images, d’audio, de PDF ou de vidéos au modèle dépend du protocole et des formats acceptés par le modèle. Le tiroir pagine par scénario avec Paging 3 ; par défaut, la liste des chats est ouverte et celle des scénarios repliée.

L’interface Android utilise des ressources de chaînes. AGP génère la liste des langues. La langue de l’application peut être choisie dans le système, avec prise en charge des anciennes versions par AppCompat. Les icônes directionnelles sont inversées en RTL. Les icônes de l’interface proviennent d’un sous-ensemble officiel de Google Fonts Material Symbols. Le dessin de l’icône de l’application et les ressources pour les exports par plateforme se trouvent dans `assets/branding`.

Le support NativeAOT Android/bionic de .NET reste expérimental. Les adaptateurs Android et de bureau gèrent réseau et navigateur ; le cœur C# assure orchestration, conversion des protocoles et stockage. Le projet a vérifié les binaires Windows x64, WSL Linux x64 et Android ARM64. Les cœurs Linux et macOS utilisent leurs chaînes NativeAOT respectives.

<a id="topic-10"></a>

## Fournisseurs

Les protocoles natifs sont OpenAI Responses, OpenAI Chat Completions, Anthropic Messages, Gemini et Ollama. La configuration compatible OpenAI couvre DeepSeek, OpenRouter, Groq, Mistral, xAI, Together, Fireworks, SiliconFlow, Alibaba Cloud, Moonshot, Z.ai, Cerebras, SambaNova, Perplexity, NVIDIA, GitHub Models, LM Studio et les adresses personnalisées.

Les réglages fournisseurs sur Android et dans la WebUI sur ordinateur proposent des [modèles de configuration pour Coding Plan, Agent Plan et abonnements](docs/i18n/fr/project/provider-plans.md).

Sur Android ou dans la WebUI de bureau, ouvrez Paramètres → Agents pour choisir les modèles de description des images et de l’audio. MiniRP active par défaut les descriptions des médias que le modèle de conversation ne prend pas en charge, d’après ses capacités d’entrée connues et son protocole. Une fois le modèle de description choisi, le modèle de conversation reçoit le texte descriptif et un lien vers la pièce jointe d’origine.

La description audio comprend les paroles intelligibles et les sons pertinents. Utilisez Gemini ou un service compatible OpenAI Chat Completions acceptant les entrées audio. Si une conversion est requise, la description peut se limiter aux 30 premières secondes ; le modèle reçoit les limites du segment.

Si les capacités d’entrée du modèle de conversation sont inconnues, les descriptions sont activées par défaut dès qu’un modèle de description correspondant est configuré. Les deux types de description peuvent être désactivés séparément dans les paramètres du modèle de conversation. Chaque demande contient uniquement la pièce jointe concernée et les instructions de description.

La compatibilité dépend des modèles, appels d’outils et paramètres de raisonnement effectivement pris en charge. Les tests de protocole utilisent des jeux de données locaux, sans tester chaque service avec une vraie clé. Les connexions aux comptes cloud et les authentifications signées propres aux plateformes sortent de la configuration actuelle par clés.

La recherche Web prend en charge DeepSeek, Tavily, Exa et Brave Search ; la récupération de pages prend en charge DeepSeek, Tavily et Exa. Dans Android et la WebUI, ouvrez « Paramètres → API de recherche et de récupération → Fournisseurs » pour choisir séparément les services et leurs clés. Une même clé de service peut servir aux deux. DeepSeek réutilise par défaut la clé enregistrée du fournisseur de modèles.

Configurez les services et les clés dans les paramètres de recherche de la WebUI ou choisissez les services via `MINIRP_SEARCH_PROVIDER` et `MINIRP_FETCH_PROVIDER`. Pour les clés, utilisez `MINIRP_SEARCH_API_KEY` (DeepSeek), `MINIRP_TAVILY_API_KEY`, `MINIRP_EXA_API_KEY` ou `MINIRP_BRAVE_SEARCH_API_KEY`.

Les clés de recherche et de récupération sont facultatives. Si le service choisi est absent, échoue ou ne donne rien, `realSearch` essaie l’[API de recherche sans clé de Mwmbl](https://developer.mwmbl.org/). Sans résultat utilisable, BrowserAgent essaie successivement des sites de recherche dans le navigateur local : Baidu puis Bing en Chine continentale, Google, DuckDuckGo puis Bing ailleurs. Toutes les sources utilisent le même format de résultat. Par défaut, la récupération se replie sur Fetch dans le navigateur local lorsque l’API est indisponible.

<a id="topic-11"></a>

## Recherche et récupération Web

Dans un scénario, `agentic_search` est activé par défaut. La compétence `Search` de ChatAgent délègue alors à SearchAgent via `search` et `openUrl`. EnvAgent, PresetAgent et PluginAgent reçoivent également ces deux outils uniquement et utilisent les recherches et le cache Web de leur propre portée. Sans délégation, ChatAgent mène la recherche avec `SearchFull` et EnvAgent peut ajouter des consignes adaptées au monde.

`realFetch({ url, backend })` conserve la même interface d’outil :

- `api` appelle uniquement l’API de récupération sélectionnée.
- `local` utilise explicitement un BrowserAgent temporaire, notamment pour reprendre une page apparemment tronquée.
- `api_then_local` utilise le navigateur local si l’API échoue, dépasse le délai ou renvoie un corps vide.
- `auto` suit la stratégie configurée par défaut.

Si l’API ne fournit pas d’indicateur de complétude fiable, la valeur enregistrée est `unknown`. La collecte locale ne limite pas la longueur du corps : l’original est intégralement archivé, la version éditée est stockée dans `page/markdown` et les textes longs se lisent par pages en base. Le résumé a son propre champ. Les cadres intégrés inaccessibles sont signalés pour éviter de présenter la collecte comme complète.

Utilisez `api.Library.read(await api.Storage.getLibrary("research"))` pour localiser le cache de recherche de la session. Consultez les résultats et modifiez les entrées autorisées. SearchAgent transmet la sélection via `SearchWorkflow`. Les branches et les archives conservent la version du cache.

BrowserAgent utilise `Browser` pour agir sur la page et en recueillir le contenu. Une tâche de récupération soumet le texte via `BrowserFetchWorkflow` ; une tâche de page de résultats soumet ses résultats via `BrowserSearchWorkflow`. BrowserAgent peut aussi utiliser `SearchFull` pour appeler l’API configurée ou interroger le cache. La tâche de navigateur courante effectue les actions Web locales.

Les agents peuvent créer et gérer des fichiers de session avec `api.ContainerFS` / `api.Assets` et fournir des liens de téléchargement Markdown dans leurs réponses. Les cartes OpenUI sur Android acceptent aussi images Asset et liens de téléchargement.

Les outils de navigateur ciblent les éléments par leurs références dans l’instantané : `browserNavigate`, `browserSnapshot`, `browserClick`, `browserType`, `browserPressKey`, `browserScroll`, `browserWait`, puis `capturePage` / `finishFetch` pour soumettre. Le bureau utilise Playwright MCP officiel et le SDK MCP C# ; Android implémente la même interface avec WebView. Seul le code de collecte fixe exécute du JavaScript sur la page. Le modèle ne dispose pas d’outil d’exécution de code hôte.

Sources de conception : [Playwright MCP](https://playwright.dev/mcp/introduction), [instantanés et références](https://playwright.dev/mcp/snapshots), [agent-browser](https://github.com/vercel-labs/agent-browser), [browser-use](https://docs.browser-use.com/open-source/tools), [Microsoft UFO MCP](https://microsoft.github.io/UFO/mcp/overview/), [pilotes computer-use d’OpenAI](https://developers.openai.com/api/docs/guides/tools-computer-use-sdk-drivers).

<a id="topic-12"></a>

## Contexte et stockage

Les sessions et bases SQLite de ChatAgent, EnvAgent et SearchAgent sont séparées dans `conversations/<preset>/<chat>/agents`. PresetAgent conserve sa session et sa base dans `preset_sessions/<preset>`, partagées par tous les chats du scénario. La base du BrowserAgent temporaire se trouve dans le répertoire `fetch` de la conversation.

Obtenez l’URL de la mémoire de l’agent actuel avec `api.Storage.getLibrary("memory")`, puis ouvrez-la avec `api.Library.read(url)` pour accéder à `notes`. Dans `history`, le magasin `messages` est en lecture seule. Privilégiez `api.Ripgrep.search` pour trouver les entrées et `api.Ripgrep.replace` pour modifier les champs autorisés. Les modifications validées survivent à une annulation ou à la réinitialisation de Code Mode.

Les agents sont invités à noter spontanément les informations durables et à mettre à jour les notes périmées. `api.Library.read(await api.Storage.getLibrary("history"))` recherchent et lisent par pages les messages originaux de leur session, indépendamment du contexte du modèle. La compression met à jour un résumé des tâches, des faits, des références et des clés de base de données. À son application, un point de contrôle préparé en arrière-plan remplace tout l’historique qu’il couvre et conserve les messages ajoutés ensuite. La compression au premier plan conserve les entrées encore en attente. L’application d’un résumé archive l’historique remplacé et le point de contrôle précédent. Progression du monde et cache de recherche sont isolés par chat ; les branches restaurent les versions correspondantes.

Tous les agents suivent le même chemin de session pour construire la requête, estimer l’entrée et appliquer la compression. L’estimation tient compte des instructions, messages, pièces jointes et outils réellement transmis par le protocole. Si le fournisseur communique les tokens d’entrée, les requêtes ultérieures réutilisent cette mesure tant qu’elle correspond et estiment seulement les ajouts. Compression, réécriture d’historique et changement de modèle invalident la mesure. PresetAgent lit la configuration avec `api.Storage.getContainer("preset")` → `preset.library` ; l’instantané reste dans le stockage du scénario.

La compression asynchrone est activée par défaut. À 70 % de la fenêtre, la création d’un point de contrôle démarre en arrière-plan. À partir de 80 %, un point de contrôle terminé peut être appliqué en réintégrant les nouveaux messages. Pendant sa création, l’agent continue de répondre jusqu’à 95 % d’utilisation avec les réglages par défaut. Compression synchrone et asynchrone créent une branche de la session, poursuivent avec le modèle choisi et ajoutent en fin de branche un message système de génération du point de contrôle. La branche conserve le préfixe de messages originaux tenant dans la fenêtre et peut lire notes et archives. Le point de contrôle oriente les prochains agents vers les faits pertinents et les clés exactes de base. La réutilisation du préfixe en cache dépend du fournisseur.

Après l’application d’un point de contrôle, MiniRP réévalue l’utilisation à partir du contenu conservé. Dans les réglages du modèle enregistré, sur Android ou dans la WebUI de bureau, vous pouvez réduire la fenêtre de contexte, modifier les seuils de compression et activer ou désactiver la compression asynchrone. Effacez ou réinitialisez le champ pour utiliser la taille annoncée par l’API du modèle ou, à défaut, la valeur de repli du fournisseur. De la place est réservée pour la sortie du modèle.

Les conversations de l’ancien format Python sont importées automatiquement. Une copie de l’original est conservée dans `migration/python-v1.json` du répertoire de conversation. L’ancien `world_state.json` est préservé ; la progression du monde et le cache du scénario sont migrés à l’importation. Le moteur Python a quitté la branche principale. Sa dernière version exécutable est le commit Git `24a52c2`.

<a id="topic-13"></a>

### Exporter et importer

- Ouvrez les réglages du chat dans le menu Plus d’options en haut à droite pour choisir une image ou rétablir celle par défaut. Chaque chat ordinaire et chaque chat de groupe possède sa propre image. La liste latérale affiche le titre et les autres informations de liste. Les images restent disponibles dans les messages et les vues concernées.
- Dans les salons à plusieurs personnages sur Android et dans la WebUI, les bulles affichent les autres discussions de groupe où vous êtes présent. Désactivez Copilot pour répondre directement. Sur Android, activez la fenêtre flottante et autorisez MiniRP à s’afficher par-dessus les autres applications pour conserver les mêmes commandes en arrière-plan. Vous verrez toutes les discussions où vous êtes présent, ou uniquement Copilot si vous l’avez activé. Les notifications de nouveaux messages s’activent séparément et nécessitent l’autorisation d’envoyer des notifications.
- En mode professionnel, sélectionnez ⓘ à côté du bouton de branchement pour afficher les détails de la réponse, ou ouvrez « Détails de la conversation » en haut à droite. La consommation cumule les requêtes au modèle. Les jetons en cache sont inclus dans l’entrée et ceux du raisonnement dans la sortie. La fenêtre de contexte indique l’entrée de la dernière requête et signale les estimations.
- Sur Android, « Plus d’options » exporte la transcription JSONL des chats ordinaires ou à plusieurs personnages. Le bouton de téléchargement fait de même sur les pages de transcription du monde, du scénario et du sous-agent d’extension. Pour ce dernier, l’exécution sélectionnée est exportée. Attendez la fin d’une réponse ou d’un outil en cours, ou arrêtez-le avant l’export. Sur ordinateur, lancez `/export-transcript 文件名.jsonl` dans la saisie de la conversation ou du panneau courant.
- Le JSONL est en UTF-8. La première ligne indique le type de transcription et la source. Chaque ligne suivante consigne un message, un raisonnement, un appel d’outil et son résultat, une carte ou l’état d’un sous-agent. Les pièces jointes ne comportent que nom et type de média. Vérifiez avant partage : l’export peut contenir des conversations privées.
- Dans la liste Android, un appui long sur un Room exporte ce Room. Pour une distribution, toutes ses conversations sont incluses.
- Dans la liste des scénarios Android, un appui long exporte un scénario ou une sauvegarde. Le scénario contient configuration et extensions associées. La sauvegarde ajoute Room, sessions, pièces jointes, instantanés de branches et données d’extensions dans leur portée.
- Sur Android ou la WebUI, ouvrez le sélecteur de scénarios et choisissez « Importer… » en bas pour sélectionner le type ou consulter les instructions. La WebUI de bureau peut importer directement les archives de discussion `.minirp-room`.
- Sur ordinateur, sélectionnez le scénario ou le Room, puis utilisez `/export-room <文件>`, `/export-preset <文件>` ou `/export-save <文件>`. Pour restaurer : `/import-preset <文件>` ou `/import-save <文件>`.

L’import conserve les UUID et les signatures. En cas d’identifiant identique avec contenu divergent, il s’arrête en préservant les données locales. Partager une sauvegarde peut divulguer chats et pièces jointes privés. Les identifiants d’accès aux fournisseurs, les clés privées de signature et les brouillons non publiés sont exclus de l’export.

<a id="topic-14"></a>

## Extensions

Android et le bureau utilisent le même paquet `.plugin` signé. Chaque extension réutilise son propre isolate V8. Le manifeste déclare Actions, Assets, Skill, pièces jointes et réglages. Les Actions livrent des événements par URL ; les Assets se lisent par flux d’octets WHATWG. L’accès entre paquets est vérifié selon la visibilité et le certificat de signature. L’extension intégrée `base` fournit les réglages, le guide de création de scénario, les licences et les outils de lecture et d’édition. Les agents reçoivent pièces jointes et ressources d’outils par Asset URL. `Assets` est actif par défaut pour les agents autorisés.

[Développer, signer et installer](docs/i18n/fr/plugins/getting-started.md) · [Référence complète de l’API](docs/i18n/fr/plugins/README.md) · [SDK d’extensions](sdk/javascript/) · [Exemples d’extensions](examples/stream-assets/plugin/) · [Licence MIT](LICENSE)

<a id="topic-15"></a>

## Code et vérification

Le cœur de MiniRP utilise .NET 10 et C#. Le bureau sert la WebUI React intégrée via ASP.NET Core. WebUI et Android partagent les ressources de traduction et le moteur de rendu des cartes OpenUI. Android utilise Kotlin et Jetpack Compose Material 3 Expressive. Les hôtes appellent le même cœur NativeAOT par une ABI C UTF-8.

La [structure du projet](docs/i18n/fr/project/README.md) répertorie HarnessCore, le bureau, Android, les tests, le SDK et les points d’entrée de compilation.

Le cœur NativeAOT génère les P/Invoke via `LibraryImport`, utilise un générateur de sources pour JSON et le parseur intégré de .NET pour SSE. L’ABI C gère sessions et événements avec `mc_create`, `mc_dispatch`, `mc_poll`, `mc_release` et `mc_destroy`, et transfère les octets bruts avec `mc_binary_take` et `mc_binary_write`. Les hôtes prenant en charge la notification des événements peuvent attendre sur leur thread de lecture avec `mc_wait_for_events` et mettre fin à l’attente avec `mc_stop_waiting_for_events` avant de détruire le cœur. Les hôtes qui implémentent le protocole de VM Code Mode par Run peuvent enregistrer cette capacité avec `mc_enable_code_mode_run_vm`.

```powershell
dotnet run --project tests/MiniRP.Core.Tests
.\apps\android\gradlew.bat -p apps/android :app:connectedDebugAndroidTest
```
