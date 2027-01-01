<a id="topic-1"></a>

# Contenedores para agentes

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · **Español** · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Windows, Linux y macOS usan QEMU sin interfaz, Android usa PRoot en un solo APK. Las cuatro plataformas comparten el espacio de usuario ARM64 de Alpine 3.25 y el versionado de archivos LayerFS. Cada espacio tiene un directorio persistente, accesible mediante VirtIO 9p en escritorio y PRoot en Android. ChatAgent y PresetAgent pueden activar `Workspace`. PresetAgent usa el espacio de trabajo compartido del preajuste y los Assets autorizados. Los plugins con `workspace.execute` obtienen la ContainerURL del contenedor Linux actual mediante `api.Storage.getContainerAssetURL("workspace", {})`. FFmpeg y cURL del anfitrión funcionan sin máquina virtual y suelen ser más rápidos. FFmpeg también puede aprovechar la aceleración por hardware.

`Workspace.shell(input)` espera dentro de la ejecución actual, une stdout y stderr y entrega la salida completa hasta el límite del invitado; si lo supera, falla claramente. `Workspace.startShell(input)` devuelve `ValueTask<ShellController,ShellOutput>`. El trabajo Shell lo gestiona la Outbox de la sesión de origen; terminar el `exec` que lo creó no cancela el trabajo. Usa `task.watch()` para `SharedFlow<ShellOutput>`, `task.readHistory({cursor?,limit?})` para el historial (omite los argumentos para el historial predeterminado) y `task.controller.cancel()` para solicitar la cancelación; con `const outbox = await api.Skills.open("Outbox")`, `outbox.listTasks()` y `outbox.getTask({id})` devuelven la misma referencia de tarea. El estado terminal conserva la AssetURL inherente fijada al inicio con la salida completa, sujeta a permisos de recursos; los valores de salida no se sustituyen por un Asset según su tamaño. Las antiguas API `waitShell`, `watchShell` y `cancelShell` se eliminaron, y `startShell` ya no expone un `StateFlow`.

En `shell`, `Curl`, `FFmpeg` y `FFprobe`, `seconds` establece un plazo opcional. Sin él, se ejecutan hasta terminar o recibir una cancelación.
- La imagen incluye `apk` de Alpine, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` y GNU diffutils. QEMU de escritorio usa una red en modo usuario común y Android PRoot usa la red del anfitrión. Los parámetros de las herramientas son comunes.
- Copiar entre los archivos de sesión y el espacio de trabajo Linux (`Assets`, `container`).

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
- Activa `Curl` por separado y llama a `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`. En `args` pasa los argumentos nativos de curl sin el nombre del comando. Usa URL de Asset como archivos y decláralos en `readAssets` o `writeAssets`. Los destinos explícitos como `-o` solo se confirman si curl tiene éxito. `stdinAsset` proporciona stdin; stdout se guarda en un Asset. `assetUrl` permite elegir un archivo existente con permiso de escritura. El límite es de 128 MiB por Asset. El host incluye curl compilado por separado, disponible sin esperar a la VM de la sala.

## Contenedor de trabajo en Android

El espacio de trabajo Linux de Android usa PRoot dentro del APK. PRoot comparte el núcleo de Android, la identidad de sistema de la aplicación y la red del anfitrión, incluidas las direcciones de loopback. Cada ejecución dispone de un directorio raíz, de trabajo y temporal independiente. Las restricciones de rutas y procesos a nivel de aplicación están destinadas a comandos de confianza y complementos autorizados. PRoot carece de un dominio de seguridad con núcleo invitado independiente.

Las cuatro plataformas usan Store, Project, Branch y Commit de LayerFS. Los puntos de control detienen el invitado o los procesos supervisados de PRoot y confirman cambios incrementales. Sin cambios se reutiliza el Commit; reabrir limpiamente la misma revisión no copia archivos. Las tareas en segundo plano sobreviven a un comando normal. La cancelación y el plazo detienen los descendientes afectados antes de guardar y reanudar otras tareas. Al cerrar se detienen todos. PRoot usa `memoryMiB` como límite de espacio de direcciones por proceso.

Si los metadatos no pueden representarse sin pérdidas o fallan los permisos o la E/S, se rechaza la nueva revisión y se conserva la guardada. El disco antiguo permanece disponible para la migración de solo lectura.



<a id="workspace-recovery"></a>

## Recuperar un espacio de trabajo anterior

En el primer acceso a un punto ext4 antiguo se verifican los bloques originales, se importan los archivos y metadatos mediante el migrador de solo lectura y se actualiza la referencia después de verificar LayerFS. Se conservan el disco, las ramas históricas y la copia de recuperación. Recompila ELF y dependencias nativas de Python o npm si es necesario. Los plugins antiguos firmados y verificados quedan desactivados hasta reparar su preajuste. Los demás preajustes siguen disponibles.

Cierra MiniRP y conserva una copia de seguridad. Usa el SDK del repositorio para verificar el punto anterior o crear una copia independiente. Indica los UUID del preajuste y de la sala, o `preset` como argumento `room` para el contenedor compartido. El nuevo directorio debe estar fuera del original y no existir. `source` es la ruta del espacio original completo y `newWorkspace` la de la copia independiente. Si el firmante original verificado actualiza un plugin antiguo, el host conserva el paquete firmado anterior como copia de reversión.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

Para recuperar sin conexión, cierra la app y exporta el punto original a un directorio nuevo que no exista. El resultado incluye `workspace.raw`, `checkpoint.json`, `SHA256SUMS` y la copia preARM si existe.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export-container-original "$source" "$preset" "$room" "$newDirectory"
```

