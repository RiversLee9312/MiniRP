# macOS (Apple Silicon)

<!-- doc-languages -->
[简体中文](../../../project/macos.md) · [繁體中文](../../zh-TW/project/macos.md) · [English](../../en/project/macos.md) · [日本語](../../ja/project/macos.md) · [한국어](../../ko/project/macos.md) · **Español** · [Français](../../fr/project/macos.md) · [Deutsch](../../de/project/macos.md)
<!-- /doc-languages -->

La compilación de escritorio ARM64 para macOS usa un host .NET nativo y el núcleo NativeAOT, con la WebUI de React, Library de SQLite y ClearScript V8 compartidos. La ventana usa Cocoa y WebKit. La recuperación local de páginas usa un entorno Chromium validado.

## Compilar desde el código fuente

En un Mac con Apple Silicon, prepare macOS 15 o posterior, Xcode Command Line Tools, .NET SDK 10.0.405, Node.js 26 LTS y Python 3.11+. Desde la raíz del repositorio, ejecute lo siguiente.

```sh
sh eng/build-desktop.sh
./artifacts/desktop/osx-arm64/minirp --user-workspace
```

Para un espacio de trabajo personalizado, indica la ruta absoluta física de un directorio existente. macOS utiliza `/tmp` y `/var` como alias del sistema; la validación de enlaces en los directorios superiores del espacio de trabajo rechaza estas rutas. Crea un directorio aislado de la siguiente manera. Para las pruebas con espacios de trabajo temporales, configura también `TMPDIR` con su ruta física.

```sh
workspace=$(cd "$(mktemp -d)" && pwd -P)
./artifacts/desktop/osx-arm64/minirp --web --no-open "$workspace"
```

La salida predeterminada es `artifacts/desktop/osx-arm64`. Puede pasar otro directorio como primer argumento del script. Para abrir datos concretos, pase a `minirp` la ruta del espacio de trabajo. Con `--user-workspace`, la ruta predeterminada es `~/Library/Application Support/MiniRP`. Use `--web` para abrir el navegador del sistema o `--no-open` para iniciar solo el servicio WebUI local. El servicio se ejecuta en primer plano, imprime un enlace de acceso exclusivamente local y libera el espacio de trabajo al detenerse con Ctrl+C o SIGTERM. Publicar el núcleo NativeAOT requiere el SDK de macOS y el enlazador.

Para compilar una `.app`, use la distribución oficial de Node.js 26 LTS para macOS ARM64 y establezca `NODE_RUNTIME_DIR` en su directorio extraído.

```sh
MINIRP_NODE_RUNTIME="$NODE_RUNTIME_DIR" sh eng/package-macos.sh
open artifacts/installers/MiniRP.app
```

El script genera `MiniRP.app` con una firma ad hoc local en `artifacts/installers` de forma predeterminada. Abra la aplicación en Finder o muévala a Applications. Para compilarla de nuevo, especifique otro directorio de salida. Use `MINIRP_WEB_PREBUILT` para reutilizar un `wwwroot` generado y `MINIRP_BUILD_SCRATCH` para elegir un volumen temporal con suficiente espacio.

En macOS, la ventana Cocoa/WebKit se ejecuta en el hilo principal del proceso de escritorio habitual y el servicio local se ejecuta en el mismo proceso. Cerrar la ventana o pulsar ⌘Q detiene el servicio y libera el espacio de trabajo. El enlace de acceso se pasa directamente a la ventana nativa. Al abrir la `.app` desde Finder, el espacio de trabajo predeterminado es `~/Library/Application Support/MiniRP`.

La compilación estándar usa directamente el mecanismo de inicio de procesos del sistema. En una compilación local e independiente para un entorno compatible con Darwin donde se haya comprobado que `exec` conserva los descriptores `FD_CLOEXEC`, establece explícitamente `MINIRP_MACOS_COMPAT_EXEC=1`. Esta opción empaqueta y firma un iniciador controlado de herramientas nativas para el host.

El ejecutable del paquete es `Contents/MacOS/minirp`. Las bibliotecas nativas están en `Contents/Frameworks`, las herramientas en `Contents/Helpers` y el entorno administrado y la WebUI en `Contents/Resources/runtime`. Desde Terminal, el ejecutable también acepta `--web --no-open` y una ruta de espacio de trabajo. NativeAOT busca SQLite junto al ejecutable principal, por lo que `Contents/MacOS/libe_sqlite3.dylib` es un enlace relativo a la misma biblioteca en `Frameworks`.

## Navegador y herramientas opcionales

