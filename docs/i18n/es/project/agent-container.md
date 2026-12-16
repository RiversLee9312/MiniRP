<a id="topic-1"></a>

# Contenedores para agentes

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · [English](../../en/project/agent-container.md) · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · **Español** · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Android, Windows y Linux comparten la imagen Alpine x86-64 y usan QEMU sin interfaz para cada plataforma. ChatAgent, PresetAgent y PluginAgent pueden activar `Workspace`. PresetAgent y su PluginAgent comparten el espacio de trabajo del preajuste y los Assets autorizados. Los plugins con `workspace.execute` obtienen la ContainerURL del contenedor Linux actual mediante `api.Storage.getContainer("workspace")`. FFmpeg y cURL del anfitrión funcionan sin máquina virtual y suelen ser más rápidos. FFmpeg también puede aprovechar la aceleración por hardware.

- `api.Workspace.shell({command, seconds?, memoryMiB?, async?})` ejecuta Bash en `/workspace` y devuelve el código de salida y la salida combinada. Una llamada síncrona devuelve hasta 1 MiB de texto UTF-8 a Code Mode. Si se recorta, incluye `outputTruncated` y `outputBytes`. Una llamada asíncrona de Shell devuelve `dbKey` y `assetUrl`. En la misma sesión, lee el campo `shellJobs` del Stub de Workspace. Recopila los estados con `stateFlow` o lee el estado actual con `current()` y filtra por `dbKey`. La tarea sigue en ejecución al cerrar el flujo.
- Para recibir resultados de Shell entre turnos, suscríbete con `await api.Hooks.watch(workspace.shellJobs)`. La notificación de la bandeja de entrada incluye el `dbKey` de la tarea.
  Suscríbete con `api.Hooks.watch({key})` antes de la siguiente llamada al modelo y consulta `running`, `failed` o `success` con `api.Library.openDB(await api.Storage.getLibrary("memory"))`. Un código distinto de cero, el vencimiento del plazo, alcanzar 128 MiB de salida o una interrupción producen `failed`. La salida capturada sigue disponible.

En `shell`, `Curl`, `FFmpeg` y `FFprobe`, `seconds` establece un plazo opcional. Sin él, se ejecutan hasta terminar o recibir una cancelación.
- La imagen incluye `apk` de Alpine, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` y GNU diffutils. Las tres plataformas ofrecen la misma red en modo usuario y los mismos parámetros.
- Copiar entre los archivos de sesión y el espacio de trabajo Linux (`assets`, `container`).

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
- Activa `Curl` por separado y llama a `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`. En `args` pasa los argumentos nativos de curl sin el nombre del comando. Usa URL de Asset como archivos y decláralos en `readAssets` o `writeAssets`. Los destinos explícitos como `-o` solo se confirman si curl tiene éxito. `stdinAsset` proporciona stdin; stdout se guarda en un Asset. `assetUrl` permite elegir un archivo existente con permiso de escritura. El límite es de 128 MiB por Asset. El host incluye curl compilado por separado, disponible sin esperar a la VM de la sala.

<a id="topic-2"></a>

## Herramientas multimedia del host

Activa `FFmpeg` y `FFprobe` por separado. Usan la misma autorización de Asset que `Curl`. `args` recibe los argumentos nativos sin el nombre del programa. Declara entradas en `readAssets` y salidas escribibles en `writeAssets`. Usa `stdinAsset` y `pipe:0` para stdin y `pipe:1` para stdout; el resultado incluye su `assetUrl`. Solo se confirman los archivos de salida si el comando termina correctamente.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url], readAssets: [url]})
```

Si el host ofrece FFmpeg, ChatAgent, EnvAgent, PresetAgent, SearchAgent, BrowserAgent, PluginAgent y los TemporaryAgent creados por complementos pueden activar ambas herramientas. TemporaryAgent puede producir un Asset temporal en su sesión mediante stdout.

La entrada `image2` lee `minirp:frame-%d` desde cero en el orden indicado por `readAssets`. Para un único JPEG, dirige la salida `image2` a un Asset escribible declarado. `lavfi` genera imágenes y sonidos de prueba.

