# macOS (Apple Silicon)

<!-- doc-languages -->
[简体中文](../../../project/macos.md) · [繁體中文](../../zh-TW/project/macos.md) · [English](../../en/project/macos.md) · [日本語](../../ja/project/macos.md) · [한국어](../../ko/project/macos.md) · [Español](../../es/project/macos.md) · **Français** · [Deutsch](../../de/project/macos.md)
<!-- /doc-languages -->

La compilation ARM64 de bureau pour macOS utilise un hôte .NET natif et le cœur NativeAOT, avec la WebUI React, les Library SQLite et ClearScript V8 partagés. La fenêtre de l’application utilise Cocoa et WebKit. La récupération locale des pages utilise un environnement Chromium vérifié.

## Compiler depuis les sources

Sur un Mac Apple Silicon, préparez macOS 15 ou ultérieur, Xcode Command Line Tools, .NET SDK 10.0.405, Node.js 26 LTS et Python 3.11+. Depuis la racine du dépôt, exécutez les commandes suivantes.

```sh
sh eng/build-desktop.sh
./artifacts/desktop/osx-arm64/minirp --user-workspace
```

Pour un espace de travail personnalisé, indiquez le chemin absolu physique d’un répertoire existant. macOS utilise `/tmp` et `/var` comme alias système ; la vérification des liens dans les répertoires parents de l’espace de travail rejette ces chemins. Créez un répertoire isolé comme suit. Pour les tests avec des espaces de travail temporaires, définissez également `TMPDIR` sur son chemin physique.

```sh
workspace=$(cd "$(mktemp -d)" && pwd -P)
./artifacts/desktop/osx-arm64/minirp --web --no-open "$workspace"
```

La sortie par défaut est `artifacts/desktop/osx-arm64`. Vous pouvez indiquer un autre répertoire en premier argument du script. Pour ouvrir des données précises, passez le chemin de l’espace de travail à `minirp`. Avec `--user-workspace`, le chemin par défaut est `~/Library/Application Support/MiniRP`. Utilisez `--web` pour ouvrir le navigateur du système ou `--no-open` pour démarrer uniquement le service WebUI local. Le service s’exécute au premier plan, affiche un lien d’accès strictement local et libère l’espace de travail à l’arrêt par Ctrl+C ou SIGTERM. La publication du cœur NativeAOT nécessite le SDK macOS et l’éditeur de liens.

Pour compiler une `.app`, utilisez la distribution officielle Node.js 26 LTS pour macOS ARM64 et indiquez son répertoire extrait dans `NODE_RUNTIME_DIR`.

```sh
MINIRP_NODE_RUNTIME="$NODE_RUNTIME_DIR" sh eng/package-macos.sh
open artifacts/installers/MiniRP.app
```

Le script écrit par défaut `MiniRP.app` dans `artifacts/installers`, avec une signature ad hoc locale. Ouvrez l’application dans Finder ou déplacez-la dans Applications. Pour les compilations suivantes, spécifiez un autre répertoire de sortie. Utilisez `MINIRP_WEB_PREBUILT` pour réutiliser un `wwwroot` précompilé et `MINIRP_BUILD_SCRATCH` pour choisir un volume de stockage temporaire ayant suffisamment d’espace.

Sur macOS, la fenêtre Cocoa/WebKit s’exécute sur le thread principal du processus de bureau habituel, avec le service local dans le même processus. Fermer la fenêtre ou appuyer sur ⌘Q arrête le service et libère l’espace de travail. Le lien d’accès est transmis directement à la fenêtre native. Lorsque la `.app` est ouverte depuis Finder, l’espace de travail par défaut est `~/Library/Application Support/MiniRP`.

La compilation standard utilise directement le lancement de processus du système. Pour une compilation locale distincte dans un environnement compatible Darwin où `exec` conserve les descripteurs `FD_CLOEXEC`, comme cela a été vérifié, définissez explicitement `MINIRP_MACOS_COMPAT_EXEC=1`. Cette option intègre et signe un lanceur contrôlé d’outils natifs pour l’hôte.

Le point d’entrée du paquet est `Contents/MacOS/minirp`. Les bibliothèques natives se trouvent dans `Contents/Frameworks`, les outils dans `Contents/Helpers` et l’environnement managé et la WebUI dans `Contents/Resources/runtime`. Depuis Terminal, le point d’entrée accepte également `--web --no-open` et un chemin d’espace de travail. NativeAOT recherche SQLite à côté de l’exécutable principal. `Contents/MacOS/libe_sqlite3.dylib` est donc un lien relatif vers la même bibliothèque dans `Frameworks`.

## Navigateur et outils facultatifs

