<a id="topic-1"></a>

# Conteneurs des agents

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · **Français** · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Windows, Linux et macOS utilisent QEMU sans interface, Android utilise PRoot dans un seul APK. Les quatre plateformes partagent l'espace utilisateur ARM64 d'Alpine 3.25 et les versions de fichiers LayerFS. Chaque espace possède un répertoire persistant accessible par VirtIO 9p sur ordinateur et PRoot sous Android. ChatAgent et PresetAgent peuvent activer `Workspace`. PresetAgent utilise l’espace de travail partagé du préréglage et les Assets autorisés. Avec `workspace.execute`, un plugin obtient la ContainerURL du conteneur Linux actuel via `api.Storage.getContainerAssetURL("workspace", {})`. FFmpeg et cURL de l’hôte fonctionnent sans machine virtuelle et sont souvent plus rapides. FFmpeg peut aussi bénéficier de l’accélération matérielle.

`Workspace.shell(input)` attend dans l’exécution courante, fusionne stdout et stderr et livre la sortie complète jusqu’à la limite de l’invité ; la dépasser échoue explicitement. `Workspace.startShell(input)` renvoie `ValueTask<ShellController,ShellOutput>`. La tâche Shell est gérée par l’Outbox de la session qui l’a lancée ; terminer l’`exec` qui l’a créée n’annule pas la tâche. Utilisez `task.watch()` pour `SharedFlow<ShellOutput>`, `task.readHistory({cursor?,limit?})` pour l’historique (omettez les arguments pour l’historique par défaut) et `task.controller.cancel()` pour demander l’annulation ; avec `const outbox = await api.Skills.open("Outbox")`, `outbox.listTasks()` et `outbox.getTask({id})` renvoient la même référence de tâche. L’état terminal conserve l’AssetURL inhérente fixée au démarrage avec la sortie complète, soumise aux autorisations de ressources ; les valeurs de sortie ne sont jamais remplacées par un Asset selon leur taille. Les anciennes API `waitShell`, `watchShell` et `cancelShell` sont supprimées, et `startShell` n’expose plus de `StateFlow`.

