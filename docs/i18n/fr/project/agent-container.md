<a id="topic-1"></a>

# Conteneurs des agents

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · **Français** · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Android, Windows et Linux partagent la même image Alpine x86-64 et utilisent une version de QEMU sans interface adaptée à chaque plateforme. ChatAgent, PresetAgent et PluginAgent peuvent activer `Workspace`. PresetAgent et son PluginAgent partagent l’espace de travail du préréglage et les Assets autorisés. Avec `workspace.execute`, un plugin obtient la ContainerURL du conteneur Linux actuel via `api.Storage.getContainer("workspace")`. FFmpeg et cURL de l’hôte fonctionnent sans machine virtuelle et sont souvent plus rapides. FFmpeg peut aussi bénéficier de l’accélération matérielle.

- `api.Workspace.shell({command, seconds?, memoryMiB?, async?})` exécute Bash dans `/workspace` et renvoie le code de sortie et les sorties réunies. Un appel synchrone renvoie jusqu’à 1 Mio de texte UTF-8 à Code Mode. Si la sortie est tronquée, il renvoie `outputTruncated` et `outputBytes`. Un appel Shell asynchrone renvoie `dbKey` et `assetUrl`. Lisez le champ `shellJobs` du Stub Workspace dans la même session. Collectez les états avec `stateFlow` ou lisez le dernier état avec `current()`, puis filtrez sur `dbKey`. La tâche continue après la fermeture du flux.
- Pour recevoir les résultats Shell entre les tours, abonnez-vous avec `await api.Hooks.watch(workspace.shellJobs)`. La notification dans la boîte de réception contient le `dbKey` de la tâche.
  La même URL donne le résultat final. Abonnez-vous avec `api.Hooks.watch({key})` aux mises à jour avant le prochain appel au modèle et lisez `running`, `failed` ou `success` avec `api.Library.openDB(await api.Storage.getLibrary("memory"))`. Une sortie non nulle, un délai dépassé, le plafond de 128 Mio de sortie ou une interruption entraînent `failed`. La sortie déjà capturée reste accessible.

Pour `shell`, `Curl`, `FFmpeg` et `FFprobe`, `seconds` fixe un délai facultatif. Sans délai, l’exécution se poursuit jusqu’à la fin ou à l’annulation.
- L’image comprend `apk` d’Alpine, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` et GNU diffutils. Les trois plateformes offrent le même réseau en mode utilisateur et les mêmes paramètres.
- Copier entre les fichiers de session et l’espace de travail Linux (`assets`, `container`).

```js
const root = await api.Storage.getContainer("workspace");
const file = await api.ContainerFS.getFile(root, path, {create:true});
const output = await api.ContainerFS.open(file, ["write"]);
try {
    const input = await api.Assets.open(source);
    try { await api.Assets.write(output, input.body); }
    finally { await input.close(); }
} finally { await api.ContainerFS.close(output); }
```

- `api.ContainerFS.open(file, ["read"])` → `api.Assets.open(url)` → `api.Assets.write(target, input.body)`.
- Activez `Curl` séparément pour appeler `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`. Fournissez dans `args` les arguments natifs de curl sans le nom du programme. Utilisez des URL d’Asset pour les fichiers et déclarez-les dans `readAssets` ou `writeAssets`. Les destinations explicites telles que `-o` ne sont validées qu’en cas de succès. `stdinAsset` fournit l’entrée standard. La sortie standard est enregistrée dans un Asset; `assetUrl` peut désigner un fichier existant accessible en écriture. La limite est de 128 Mio par Asset. L’hôte embarque curl compilé séparément, utilisable sans attendre la VM du salon.

<a id="topic-2"></a>

## Compétences multimédias de l’hôte

Activez `FFmpeg` et `FFprobe` séparément. Ils utilisent les mêmes autorisations d’Asset que `Curl`. `args` reçoit les arguments natifs sans le nom du programme. Déclarez les entrées dans `readAssets` et les sorties accessibles en écriture dans `writeAssets`. Fournissez stdin via `stdinAsset` et `pipe:0` et écrivez stdout dans `pipe:1` pour obtenir son `assetUrl`. Les fichiers de sortie ne sont validés qu’après succès.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url], readAssets: [url]})
```

Si l’hôte fournit FFmpeg, ChatAgent, EnvAgent, PresetAgent, SearchAgent, BrowserAgent, PluginAgent et les TemporaryAgent créés par les extensions peuvent activer ces deux compétences. TemporaryAgent peut produire un Asset temporaire dans sa session via stdout.