Los recursos externos de filtros también son Assets. Whisper `model` requiere un modelo whisper.cpp, `arnndn` `model` un modelo de reducción de ruido y OCR `datapath` un archivo traineddata que corresponda a `language`. Tanto `fontfile` de `drawtext` como `fontsdir` de los filtros de subtítulos reciben archivos de fuentes como Assets.

- Para analizar un medio, pasa `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`. `ffprobe` devuelve un resumen de texto y un Asset con stdout.
- Para transcodificar, crea un Asset de escritura y pasa `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`. Las URL de Asset no llevan extensión; indica el formato de salida con `-f`.
- Para MP4 H.264 usa `-c:v libx264 -pix_fmt yuv420p -f mp4`. Ajusta velocidad y calidad con `-preset` y `-crf`. En dos pasadas, usa `-passlogfile <log-asset-url> -x264-params mbtree=0` y declara el Asset de registro como salida en la primera y su misma URL como entrada en la segunda.

El anfitrión ejecuta la CLI de FFmpeg en un proceso aparte. Los callbacks AVIO de la biblioteca compartida transfieren datos binarios. Los Assets declarados se guardan por bloques para permitir el acceso aleatorio de la CLI y x264. El entorno FFmpeg distribuido incluye `libx264`. El conjunto se distribuye bajo GPL 3.0 o posterior. Consulta `-formats`, `-encoders`, `-decoders` y `-filters` para ver las funciones disponibles. Descarga medios remotos con `curl`. Se excluyen la captura de dispositivos, los protocolos de red y los filtros o formatos segmentados que acceden directamente a rutas del anfitrión.

La máquina virtual arranca al acceder por primera vez al espacio de trabajo. Abrir un Room no crea el disco. El sistema usa SquashFS de solo lectura con XZ y el directorio personal `/workspace` reside en un disco ext4 disperso independiente. Las llamadas reutilizan el núcleo, los procesos y el directorio temporal. Se puede redirigir la salida en segundo plano al espacio de trabajo. Cada punto de control congela ext4 brevemente. Al salir del Room se guarda el disco y se apaga la máquina.

Cada Room dispone de hasta 2 GiB de memoria invitada, asignada bajo demanda por QEMU. Si el invitado admite el controlador de memoria cgroup v2, `memoryMiB` reduce el límite de un comando y sus hijos. La imagen recompila la versión de musl de Alpine con una pila pthread de 8 MiB por defecto. Android ARM64 usa microVM y TCG. Windows x64 prefiere WHPX cuando está disponible y admite TCG.