Pour `shell`, `Curl`, `FFmpeg` et `FFprobe`, `seconds` fixe un délai facultatif. Sans délai, l’exécution se poursuit jusqu’à la fin ou à l’annulation.
- L’image comprend `apk` d’Alpine, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` et GNU diffutils. QEMU sur ordinateur utilise un réseau en mode utilisateur commun et Android PRoot utilise le réseau de l’hôte. Les paramètres des outils sont communs.
- Copier entre les fichiers de session et l’espace de travail Linux (`Assets`, `container`).

```js
const root = await api.Storage.getContainerAssetURL("workspace", {});
const file = await api.ContainerFS.getFile(root, path, {create:true});
const output = await api.ContainerFS.open(file, ["write"]);
try {
    const input = await api.Assets.openRead(source);
    try { await input.body.pipeTo(await api.Assets.openWrite(output)); }
    finally { await input.close(); }
} finally { await api.ContainerFS.close(output); }
```

- `api.ContainerFS.open(file, ["read"])` → `api.Assets.openRead(url)` → `input.body.pipeTo(await api.Assets.openWrite(target))`.
- Activez `Curl` séparément pour appeler `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`. Fournissez dans `args` les arguments natifs de curl sans le nom du programme. Utilisez des URL d’Asset pour les fichiers et déclarez-les dans `readAssets` ou `writeAssets`. Les destinations explicites telles que `-o` ne sont validées qu’en cas de succès. `stdinAsset` fournit l’entrée standard. La sortie standard est enregistrée dans un Asset; `assetUrl` peut désigner un fichier existant accessible en écriture. La limite est de 128 Mio par Asset. L’hôte embarque curl compilé séparément, utilisable sans attendre la VM du salon.

## Conteneur de travail Android

L’espace de travail Linux sur Android utilise PRoot dans l’APK de l’application. PRoot partage le noyau Android, l’identité système de l’application et le réseau de l’hôte, y compris les adresses de bouclage. Chaque exécution dispose d’une racine, d’un espace de travail et d’un répertoire temporaire distincts. Les restrictions de chemins et de processus au niveau de l’application visent les commandes de confiance et les plugins autorisés. PRoot ne fournit pas de domaine de sécurité avec un noyau invité indépendant.

Les quatre plateformes utilisent Store, Project, Branch et Commit de LayerFS. Les points de contrôle arrêtent l'invité ou les processus suivis par PRoot et enregistrent les changements incrémentaux. Sans changement, le même Commit est réutilisé. La réouverture propre de la même révision ne copie pas les fichiers. Les tâches d'arrière-plan survivent aux commandes normales. L'annulation ou l'expiration arrête les descendants concernés avant d'enregistrer puis reprendre les autres tâches. La fermeture les arrête tous. PRoot applique `memoryMiB` par processus.

Si les métadonnées ne peuvent être préservées ou si les permissions ou les E/S échouent, la nouvelle version est refusée et la dernière version sauvegardée reste disponible. Le disque ancien reste disponible pour une migration en lecture seule.



<a id="workspace-recovery"></a>

## Restaurer un ancien espace de travail

Au premier accès à un ancien point de contrôle ext4, MiniRP vérifie les blocs d'origine, importe fichiers et métadonnées avec le convertisseur en lecture seule et actualise la référence après vérification de LayerFS. Le disque d'origine, les branches historiques et la copie de récupération sont conservés. Recompilez les fichiers ELF et dépendances natives Python ou npm si nécessaire. Les anciens plugins signés et vérifiés restent désactivés jusqu'à réparation du preset. Les autres presets restent disponibles.

Fermez MiniRP et conservez une sauvegarde. Utilisez le SDK du dépôt pour vérifier le point précédent ou créer une copie distincte. Indiquez les UUID du préréglage et de la conversation, ou `preset` comme valeur de `room` pour le conteneur partagé. Le nouveau répertoire doit être inexistant et se trouver hors de la source. `source` désigne l’espace complet d’origine et `newWorkspace` la copie indépendante. Lorsque le signataire d’origine vérifié met à jour un plugin ancien, l’hôte conserve son ancien paquet signé pour le retour arrière.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

Pour la récupération hors ligne, fermer l’application puis exporter le point de contrôle original dans un nouveau répertoire inexistant. La sortie contient `workspace.raw`, `checkpoint.json`, `SHA256SUMS` et la copie preARM éventuelle.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export-container-original "$source" "$preset" "$room" "$newDirectory"
```

<a id="topic-2"></a>

## Compétences multimédias de l’hôte