L’entrée `image2` lit `minirp:frame-%d` à partir de zéro dans l’ordre indiqué par `readAssets`. Pour un seul JPEG, dirigez la sortie `image2` vers un Asset déclaré accessible en écriture. `lavfi` génère des images et sons de test.

Les ressources externes des filtres sont aussi des Assets. Le `model` de Whisper attend un modèle whisper.cpp, le `model` de `arnndn` un modèle de débruitage et le `datapath` de l’OCR un fichier traineddata correspondant à `language`. Le `fontfile` de `drawtext` et le `fontsdir` des filtres de sous-titres prennent des Assets de fichiers de polices.

- Pour analyser un média, passez `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`. `ffprobe` renvoie un résultat textuel court et un Asset contenant stdout.
- Pour transcoder, créez un Asset en écriture et passez `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`. Les URL d’Asset n’ont pas d’extension; précisez le format de sortie avec `-f`.
- Pour un MP4 H.264, utilisez `-c:v libx264 -pix_fmt yuv420p -f mp4`. Réglez vitesse et qualité avec `-preset` et `-crf`. En deux passes, utilisez `-passlogfile <log-asset-url> -x264-params mbtree=0` avec un Asset de journal en écriture à la première passe et la même URL en entrée à la seconde.

L’hôte lance la CLI FFmpeg dans un processus distinct. Les rappels AVIO de la bibliothèque partagée transportent les flux binaires. Les Assets déclarés sont copiés par blocs pour permettre les accès aléatoires de la CLI et de x264. Le moteur FFmpeg distribué inclut `libx264`. L’ensemble est distribué sous GPL 3.0 ou ultérieure. Consultez `-formats`, `-encoders`, `-decoders` et `-filters` pour connaître les fonctions disponibles. Téléchargez les médias distants avec `curl`. La capture de périphériques, les protocoles réseau et les filtres ou formats segmentés accédant directement aux chemins de l’hôte sont exclus.

La machine démarre au premier accès à l’espace de travail. Ouvrir une Room ne crée aucun disque. Le système utilise SquashFS en lecture seule avec compression XZ. Le répertoire personnel `/workspace` réside sur un disque ext4 séparé à allocation dynamique. Les appels réutilisent le noyau, les processus et le répertoire temporaire. La sortie des tâches de fond peut être redirigée vers l’espace de travail. Un point de contrôle suspend brièvement les écritures ext4. Quitter la Room enregistre le disque et arrête la machine.

Chaque Room dispose de 2 GiB de mémoire invitée au maximum, allouée à la demande par QEMU. Si le contrôleur mémoire cgroup v2 est disponible dans l’invité, `memoryMiB` peut limiter davantage une commande et ses enfants. L’image recompile la version de musl d’Alpine avec une pile pthread de 8 MiB par défaut. Android ARM64 utilise microVM et TCG. Windows x64 privilégie WHPX si disponible et accepte TCG.