En modo usuario de Linux, `-R` reserva direcciones virtuales del invitado. La página vsyscall alta de x86-64 queda fuera de `-R 4G` y el prototipo PRoot para Android ARM64 falla al arrancar. [Opciones de QEMU](https://www.qemu.org/docs/master/user/main.html) · [Código del cargador x86-64](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.4/linux-user/x86_64/elfload.c)

Los puntos de control solo guardan páginas de 256 KiB con datos distintos de cero, incluidos los metadatos de ext4. Se deduplican por hash y se comprimen con Brotli. El archivo incluye las páginas referenciadas por sesiones del preajuste, chats y ramas. Al importar se comprueban los tamaños y SHA-256. Una rama restaura el punto del mensaje seleccionado. El empaquetado coteja `eng/container/guest.py` con `guest.sha256`. Regenera la imagen común si cambias el script.

Las revisiones guardan registros originales y capturas del mundo. Al restaurar se reconstruye el índice de texto completo. El índice activo cubre notas y mensajes recuperables. Un prefijo de archivo permite consultar el original. La compresión local conserva el formato de exportación. Las sesiones borradas permanecen 30 días en la papelera comprimida. La limpieza conserva revisiones referenciadas y elimina espacios de VM abandonados y archivos temporales de importación y exportación de Android caducados.

<a id="topic-3"></a>

## Compilación

1. Ejecuta `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` como root en Linux x86-64 o WSL. Instala curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, un compilador C, make, binutils y patch. Android, Windows y Linux usan la misma imagen, lista de sumas y marca `ROOM_VM` de esta compilación. La imagen de solo lectura conserva las fuentes de Python y el bytecode de inicio y de las importaciones habituales. Solo se omiten otras cachés de bytecode si existe el código fuente correspondiente.
2. En Android extrae QEMU sin interfaz y sus dependencias de paquetes aarch64 firmados de Termux, o compila un entorno mínimo con `eng/container/build-qemu.sh android`. Aplica a la misma versión los parches de Termux y `eng/container/qemu-android-bionic.patch`. Configura el compilador NDK y las rutas de dependencias. Ejecuta `python3 eng/container/prepare-android.py <termux-prefix> artifacts/container-runtime/android` con readelf y patchelf instalados. Elige un ejecutable propio con `--executable`. Compila con `eng/build-android.ps1`. Genera el APK de distribución con salidas de Gradle limpias para evitar huecos de imágenes anteriores. SquashFS se abre directamente en el APK como disco de solo lectura. El núcleo y el initrd se guardan en una caché recuperable.
3. En Windows instala o extrae QEMU desde una distribución recomendada por el proyecto. Ejecuta `eng/container/prepare-windows.ps1 -Qemu <qemu-dir> -Destination artifacts/container-runtime/windows` y luego `eng/build-desktop.ps1`. El paquete copia el destino x86-64, las dependencias y la imagen. Extráelo en un directorio nuevo y comprueba que arranca sin QEMU en PATH. Para reducir el tamaño, compila QEMU 11.1.4 en Linux con MinGW-w64 (con definiciones VMX de WHPX), GLib, zlib y pkg-config para el destino mediante `sh eng/container/build-qemu.sh windows <source> <build>`. En Windows ejecuta `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination artifacts/qemu-headless`. Pasa `-QemuRuntime artifacts/qemu-headless` al script de empaquetado. Las distribuciones anteriores siguen siendo compatibles.
4. Compila curl para el anfitrión con `eng/curl/build.sh` usando curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 y el paquete de CA de Mozilla. Android requiere además OpenLDAP 2.6.16 y NDK para Linux. Linux usa las bibliotecas de desarrollo OpenLDAP del sistema y admite `eng/curl/build.sh linux`. Coloca los resultados en `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` o `artifacts/curl-runtime/linux` según el destino. Consulta los protocolos y funciones con `--version`.
5. En Linux usa `qemu-system-x86_64` de la distribución o incluye una versión compatible de QEMU con `MINIRP_QEMU_RUNTIME`. Compila la WebUI de escritorio con `eng/build-desktop.sh` y la misma imagen Alpine.
6. Verifica y extrae [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) y usa la revisión `31e19f92f00c7003fa115047ce50978bc98c3a0d` de [x264](https://www.videolan.org/developers/x264.html). Fija vcpkg en `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`. Define `VCPKG_ROOT`, ejecuta `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` y asigna el prefijo resultante a `MINIRP_FFMPEG_DEPS`. Instala Python 3.11+, CMake, Ninja, Autotools con autoconf-archive, pkg-config y las herramientas C/C++ de destino. Ejecuta `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`. Linux requiere los paquetes de desarrollo de zlib, libva y libdrm. Windows usa MinGW-w64 y admite `MINIRP_MINGW_LICENSE` para el texto de licencia del entorno. Android usa el NDK para Linux en `ANDROID_NDK_ROOT`. Todas las plataformas empaquetan desde `artifacts/ffmpeg-complete-runtime/<platform>` por defecto. Puedes cambiarlo con `-FfmpegRuntime` en Windows y Android o con `MINIRP_FFMPEG_RUNTIME` en Linux. Los instaladores incluyen la licencia GPL y `ffmpeg-source.sha256`. Tras compilar los tres entornos y antes de empaquetar las aplicaciones, ejecuta `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`. Adjunta el archivo compartido `ffmpeg-source.zip` a la misma versión de GitHub Releases y verifica el archivo de sumas de cada instalador. Descarga el código fuente desde «Acerca de».

Consulta [las opciones de QEMU](https://www.qemu.org/docs/master/system/invocation.html), [la aceleración WHPX](https://www.qemu.org/docs/master/system/whpx.html), [QEMU sin interfaz de Termux](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless) y [el diario de ext4](https://docs.kernel.org/filesystems/ext4/journal.html).