- La ventana usa WebKit de macOS. Por defecto, la recuperación local de páginas busca instalaciones completas de Google Chrome, Microsoft Edge y Chromium en `/Applications` y después en `~/Applications`, y luego Chromium de Playwright incluido opcionalmente y la caché de Playwright. Establezca `MINIRP_BROWSER=chrome`, `msedge` o `chromium` para dar prioridad a esa familia. Cada candidato debe superar la comprobación de versión (Chromium 135+) y la prueba de MCP con sandbox. La `.app` predeterminada no incluye un navegador de terceros. Instale un navegador del sistema por separado o establezca explícitamente `MINIRP_MACOS_BUNDLE_CHROMIUM=1` y compruebe las firmas originales y la integridad de la aplicación.
- Los metadatos PDF, la renderización de páginas y regiones y la conversión de imágenes a PDF usan la herramienta nativa de CoreGraphics e ImageIO compilada con la aplicación. No hace falta instalar Poppler ni img2pdf.
- Linux Workspace usa ARM64 QEMU TCG, VirtIO 9p con mapped-xattr y la imagen Alpine compartida. Configura `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME` y `MINIRP_LAYERFS_RUNTIME` con la imagen, QEMU y las herramientas LayerFS firmadas y verificadas. Consulta [Contenedor](agent-container.md) y [LayerFS](../../../../eng/container/layerfs/README.md).
- Con Python, Ninja, pkg-config, GLib, Pixman y libslirp instalados, también puede compilar el código fuente verificado de QEMU 11.1.4 mediante `sh eng/container/build-qemu.sh macos <directorio-fuente> <directorio-compilación>`. Para el desarrollo local, defina `MINIRP_QEMU` como `<directorio-compilación>/macos/qemu-system-aarch64` y ejecute `node eng/container/verify-macos.mjs "$MINIRP_QEMU"` para comprobar QMP, TCG y el dispositivo de red. Para distribuir, recopile y verifique también las dependencias enlazadas y sus licencias.
- Para distribuirlo o incluirlo en la aplicación, ejecute `python3 eng/container/prepare-macos.py "$MINIRP_QEMU" <new-runtime-directory> --licenses <actual-library-license-directory>` para recopilar, reubicar y firmar copias independientes. Tras comprobar QMP, establezca `MINIRP_QEMU_RUNTIME` en el resultado. La compilación compatible explícita puede añadir `--launcher <signed-minirp-exec>`. La aplicación firmada vuelve a comprobar QMP.
- Para una compilación de compatibilidad con Darwin ARM64 cuando la entrega de señales a los hilos es incompleta, use directorios separados de código fuente y compilación de QEMU 11.1.4 y establezca `MINIRP_QEMU_MACOS_COMPAT=1` al ejecutar el script. Mantenga los entornos locales de QEMU con rutas relativas anidadas de bibliotecas dinámicas en sus directorios externos y seleccione el ejecutable con `MINIRP_QEMU`. Antes de empaquetarlos, verifique las rutas de carga reales con la estructura del código nativo de la aplicación.
- Esta compilación compatible explícita se limita al emulador de sistema ARM64 TCG sin interfaz. Usa señales POSIX reales y ejecuta `test-coroutine` y `test-darwin-arm64-signals`. Apple Silicon normal conserva las implementaciones predeterminadas de QEMU.
- Curl, FFmpeg y FFprobe del host usan las compilaciones de E/S de Asset de MiniRP. Prepare las versiones de código fuente y dependencias de la [guía de compilación del contenedor](agent-container.md). Luego ejecute `eng/curl/build.sh macos`, `eng/ffmpeg/dependencies.sh macos` y `eng/ffmpeg/build.sh macos` en un Mac con Apple Silicon. El resto de los argumentos son los mismos que en Linux. Instale también CMake, Ninja y pkg-config. Los archivos de código fuente usan el tar incluido en macOS. Coloque los resultados en `artifacts/curl-runtime/macos` y `artifacts/ffmpeg-complete-runtime/macos`, o establezca `MINIRP_CURL_RUNTIME` y `MINIRP_FFMPEG_RUNTIME`. Use los binarios específicos para la E/S de Asset. Para distribuir entornos completos, pase `--macos` a `eng/ffmpeg/package-source.py` y combine el código fuente correspondiente de los cuatro destinos. Para usar Unix Makefiles en los puertos CMake de macOS, ejecute `MINIRP_FFMPEG_CMAKE_GENERATOR='Unix Makefiles' sh eng/ffmpeg/dependencies.sh macos <directorio-de-compilación>` en un directorio de dependencias nuevo y establezca `MINIRP_FFMPEG_DEPS` en su subdirectorio `installed/arm64-minirp-osx-make`. El generador predeterminado sigue disponible y los puertos Meson siguen usando Ninja. El triplet real de Mac se incluye en el código fuente correspondiente.
- Puede reutilizar un `ffmpeg-source.zip` de la versión correspondiente con `python3 eng/ffmpeg/reuse-source.py <archivo> <directorio-nuevo>` para recuperar y verificar FFmpeg, x264 y los archivos fuente de las dependencias. Defina `VCPKG_DOWNLOADS` con el directorio `downloads` recuperado para evitar descargas duplicadas.

## Verificación

```sh
dotnet run --project tests/MiniRP.Core.Tests
npm ci
node tests/desktop-web-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-backend-process-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-macos-window-smoke.mjs ./artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib
node tests/desktop-macos-app-smoke.mjs ./artifacts/installers/MiniRP.app/Contents/MacOS/minirp
```

La prueba básica de WebUI usa un espacio de trabajo temporal y un modelo simulado local. Establezca `MINIRP_TEST_BROWSER=chrome` para usar Chrome instalado. Verifique las primeras llamadas a bibliotecas nativas y herramientas en el Mac de destino, incluidos SQLite, V8, la recuperación con navegador, los adjuntos, Curl, FFmpeg y el espacio de trabajo Linux con las dependencias disponibles y ausentes.

Ejecute `node eng/media/macos/verify-browser.mjs <directorio del entorno con node_modules> <ruta absoluta del ejecutable del navegador>` para verificar la navegación, evaluación y cierre de MCP en la sandbox sobre `about:blank` con un perfil aislado. Ejecute `dotnet run --project tests/MiniRP.Core.Tests -- --filter FullyQualifiedName~BrowserTests.PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary` para verificar el descubrimiento real del navegador del sistema y la captura íntegra de una página local larga.