En mode utilisateur Linux, `-R` réserve des adresses virtuelles de l’invité. La page vsyscall haute de x86-64 se trouve hors de `-R 4G`, ce qui empêche le démarrage du prototype PRoot sur Android ARM64. [Options de QEMU](https://www.qemu.org/docs/master/user/main.html) · [Sources du chargeur x86-64](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.4/linux-user/x86_64/elfload.c)

Les points de contrôle conservent uniquement les pages de 256 Kio non entièrement nulles du disque de travail, métadonnées ext4 comprises. Le contenu est dédupliqué par empreinte et compressé avec Brotli. L’archive inclut les pages référencées par les sessions du préréglage, les discussions et les branches. L’import vérifie la taille et le SHA-256. Une branche restaure le point du message choisi. La création du paquet compare `eng/container/guest.py` à `guest.sha256`. Reconstruisez l’image commune après toute modification du script.

Les révisions conservent les sessions brutes et les instantanés du monde. La restauration reconstruit l’index plein texte. L’index actif couvre les notes et les messages rappelables. Un préfixe d’archive interroge le texte original. La compression locale conserve le format d’export. Les sessions supprimées restent 30 jours dans la corbeille compressée. Le nettoyage préserve les révisions référencées et élimine les espaces de VM abandonnés ainsi que les fichiers temporaires d’import et d’export Android arrivés à expiration.

<a id="topic-3"></a>

## Compilation

1. Exécutez `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` en tant que root sous Linux x86-64 ou WSL. Installez curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, un compilateur C, make, binutils et patch. Android, Windows et Linux utilisent la même image, le même manifeste de sommes et le même marqueur `ROOM_VM`. L’image en lecture seule conserve les sources Python et le bytecode du démarrage et des imports courants. Les autres caches de bytecode sont omis uniquement si la source correspondante existe.
2. Sous Android, extrayez QEMU sans interface et ses dépendances des paquets aarch64 signés de Termux, ou compilez le moteur minimal avec `eng/container/build-qemu.sh android`. Appliquez à la même version les correctifs Termux et `eng/container/qemu-android-bionic.patch`. Configurez le compilateur NDK et les chemins des dépendances. Exécutez `python3 eng/container/prepare-android.py <termux-prefix> artifacts/container-runtime/android` avec readelf et patchelf disponibles. Choisissez un exécutable personnalisé avec `--executable`. Compilez avec `eng/build-android.ps1`. Produisez l’APK distribué à partir de sorties Gradle propres pour éviter les espaces laissés par les anciennes images. Le système ouvre directement SquashFS dans l’APK en lecture seule et place le noyau et l’initrd dans un cache récupérable.
3. Sous Windows, installez ou extrayez QEMU depuis une distribution référencée par le projet. Exécutez `eng/container/prepare-windows.ps1 -Qemu <qemu-dir> -Destination artifacts/container-runtime/windows` puis `eng/build-desktop.ps1`. La compilation copie la cible x86-64, les dépendances et l’image. Extrayez le paquet dans un nouveau dossier et vérifiez le démarrage sans QEMU dans le PATH. Pour réduire la taille, compilez QEMU 11.1.4 sous Linux avec MinGW-w64 (définitions VMX de WHPX incluses), GLib, zlib et pkg-config pour la cible via `sh eng/container/build-qemu.sh windows <source> <build>`. Sous Windows, exécutez `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination artifacts/qemu-headless`. Passez `-QemuRuntime artifacts/qemu-headless` au script de création du paquet. Les distributions existantes restent compatibles.
4. Compilez curl pour l’hôte avec `eng/curl/build.sh`, curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 et le jeu de CA Mozilla. Android requiert aussi OpenLDAP 2.6.16 et le NDK pour hôte Linux. Linux utilise les bibliothèques de développement OpenLDAP du système et accepte `eng/curl/build.sh linux`. Placez les résultats dans `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` ou `artifacts/curl-runtime/linux` selon la cible. Vérifiez les protocoles et fonctions avec `--version`.
5. Sous Linux, utilisez `qemu-system-x86_64` de la distribution ou embarquez une version compatible de QEMU via `MINIRP_QEMU_RUNTIME`. Compilez la WebUI de bureau avec `eng/build-desktop.sh` et la même image Alpine.
6. Vérifiez et extrayez [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) et utilisez la révision `31e19f92f00c7003fa115047ce50978bc98c3a0d` de [x264](https://www.videolan.org/developers/x264.html). Figez vcpkg à `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`. Définissez `VCPKG_ROOT`, exécutez `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` puis affectez le préfixe obtenu à `MINIRP_FFMPEG_DEPS`. Installez Python 3.11+, CMake, Ninja, Autotools avec autoconf-archive, pkg-config et la chaîne C/C++ cible. Lancez `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`. Linux requiert les paquets de développement de zlib, libva et libdrm. Windows utilise MinGW-w64 et accepte `MINIRP_MINGW_LICENSE` pour le texte de licence du moteur. Android utilise le NDK pour hôte Linux indiqué par `ANDROID_NDK_ROOT`. Toutes les cibles empaquettent depuis `artifacts/ffmpeg-complete-runtime/<platform>` par défaut. Employez `-FfmpegRuntime` sous Windows et Android ou `MINIRP_FFMPEG_RUNTIME` sous Linux pour changer cet emplacement. Les paquets contiennent la licence GPL et `ffmpeg-source.sha256`. Après la compilation des trois environnements et avant de créer les paquets, exécutez `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`. Joignez l’archive commune `ffmpeg-source.zip` à la même version sur GitHub Releases et vérifiez le fichier de contrôle de chaque paquet. Les sources sont disponibles dans « À propos ».

Voir [les options de QEMU](https://www.qemu.org/docs/master/system/invocation.html), [l’accélération WHPX](https://www.qemu.org/docs/master/system/whpx.html), [QEMU sans interface de Termux](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless) et [le journal ext4](https://docs.kernel.org/filesystems/ext4/journal.html).