- La fenêtre utilise WebKit de macOS. Par défaut, la récupération locale des pages cherche les installations complètes de Google Chrome, Microsoft Edge et Chromium dans `/Applications`, puis `~/Applications`, et ensuite Chromium de Playwright éventuellement inclus et le cache de Playwright. Définissez `MINIRP_BROWSER=chrome`, `msedge` ou `chromium` pour privilégier cette famille. Chaque candidat doit réussir la vérification de version (Chromium 135+) et le test MCP avec sandbox. La `.app` par défaut n’inclut pas de navigateur tiers. Installez séparément un navigateur système ou définissez explicitement `MINIRP_MACOS_BUNDLE_CHROMIUM=1`, puis vérifiez les signatures d’origine et l’intégrité de l’application.
- Les métadonnées PDF, le rendu des pages et des régions et la conversion d’images en PDF utilisent l’outil natif CoreGraphics et ImageIO compilé avec l’application. Poppler et img2pdf ne nécessitent aucune installation supplémentaire.
- Linux Workspace utilise ARM64 QEMU TCG, VirtIO 9p avec mapped-xattr et l’image Alpine commune. Indiquez l’image, QEMU et les outils LayerFS signés et vérifiés avec `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME` et `MINIRP_LAYERFS_RUNTIME`. Consultez [Conteneur](agent-container.md) et [LayerFS](../../../../eng/container/layerfs/README.md).
- Avec Python, Ninja, pkg-config, GLib, Pixman et libslirp installés, compilez aussi le code source vérifié de QEMU 11.1.4 avec `sh eng/container/build-qemu.sh macos <répertoire-source> <répertoire-build>`. Pour le développement local, définissez `MINIRP_QEMU` sur `<répertoire-build>/macos/qemu-system-aarch64`, puis exécutez `node eng/container/verify-macos.mjs "$MINIRP_QEMU"` pour vérifier QMP, TCG et le périphérique réseau. Pour la distribution, collectez et vérifiez également les dépendances liées et leurs licences.
- Pour la distribution ou l’intégration dans l’application, exécutez `python3 eng/container/prepare-macos.py "$MINIRP_QEMU" <new-runtime-directory> --licenses <actual-library-license-directory>` pour collecter, relocaliser et signer des copies indépendantes. Après vérification QMP, définissez `MINIRP_QEMU_RUNTIME` sur le résultat. La compilation compatible explicite peut ajouter `--launcher <signed-minirp-exec>`. L’application signée vérifie également QMP.
- Pour une compilation de compatibilité Darwin ARM64 lorsque la livraison des signaux aux threads est incomplète, utilisez des répertoires dédiés de sources et de compilation QEMU 11.1.4 et définissez `MINIRP_QEMU_MACOS_COMPAT=1` lors de l’exécution du script. Conservez les environnements QEMU locaux utilisant des chemins relatifs imbriqués pour les dylibs dans leurs répertoires externes et sélectionnez l’exécutable avec `MINIRP_QEMU`. Avant d’intégrer un environnement au paquet, vérifiez ses chemins de chargement avec la structure du code natif de l’application.
- Cette compilation compatible explicite est limitée à l’émulateur système ARM64 TCG sans interface. Elle utilise les signaux POSIX réels et exécute `test-coroutine` et `test-darwin-arm64-signals`. Sur Apple Silicon normal, QEMU conserve son implémentation par défaut.
- Curl, FFmpeg et FFprobe de l’hôte utilisent les compilations d’E/S Asset de MiniRP. Préparez les sources et dépendances aux versions du [guide de compilation du conteneur](agent-container.md), puis exécutez `eng/curl/build.sh macos`, `eng/ffmpeg/dependencies.sh macos` et `eng/ffmpeg/build.sh macos` sur un Mac Apple Silicon. Les autres arguments sont identiques à ceux de Linux. Installez également CMake, Ninja et pkg-config. Les archives des sources utilisent le tar fourni par macOS. Placez les résultats dans `artifacts/curl-runtime/macos` et `artifacts/ffmpeg-complete-runtime/macos`, ou définissez `MINIRP_CURL_RUNTIME` et `MINIRP_FFMPEG_RUNTIME`. Utilisez les binaires dédiés pour les E/S Asset. Pour distribuer les environnements complets, passez `--macos` à `eng/ffmpeg/package-source.py` afin de réunir le code source correspondant des quatre cibles. Pour utiliser Unix Makefiles avec les ports CMake de macOS, exécutez `MINIRP_FFMPEG_CMAKE_GENERATOR='Unix Makefiles' sh eng/ffmpeg/dependencies.sh macos <répertoire-de-compilation>` dans un nouveau répertoire de dépendances, puis définissez `MINIRP_FFMPEG_DEPS` sur son sous-répertoire `installed/arm64-minirp-osx-make`. Le générateur par défaut reste disponible et les ports Meson continuent à utiliser Ninja. Le triplet Mac réellement utilisé est inclus dans les sources correspondantes.
- Réutilisez un `ffmpeg-source.zip` de la version correspondante avec `python3 eng/ffmpeg/reuse-source.py <archive> <nouveau-répertoire>` pour récupérer et vérifier FFmpeg, x264 et les archives sources des dépendances. Définissez `VCPKG_DOWNLOADS` sur le répertoire `downloads` récupéré pour éviter les téléchargements redondants.

## Vérification

```sh
dotnet run --project tests/MiniRP.Core.Tests
npm ci
node tests/desktop-web-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-backend-process-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-macos-window-smoke.mjs ./artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib
node tests/desktop-macos-app-smoke.mjs ./artifacts/installers/MiniRP.app/Contents/MacOS/minirp
```

Le test de la WebUI utilise un espace de travail temporaire et un modèle simulé local. Définissez `MINIRP_TEST_BROWSER=chrome` pour utiliser Chrome installé. Vérifiez les premiers appels aux bibliothèques natives et aux outils sur le Mac cible, avec SQLite, V8, la récupération par navigateur, les pièces jointes, Curl, FFmpeg et l’espace de travail Linux, dans les cas où les dépendances sont disponibles ou absentes.

Exécutez `node eng/media/macos/verify-browser.mjs <répertoire runtime contenant node_modules> <chemin absolu du navigateur>` pour vérifier la navigation MCP, l’évaluation et la fermeture sur `about:blank` avec un profil isolé et la sandbox. Exécutez `dotnet run --project tests/MiniRP.Core.Tests -- --filter FullyQualifiedName~BrowserTests.PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary` pour vérifier la détection du navigateur système et la capture intégrale d’une longue page locale.