<a id="topic-2"></a>

## Herramientas multimedia del host

Activa `FFmpeg` y `FFprobe` por separado. Usan la misma autorización de Asset que `Curl`. `args` recibe los argumentos nativos sin el nombre del programa. Declara entradas en `readAssets` y salidas escribibles en `writeAssets`. Usa `stdinAsset` y `pipe:0` para stdin y `pipe:1` para stdout; el resultado incluye su `assetUrl`. Solo se confirman los archivos de salida si el comando termina correctamente.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url.href], readAssets: [url]})
```

Si el host ofrece FFmpeg, ChatAgent, EnvAgent, PresetAgent y TemporaryAgent pueden activar ambas herramientas. TemporaryAgent puede producir un Asset temporal en su sesión mediante stdout.

La entrada `image2` lee `minirp:frame-%d` desde cero en el orden indicado por `readAssets`. Para un único JPEG, dirige la salida `image2` a un Asset escribible declarado. `lavfi` genera imágenes y sonidos de prueba.

Los recursos externos de filtros también son Assets. Whisper `model` requiere un modelo whisper.cpp, `arnndn` `model` un modelo de reducción de ruido y OCR `datapath` un archivo traineddata que corresponda a `language`. Tanto `fontfile` de `drawtext` como `fontsdir` de los filtros de subtítulos reciben archivos de fuentes como Assets.

- Para analizar un medio, pasa `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`. `ffprobe` devuelve un resumen de texto y un Asset con stdout.
- Para transcodificar, crea un Asset de escritura y pasa `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`. Las URL de Asset no llevan extensión; indica el formato de salida con `-f`.
- Para MP4 H.264 usa `-c:v libx264 -pix_fmt yuv420p -f mp4`. Ajusta velocidad y calidad con `-preset` y `-crf`. En dos pasadas, usa `-passlogfile <log-asset-url> -x264-params mbtree=0` y declara el Asset de registro como salida en la primera y su misma URL como entrada en la segunda.

El anfitrión ejecuta la CLI de FFmpeg en un proceso aparte. Los callbacks AVIO de la biblioteca compartida transfieren datos binarios. Los Assets declarados se guardan por bloques para permitir el acceso aleatorio de la CLI y x264. El entorno FFmpeg distribuido incluye `libx264`. El conjunto se distribuye bajo GPL 3.0 o posterior. Consulta `-formats`, `-encoders`, `-decoders` y `-filters` para ver las funciones disponibles. Descarga medios remotos con `curl`. Se excluyen la captura de dispositivos, los protocolos de red y los filtros o formatos segmentados que acceden directamente a rutas del anfitrión.

QEMU de escritorio arranca al acceder por primera vez. El invitado ARM64 con SquashFS de solo lectura usa el directorio persistente `/workspace` vía VirtIO 9p. Las llamadas reutilizan núcleo, procesos y temporales. El invitado se congela durante el punto de control; al salir se guarda y se apaga.

En el modo QEMU, cada Room dispone de hasta 2 GiB de memoria invitada asignada bajo demanda. Si el invitado admite el controlador de memoria cgroup v2, `memoryMiB` reduce el límite de un comando y sus hijos. La imagen recompila la versión de musl de Alpine con una pila pthread de 8 MiB por defecto. Las plataformas de escritorio usan ARM virt, GICv3, cortex-a72, VirtIO MMIO y TCG, con arranque directo del kernel e initrd.

Las revisiones usan árboles de contenido inmutables LayerFS, objetos de archivo deduplicados y referencias de ramas. Un archivo de ámbito limitado contiene solo el historial seleccionado y sus antecesores necesarios, con verificación de contenido e identidad. La restauración aplica diferencias al directorio persistente. El empaquetado coteja los scripts y la imagen con `guest.sha256`.

Una importación explícita del archivo reproduce y verifica su contenido en un Store candidato privado del mismo volumen, y lo publica de forma atómica. Reserve temporalmente espacio para la base de datos de destino y el archivo entrante. Los commits normales, los cambios de revisión y las reaperturas limpias no copian todo el Store.

El historial conserva los mensajes originales y las instantáneas del mundo y reconstruye los índices al restaurar. Se mantiene la retención de chats eliminados; los directorios persistentes no se expulsan automáticamente y se conserva el historial LayerFS referenciado.

<a id="topic-3"></a>

## Compilación

1. Ejecuta `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` como root en Linux x86-64 o WSL. Instala curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, un compilador C, make, binutils y patch. Windows, Linux y macOS usan la imagen, el manifiesto y las marcas `ROOM_VM`, `ARM64_VIRT`, `HOST_FFMPEG`, `LAYERFS_WORKSPACE` de esta compilación. Android PRoot genera el recurso del espacio de usuario a partir de la misma imagen raíz. La imagen de solo lectura conserva las fuentes de Python y el bytecode de inicio y de las importaciones habituales. Solo se omiten otras cachés de bytecode si existe el código fuente correspondiente. En una máquina x64 registra qemu-aarch64-static en el espacio de nombres de compilación dedicado para ejecutar programas AArch64 directamente dentro del chroot, y prepara un compilador cruzado de C para AArch64 y su runtime de destino.
2. En Android, sigue las [instrucciones PRoot](../../../../eng/container/proot/README.md) y [LayerFS](../../../../eng/container/layerfs/README.md) para compilar el puente y el conversor de solo lectura. Ejecuta `eng/build-android.ps1 -ProotRuntime <directorio> -LayerfsRuntime <directorio>`. El APK no incluye QEMU.
3. Windows x64 requiere QEMU 11.1.4 con los parches fijados QCW y MiniRP de VirtFS. En Linux/WSL prepara MinGW-w64, GLib, zlib, Ninja y pkg-config cruzado. Ejecuta `sh eng/container/build-qemu.sh windows <fuentes-verificadas> <directorio-build>` y luego, en Windows, `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination <directorio-runtime>` para recoger las DLL. Compila con `eng/build-desktop.ps1 -QemuRuntime <directorio> -LayerfsRuntime <directorio>` y prueba sin PATH del sistema.
4. Compila curl para el anfitrión con `eng/curl/build.sh` usando curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 y el paquete de CA de Mozilla. Android requiere además OpenLDAP 2.6.16 y NDK para Linux. Linux usa las bibliotecas de desarrollo OpenLDAP del sistema y admite `eng/curl/build.sh linux`. Coloca los resultados en `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` o `artifacts/curl-runtime/linux` según el destino. Consulta los protocolos y funciones con `--version`.
5. Linux x64 y Apple Silicon Mac requieren QEMU con VirtIO 9p y mapped-xattr. Configura `MINIRP_QEMU_RUNTIME` y `MINIRP_LAYERFS_RUNTIME`, consulta las [instrucciones LayerFS](../../../../eng/container/layerfs/README.md) y [macOS](macos.md). Prueba el invitado y el anfitrión reales.
6. Verifica y extrae [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) y usa la revisión `31e19f92f00c7003fa115047ce50978bc98c3a0d` de [x264](https://www.videolan.org/developers/x264.html). Fija vcpkg en `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`. Define `VCPKG_ROOT`, ejecuta `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` y asigna el prefijo resultante a `MINIRP_FFMPEG_DEPS`. Instala Python 3.11+, CMake, Ninja, Autotools con autoconf-archive, pkg-config y las herramientas C/C++ de destino. Ejecuta `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`. Linux requiere los paquetes de desarrollo de zlib, libva y libdrm. Windows usa MinGW-w64 y admite `MINIRP_MINGW_LICENSE` para el texto de licencia del entorno. Android usa el NDK para Linux en `ANDROID_NDK_ROOT`. Todas las plataformas empaquetan desde `artifacts/ffmpeg-complete-runtime/<platform>` por defecto. Puedes cambiarlo con `-FfmpegRuntime` en Windows y Android o con `MINIRP_FFMPEG_RUNTIME` en Linux. Los instaladores incluyen la licencia GPL y `ffmpeg-source.sha256`. Tras compilar los tres entornos y antes de empaquetar las aplicaciones, ejecuta `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`. Adjunta el archivo compartido `ffmpeg-source.zip` a la misma versión de GitHub Releases y verifica el archivo de sumas de cada instalador. Descarga el código fuente desde «Acerca de».

Para distribuir, adjunta `qemu-source-desktop.zip` (QEMU de escritorio y bibliotecas), `container-source-all.zip` (Alpine), `proot-source-android.zip` (PRoot) y `legacy-source-all.zip` (migrador de solo lectura). Genera esos archivos con `eng/container/package-source.py`, `eng/container/package-image-source.py`, `eng/container/proot/collect-source.py` y `eng/container/layerfs/legacy/package-source.py`. Incluye el código fuente de las bibliotecas realmente incluidas en macOS.



Consulta [las opciones de QEMU](https://www.qemu.org/docs/master/system/invocation.html), [ARM virt](https://www.qemu.org/docs/master/system/arm/virt.html), [Termux PRoot](https://github.com/termux/proot/tree/v5.1.107.105) y [el diario de ext4](https://docs.kernel.org/filesystems/ext4/journal.html).