Activez `FFmpeg` et `FFprobe` séparément. Ils utilisent les mêmes autorisations d’Asset que `Curl`. `args` reçoit les arguments natifs sans le nom du programme. Déclarez les entrées dans `readAssets` et les sorties accessibles en écriture dans `writeAssets`. Fournissez stdin via `stdinAsset` et `pipe:0` et écrivez stdout dans `pipe:1` pour obtenir son `assetUrl`. Les fichiers de sortie ne sont validés qu’après succès.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url.href], readAssets: [url]})
```

Si l’hôte fournit FFmpeg, ChatAgent, EnvAgent, PresetAgent et TemporaryAgent peuvent activer ces deux compétences. TemporaryAgent peut produire un Asset temporaire dans sa session via stdout.

L’entrée `image2` lit `minirp:frame-%d` à partir de zéro dans l’ordre indiqué par `readAssets`. Pour un seul JPEG, dirigez la sortie `image2` vers un Asset déclaré accessible en écriture. `lavfi` génère des images et sons de test.

Les ressources externes des filtres sont aussi des Assets. Le `model` de Whisper attend un modèle whisper.cpp, le `model` de `arnndn` un modèle de débruitage et le `datapath` de l’OCR un fichier traineddata correspondant à `language`. Le `fontfile` de `drawtext` et le `fontsdir` des filtres de sous-titres prennent des Assets de fichiers de polices.

- Pour analyser un média, passez `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`. `ffprobe` renvoie un résultat textuel court et un Asset contenant stdout.
- Pour transcoder, créez un Asset en écriture et passez `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`. Les URL d’Asset n’ont pas d’extension; précisez le format de sortie avec `-f`.
- Pour un MP4 H.264, utilisez `-c:v libx264 -pix_fmt yuv420p -f mp4`. Réglez vitesse et qualité avec `-preset` et `-crf`. En deux passes, utilisez `-passlogfile <log-asset-url> -x264-params mbtree=0` avec un Asset de journal en écriture à la première passe et la même URL en entrée à la seconde.

L’hôte lance la CLI FFmpeg dans un processus distinct. Les rappels AVIO de la bibliothèque partagée transportent les flux binaires. Les Assets déclarés sont copiés par blocs pour permettre les accès aléatoires de la CLI et de x264. Le moteur FFmpeg distribué inclut `libx264`. L’ensemble est distribué sous GPL 3.0 ou ultérieure. Consultez `-formats`, `-encoders`, `-decoders` et `-filters` pour connaître les fonctions disponibles. Téléchargez les médias distants avec `curl`. La capture de périphériques, les protocoles réseau et les filtres ou formats segmentés accédant directement aux chemins de l’hôte sont exclus.

QEMU démarre au premier accès à l'espace de travail. L'invité ARM64 et le système SquashFS en lecture seule accèdent au répertoire persistant `/workspace` via VirtIO 9p. Les appels réutilisent noyau, processus et temporaires. Le point de contrôle suspend l'invité; la sortie confirme l'enregistrement et arrête la VM.

En mode QEMU, chaque Room dispose de 2 GiB de mémoire invitée au maximum, allouée à la demande. Si le contrôleur mémoire cgroup v2 est disponible dans l’invité, `memoryMiB` peut limiter davantage une commande et ses enfants. L’image recompile la version de musl d’Alpine avec une pile pthread de 8 MiB par défaut. Les plateformes de bureau utilisent ARM virt, GICv3, cortex-a72, VirtIO MMIO et TCG, avec démarrage direct du noyau et de l’initrd.

Les versions de l'espace de travail utilisent des arbres immuables LayerFS, des objets dédupliqués et des références de branche. Une archive limitée transporte l'historique sélectionné et les ancêtres nécessaires, dont le contenu et l'identité sont vérifiés. La restauration applique les différences au répertoire persistant. L'empaquetage contrôle scripts et image avec `guest.sha256`.

L'import explicite d'une archive rejoue et vérifie son contenu dans un Store candidat privé du même volume, puis le publie atomiquement. Prévoyez un espace temporaire pour la base de données de destination et l'archive entrante. Les commits ordinaires, changements de révision et réouvertures propres ne copient pas tout le Store.

L’historique conserve les enregistrements d’origine et les instantanés du monde, avec reconstruction des index à la restauration. La durée de rétention des conversations supprimées reste applicable; les répertoires persistants ne sont pas évincés automatiquement et l’historique LayerFS référencé est conservé.

<a id="topic-3"></a>

## Compilation

1. Exécutez `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` en tant que root sous Linux x86-64 ou WSL. Installez curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, un compilateur C, make, binutils et patch. Windows, Linux et macOS utilisent l’image, le manifeste de sommes et les marqueurs `ROOM_VM`, `ARM64_VIRT`, `HOST_FFMPEG`, `LAYERFS_WORKSPACE` de cette compilation. Android PRoot crée son espace utilisateur à partir de la même image racine. L’image en lecture seule conserve les sources Python et le bytecode du démarrage et des imports courants. Les autres caches de bytecode sont omis uniquement si la source correspondante existe. Sous x64, enregistrez qemu-aarch64-static dans l’espace de noms de compilation dédié pour exécuter directement les programmes AArch64 dans le chroot. Préparez aussi un compilateur C croisé et son runtime AArch64.
2. Sous Android, suivre les guides [PRoot](../../../../eng/container/proot/README.md) et [LayerFS](../../../../eng/container/layerfs/README.md) pour compiler le pont et le convertisseur en lecture seule. Exécuter `eng/build-android.ps1 -ProotRuntime <répertoire> -LayerfsRuntime <répertoire>`. L'APK ne contient pas QEMU.
3. Windows x64 nécessite QEMU 11.1.4 avec les correctifs QCW et MiniRP VirtFS épinglés. Sous Linux/WSL, préparer MinGW-w64, GLib, zlib, Ninja et pkg-config croisé, puis exécuter `sh eng/container/build-qemu.sh windows <source-vérifiée> <répertoire-build>`. Sous Windows, `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination <répertoire-runtime>` collecte les DLL. Exécuter `eng/build-desktop.ps1 -QemuRuntime <répertoire> -LayerfsRuntime <répertoire>` et tester indépendamment du PATH système.
4. Compilez curl pour l’hôte avec `eng/curl/build.sh`, curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 et le jeu de CA Mozilla. Android requiert aussi OpenLDAP 2.6.16 et le NDK pour hôte Linux. Linux utilise les bibliothèques de développement OpenLDAP du système et accepte `eng/curl/build.sh linux`. Placez les résultats dans `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` ou `artifacts/curl-runtime/linux` selon la cible. Vérifiez les protocoles et fonctions avec `--version`.
5. Linux x64 et Apple Silicon Mac nécessitent QEMU avec VirtIO 9p et mapped-xattr. Définir `MINIRP_QEMU_RUNTIME` et `MINIRP_LAYERFS_RUNTIME`. Voir les guides [LayerFS](../../../../eng/container/layerfs/README.md) et [macOS](macos.md), puis tester l'invité et l'hôte réels.
6. Vérifiez et extrayez [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) et utilisez la révision `31e19f92f00c7003fa115047ce50978bc98c3a0d` de [x264](https://www.videolan.org/developers/x264.html). Figez vcpkg à `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`. Définissez `VCPKG_ROOT`, exécutez `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` puis affectez le préfixe obtenu à `MINIRP_FFMPEG_DEPS`. Installez Python 3.11+, CMake, Ninja, Autotools avec autoconf-archive, pkg-config et la chaîne C/C++ cible. Lancez `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`. Linux requiert les paquets de développement de zlib, libva et libdrm. Windows utilise MinGW-w64 et accepte `MINIRP_MINGW_LICENSE` pour le texte de licence du moteur. Android utilise le NDK pour hôte Linux indiqué par `ANDROID_NDK_ROOT`. Toutes les cibles empaquettent depuis `artifacts/ffmpeg-complete-runtime/<platform>` par défaut. Employez `-FfmpegRuntime` sous Windows et Android ou `MINIRP_FFMPEG_RUNTIME` sous Linux pour changer cet emplacement. Les paquets contiennent la licence GPL et `ffmpeg-source.sha256`. Après la compilation des trois environnements et avant de créer les paquets, exécutez `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`. Joignez l’archive commune `ffmpeg-source.zip` à la même version sur GitHub Releases et vérifiez le fichier de contrôle de chaque paquet. Les sources sont disponibles dans « À propos ».

Pour la distribution, fournir `qemu-source-desktop.zip` (QEMU et bibliothèques incluses), `container-source-all.zip` (Alpine), `proot-source-android.zip` (PRoot) et `legacy-source-all.zip` (convertisseur en lecture seule). Utiliser `eng/container/package-source.py`, `eng/container/package-image-source.py`, `eng/container/proot/collect-source.py` et `eng/container/layerfs/legacy/package-source.py`. Inclure les sources des bibliothèques effectivement empaquetées pour macOS.



Voir [les options de QEMU](https://www.qemu.org/docs/master/system/invocation.html), [ARM virt](https://www.qemu.org/docs/master/system/arm/virt.html), [Termux PRoot](https://github.com/termux/proot/tree/v5.1.107.105) et [le journal ext4](https://docs.kernel.org/filesystems/ext4/journal.html).
