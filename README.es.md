<a id="topic-1"></a>

# MiniRP

<!-- doc-languages -->
[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · **Español** · [Français](README.fr.md) · [Deutsch](README.de.md)
<!-- /doc-languages -->

MiniRP es una aplicación de rol. Puedes describir un mundo con tus propias palabras o traer una ficha de personaje o un documento de ambientación. Los agentes te ayudan a definir los personajes y la escena inicial, y pueden convertir tus reglas en complementos que funcionan durante la conversación.

[Descargar para Android, Windows o Linux](https://github.com/RiversLee9312/MiniRP/releases) · [Guía de escenarios predefinidos](docs/i18n/es/presets/workflows.md) · [Desarrollo de complementos](docs/i18n/es/plugins/getting-started.md)

<a id="topic-2"></a>

## Una partida de *La última travesía*

_Durante esta partida en Android, DeepSeek V4.1 Flash 1017 generó las respuestas de los agentes y el complemento en chino simplificado mediante OpenCode Go. El ejemplo y el texto de las capturas están traducidos al español._

> Soy el farero. Esta noche tengo que guiar una barca perdida hasta el puerto.

El jugador quiere hablar por radio con Lan, que lleva la barca al otro lado de la niebla. El agente que prepara el escenario escribe el personaje y la escena inicial. También recoge un detalle de la radio: Lan oye al farero, pero no puede ver lo que ocurre dentro del faro.

El jugador quiere complicar un poco la travesía.

> Al empezar la ronda hay tres medidas de aceite y faltan dos tramos para llegar al puerto. Cuando le diga a Lan que encienda la luz, se gasta una medida y la barca avanza un tramo. Que solo pueda atracar al llegar al puerto.

El jugador también quiere conservar el registro de la travesía anterior. El agente del escenario delega el encargo en el agente de complementos. Este implementa la mecánica del aceite y prueba a atracar antes de tiempo. La barca se queda donde estaba: al consultar los datos siguen quedando tres medidas de aceite y dos tramos. El complemento se instala en ese escenario.

<p>
  <img src="docs/screenshots/es/tide-preset.webp" width="32%" alt="Creación del escenario en Android: personajes, reglas de radio y apertura guardados." />
  <img src="docs/screenshots/es/tide-request.webp" width="32%" alt="El jugador describe las reglas del aceite, la travesía, el atraque y el guardado." />
  <img src="docs/screenshots/es/tide-plugin.webp" width="32%" alt="La prueba impide atracar antes de tiempo; no cambian el aceite, la distancia ni la ronda." />
</p>

Ya en la partida, el jugador pide a Lan que atraque antes de tiempo. Por radio llega la respuesta: «Lo he intentado. No puedo». Solo cuando el farero enciende la luz ve Lan el destello a estribor. Al preguntar cuánto aceite queda, el estado del faro aparece en la conversación: dos medidas y un tramo hasta la orilla.

<img src="docs/screenshots/es/tide-light.webp" width="340" alt="La tarjeta de Android muestra dos medidas de aceite y un tramo restante. Lan confirma que la primera señal ha contado." />

La segunda señal guía la barca al puerto. El jugador importa la partida del teléfono en la WebUI de escritorio y abre el diario de guardia. La primera travesía sigue ahí: dos señales y una medida de aceite al atracar.

![El diario en la WebUI muestra el rechazo inicial, las dos señales, el atraque y la ronda siguiente.](docs/screenshots/es/tide-log.webp)

<a id="topic-3"></a>

## Instalación

- **Android ARM64.** Descargue `MiniRP.apk`. En el primer inicio, siga la guía para añadir un proveedor y elegir el modelo predeterminado. Puede actualizar sobre la versión existente.
- **Windows x64:** Instala el MSI y abre MiniRP desde Inicio. El espacio de trabajo predeterminado está en `%LOCALAPPDATA%\MiniRP`.
- **Linux x86-64.** Ejecute `sudo apt install ./minirp_<版本>_amd64.deb` en Debian o Ubuntu o `sudo dnf install ./minirp-<版本>-1.x86_64.rpm` en distribuciones RPM. El espacio de trabajo de escritorio usa `$XDG_DATA_HOME/minirp`, que vale `~/.local/share/minirp` por defecto.
- **macOS ARM64.** Compile `MiniRP.app` desde el código fuente. El espacio de trabajo predeterminado es `~/Library/Application Support/MiniRP`. Consulte [compilar y ejecutar en macOS](docs/i18n/es/project/macos.md).

La versión de escritorio admite la ruta de un espacio de trabajo existente para conservar conversaciones, escenarios y modelos. Los ZIP y TAR.GZ antiguos se pueden descomprimir y ejecutar. Se siguen leyendo las claves de configuración `MINICHAT_*`; las nuevas usan `MINIRP_*`.

<a id="topic-4"></a>

## Conversaciones y juego

- **Consultar fuentes.** Los personajes pueden encargar al agente de búsqueda que encuentre fuentes. Expanda la traza para ver qué páginas buscó o leyó.
- **Cambiar el mundo.** En el panel del mundo, diga por ejemplo «El puerto se ha quedado sin luz; avanza hasta el siguiente relevo». El agente actualiza los hechos y la trama conforme a las reglas del escenario.
- **Interactuar en la respuesta.** En Android y la WebUI, los componentes OpenUI permiten consultar un estado, rellenar un formulario o ajustar valores en la propia respuesta.
- **Explorar otra trama.** Cree una rama desde un mensaje con instantánea para continuar con el mundo y los agentes de ese momento. Puede detener una respuesta en curso en cualquier momento. En Android y en la WebUI de escritorio, Reintentar genera otra respuesta desde el estado anterior al envío. Use las flechas junto al contador para cambiar entre ramas locales sin volver a consultar al modelo. Una rama explícita recibe un nombre localizado según el título de la conversación o escenario actual, por ejemplo «Rama de Puerto». Las variantes de reintentos comparten una entrada en la barra lateral y se pueden alternar mediante las flechas del mensaje original.

<a id="topic-5"></a>

## Funciones de los agentes

- **ChatAgent** lleva la conversación e invoca herramientas web y de búsqueda delegada. Su instrucción del sistema se configura por escenario y admite `{date}`.
- **EnvAgent** decide cuándo avanzar la trama según el diálogo, los hechos confirmados y las reglas. Puede modificar hechos, estado del mundo y fecha narrativa y confirmar los cambios.
- **PresetAgent** edita el escenario con herramientas específicas y lee documentos de ambientación y fichas para organizar personajes, reglas y apertura. En Android y escritorio, adjunta los archivos desde el selector de la conversación del escenario. Un escenario inacabado vuelve a abrirse en PresetAgent hasta que este termine la configuración con la herramienta.
- **SearchAgent** realiza una búsqueda o solicitud web por turno. Decide si buscar, cuántas rondas hacer, qué páginas recuperar y qué materiales recuperar de memoria, editar o guardar en caché. No hay límite de resultados finales.
- **BrowserAgent** es temporal. Opera páginas, recoge el texto completo, afina el Markdown en la base de datos y entrega el contenido y un resumen separado.
- **PluginAgent** asume el desarrollo delegado por PresetAgent. Escribe, depura, firma y despliega los complementos del escenario.

Los agentes comparten los eventos en flujo, el bucle de herramientas, la cancelación, la compresión del contexto y las herramientas de memoria de `AgentSession`. Expandir o contraer la interfaz no cambia los parámetros de razonamiento enviados al modelo.

ChatAgent, PresetAgent y PluginAgent pueden activar `Workspace` para ejecutar comandos Alpine 3.25 ARM64 e intercambiar datos entre Assets y archivos del invitado. PresetAgent y PluginAgent de un escenario comparten Asset URL y directorio de trabajo del contenedor. Android y Windows x64 incluyen el entorno y la imagen; el directorio acompaña a ramas y partidas guardadas. Antes de compilar, prepare la misma [imagen de contenedor y los entornos de cada plataforma](docs/i18n/es/project/agent-container.md).

Los agentes pueden activar `FFprobe` y `FFmpeg` por separado para leer metadatos, transcodificar o recortar medios. Ambas habilidades se ejecutan en el anfitrión e intercambian directamente los Assets de sesión. [Habilidades multimedia del anfitrión](docs/i18n/es/project/agent-container.md#topic-2)

<a id="topic-6"></a>

## Ejecutar la versión de escritorio

En Windows y Linux, `minirp` abre la WebUI en una ventana independiente. `minirp --web` usa el navegador predeterminado. Añade `--no-open` para iniciar solo el servicio local y mostrar el enlace de acceso, incluso sin entorno gráfico o desde WSL. Cada inicio usa un puerto de bucle local. Cada espacio de trabajo admite un solo proceso de escritorio. `Ctrl+C` detiene el servicio iniciado desde la consola.

La compilación requiere .NET SDK 10.0.405, Node.js 26 LTS, Python 3 y CMake. En Windows añada las herramientas de compilación de escritorio C++ de Visual Studio. Linux o WSL requieren clang, el paquete de desarrollo de zlib y el enlazador estándar de C/C++. Los scripts compilan un anfitrión ligero con una versión fija del SDK CEF y lo incluyen en el paquete. El uso de API o caché no inicia el navegador de recuperación.

<a id="topic-7"></a>

### Compilar paquetes de escritorio

Antes de generar un MSI, DEB, RPM o APK de distribución, sigue las [instrucciones de compilación del contenedor y las herramientas multimedia](docs/i18n/es/project/agent-container.md). Coloca el mismo archivo `ffmpeg-source.zip` en el directorio de ejecución de FFmpeg de cada plataforma.

En Windows, WiX Toolset 6 genera el MSI. El script copia el entorno y las licencias de la distribución Node.js x64 actual; indique su directorio con `-NodeRuntime`.

```powershell
dotnet tool install --global wix --version 6.0.2
pwsh -File eng/package-windows.ps1
```

En Linux, use `dpkg-deb` o `rpmbuild` en la arquitectura de destino; genere el RPM en la distribución de destino. Los paquetes se escriben por defecto en `artifacts/installers`. Las compilaciones Release autocontenidas para Windows x64 y Linux x64 recortan el host .NET. Para crear paquetes DEB amd64 también se necesitan GNU `ar` y `xz` para comprimir sin pérdida el código nativo, incluido ClearScript V8.

```sh
sh eng/package-linux.sh deb
sh eng/package-linux.sh rpm
```

Antes de empaquetar se comprueba el espacio libre en los volúmenes de los archivos temporales, los instaladores y las cachés de dependencias. El empaquetado de Windows y Android usa `artifacts/.scratch` de forma predeterminada. En Linux se usa `TMPDIR` o `/tmp`. Puedes configurar `MINIRP_BUILD_SCRATCH` para usar un volumen con más espacio. La variable también se aplica a las pruebas del núcleo y a las pruebas de humo de escritorio, que usan el directorio temporal del sistema de forma predeterminada. El empaquetado y las pruebas del núcleo limpian su espacio de trabajo al terminar y, en la siguiente ejecución, eliminan los directorios de trabajo de más de un día que no estén en uso. El script de empaquetado de Android para PowerShell y la compilación de las pruebas del núcleo también requieren Python 3. Si WSL no puede ejecutar programas de Windows, configura `MINIRP_WSL_HOST_PATH` con el punto de montaje del volumen de Windows que contiene el disco virtual, como `/mnt/c`, para comprobar también el espacio del host.

<a id="topic-8"></a>

### Ejecutar desde el código fuente

Las conversiones de imagen y medios en escritorio usan `ffmpeg` y `ffprobe` incluidos en la aplicación. Los metadatos y renderizado PDF usan `pdfinfo` y `pdftoppm`; para crear un PDF desde una imagen se usa `img2pdf`. La lectura de texto y el intercambio de Asset URL funcionan por separado.

```powershell
pwsh -File eng/build-desktop.ps1
.\artifacts\desktop\win-x64\minirp.exe .
.\artifacts\desktop\win-x64\minirp.exe --web .
```

Para compilar y ejecutar en Linux o WSL:

```sh
sh eng/build-desktop.sh
./artifacts/desktop/linux-x64/minirp .
./artifacts/desktop/linux-x64/minirp --web .
```

En Windows y Linux, `MINIRP_WEB_PREBUILT` permite indicar un directorio de recursos estáticos ya generados. Debe contener el `index.html` de la WebUI y el `openui/index.html` de OpenUI de escritorio.

En Linux ARM64, la salida está en `linux-arm64`. La compilación incluye la imagen Alpine Room preparada y el curl autónomo de Linux. Use `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME` y `MINIRP_CURL_RUNTIME` para indicar otras ubicaciones. Linux puede usar el `qemu-system-aarch64` del sistema. Para preparar imagen y curl, véase [contenedor de agentes](docs/i18n/es/project/agent-container.md).

La ventana WebUI y BrowserAgent usan el mismo ejecutable de navegador verificado, pero cada ventana y tarea de recuperación tiene su perfil, cookies y caché. Windows prueba primero WebView2 Evergreen y luego Chrome y Edge instalados. Linux prioriza Playwright Chromium completo y luego Chromium, Chrome o Edge del sistema, incluido Snap Chromium si puede iniciarse. El shell headless por sí solo no proporciona ventana. Use un usuario normal de Linux para activar el aislamiento del navegador.

Si falta un entorno adecuado, MiniRP busca primero un CEF local compatible. La primera descarga indica su finalidad y tamaño; tras confirmar, muestra el progreso y se puede cancelar. Una vez verificado, lo guarda en una caché versionada del usuario y reanuda la operación. Elija «Más tarde» para posponer. Linux usa Zenity para el diálogo gráfico. `MINIRP_BROWSER` ajusta la preferencia y `MINIRP_BROWSER=cef` fuerza CEF. En modo portátil, la variable `MINIRP_BROWSER_DATA_DIR` admite una ruta absoluta para la raíz de caché.

Crea o importa un escenario al iniciar por primera vez. Gestiona los modelos y proveedores en la configuración de la WebUI, que se guarda en `.minirp-desktop.json` en el espacio de trabajo. Los archivos `.env` existentes aún pueden configurar el proveedor de entorno. Consulta el formato en `.env.example`. Los campos de clave API se muestran ocultos.

Instale las dependencias Playwright del repositorio con `npm ci` y ejecute `node tests/desktop-web-smoke.mjs <minirp 路径>` para probar la WebUI empaquetada en un espacio aislado. La prueba usa un modelo simulado local y Playwright Chromium por defecto. Con `MINIRP_TEST_BROWSER=chrome` puede seleccionar Chrome ya instalado.

<a id="topic-9"></a>

## Android

Hay una compilación Android ARM64. Se necesita Android Studio o JDK 25, SDK 37, NDK 30.0.16248370 y Node.js 26 LTS. Seleccione el JDK mediante `JAVA_HOME` o PATH y el SDK de Android con `ANDROID_HOME`. Gradle usa el archivo de bloqueo para generar los recursos OpenUI incluidos en el APK.

```powershell
pwsh -File eng/build-android.ps1 -Install
```

Si hay varios dispositivos, consulte sus números de serie con `adb devices` y elija el destino con `-Device`. Añada `-Optimized` para generar un APK con firma de depuración y reducción de código y recursos de producción, apto para verificar mediante actualización.

Salida: `artifacts/MiniRP.apk`. También puede abrir `apps/android` en Android Studio; ejecute primero `eng/build-native.ps1 -Runtime linux-bionic-arm64` para generar la biblioteca nativa.

En Android, las conversaciones del mundo y del escenario tienen páginas de pantalla completa. El chat admite Markdown en flujo, trazas de herramientas plegables y adjuntos. Las trazas de búsqueda aparecen sangradas. Al mantener pulsado un mensaje compatible se crea una rama con el mundo y los agentes anteriores al envío. Los mensajes antiguos sin instantánea no admiten ramas. EnvAgent actualiza los títulos de las salas normales y de elenco mediante la Library del mundo. EnvAgent asigna un título a una sala normal sin nombre tras completar el primer turno. Pida a EnvAgent que actualice el título en la conversación del mundo o cámbielo manualmente en los ajustes del chat.

Un escenario puede definir para ChatAgent un mensaje del sistema inicial oculto. En ese caso aparece «Nueva conversación» en el inicio y ChatAgent genera el saludo al crearla. Véase [elegir la apertura de una conversación nueva](docs/i18n/es/presets/workflows.md#topic-2).

ChatAgent puede activar `OpenUI` para insertar en Markdown interfaces interactivas en flujo: gráficos, tablas, formularios, cálculos locales, filtros, imágenes y mapas. Pruebe «Crea una calculadora de presupuesto de viaje en la que pueda cambiar el número de personas y días». La interfaz se guarda con el chat y los campos introducidos se conservan al desplazar o expandir durante la ejecución. Véase [interfaz generativa en Android](docs/i18n/es/android/generated-ui.md).

En el primer inicio en Android, la guía ayuda a añadir un proveedor, obtener modelos y elegir el predeterminado. «No lo entiendo» permite copiar una petición de ayuda sobre modelos o búsqueda y recuperación web. Pida a su asistente que encuentre servicios disponibles en su región, compruebe los precios de suscripción y API y le guíe según la documentación oficial.

En «Proveedores» configure nombre, protocolo, dirección y clave API. En «Modelos» obtenga los modelos disponibles, guarde los habituales y asigne modelos a agentes. Bajo la entrada también puede cambiar los modelos de los agentes de la página. Los proveedores se guardan en DataStore y las claves se cifran con AES-GCM y Android Keystore. El selector permite adjuntar archivos ordinarios de cualquier tipo. Los agentes acceden a ellos mediante su Asset URL. El envío directo de imágenes, audio, PDF o vídeo al modelo como contenido multimedia depende del protocolo y del modelo. El panel lateral usa Paging 3 por escenario; por defecto muestra la lista de chats y contrae la de escenarios.

La interfaz Android usa recursos de cadenas. AGP genera la lista de idiomas. Se puede elegir el idioma de la aplicación desde el sistema, con compatibilidad para versiones antiguas mediante AppCompat. Los iconos direccionales se reflejan en RTL. Los iconos de la interfaz proceden del subconjunto oficial de Google Fonts Material Symbols. El diseño del icono de la aplicación y los recursos para exportarlo en cada plataforma están en `assets/branding`.

La compatibilidad NativeAOT de .NET con Android/bionic sigue siendo experimental. Los adaptadores de Android y escritorio gestionan red y navegador; el núcleo C# se encarga de la orquestación, conversión de protocolos y almacenamiento. El proyecto ha verificado los binarios para Windows x64, WSL Linux x64 y Android ARM64. Los núcleos Linux y macOS usan sus propias cadenas NativeAOT.

<a id="topic-10"></a>

## Proveedores

Los protocolos nativos son OpenAI Responses, OpenAI Chat Completions, Anthropic Messages, Gemini y Ollama. La configuración compatible con OpenAI cubre DeepSeek, OpenRouter, Groq, Mistral, xAI, Together, Fireworks, SiliconFlow, Alibaba Cloud, Moonshot, Z.ai, Cerebras, SambaNova, Perplexity, NVIDIA, GitHub Models, LM Studio y direcciones personalizadas.

Los ajustes de proveedores de Android y la configuración de proveedores en la WebUI de escritorio ofrecen [plantillas para Coding Plan, Agent Plan y suscripciones de modelos](docs/i18n/es/project/provider-plans.md).

En Android o en la WebUI de escritorio, abre Ajustes → Agentes para elegir los modelos de descripción de imágenes y audio. MiniRP activa por defecto las descripciones de los medios que el modelo de chat no admite según sus capacidades de entrada conocidas y su protocolo. Una vez elegido el modelo descriptivo correspondiente, el chat recibe la descripción y el enlace al adjunto original.

La descripción de audio incluye el habla reconocible y los sonidos pertinentes. Use Gemini o un servicio compatible con OpenAI Chat Completions que admita audio. Si hay que convertirlo, la descripción puede abarcar solo los primeros 30 segundos; el modelo recibe los límites del fragmento.

Si se desconocen las modalidades de entrada del modelo de chat, las descripciones se generan por defecto cuando se ha configurado el modelo de descripción correspondiente. Puede desactivar cada tipo de descripción en los ajustes del modelo de chat. La solicitud solo contiene el adjunto correspondiente y las instrucciones descriptivas.

La compatibilidad depende de los modelos, llamadas de herramientas y parámetros de razonamiento realmente admitidos. Las pruebas de protocolo usan datos locales y no se ha probado cada servicio con una clave real. El acceso a cuentas de nube y la autenticación firmada exclusivos de una plataforma quedan fuera de la configuración actual por claves.

La búsqueda web admite DeepSeek, Tavily, Exa y Brave Search; la recuperación admite DeepSeek, Tavily y Exa. En Android y WebUI, abra «Ajustes → API de búsqueda y recuperación → Proveedores» para elegir por separado servicios y claves. Una misma clave de servicio sirve para ambas funciones. DeepSeek reutiliza por defecto la clave guardada del proveedor de modelos.

Configura los servicios y las claves en los ajustes de investigación de la WebUI o selecciona los servicios mediante `MINIRP_SEARCH_PROVIDER` y `MINIRP_FETCH_PROVIDER`. Para las claves use `MINIRP_SEARCH_API_KEY` (DeepSeek), `MINIRP_TAVILY_API_KEY`, `MINIRP_EXA_API_KEY` o `MINIRP_BRAVE_SEARCH_API_KEY`.

Las claves de búsqueda y recuperación son opcionales. Si el servicio elegido falta, falla o no devuelve resultados, `realSearch` prueba la [API de búsqueda sin clave de Mwmbl](https://developer.mwmbl.org/). Si tampoco obtiene resultados utilizables, BrowserAgent prueba sitios sucesivamente en el navegador local: Baidu y Bing en China continental; Google, DuckDuckGo y Bing en otras regiones. Todas las fuentes usan el mismo formato. Por defecto, la recuperación usa Fetch en el navegador local si la API no está disponible.

<a id="topic-11"></a>

## Flujo de trabajo web

En un escenario, `agentic_search` se activa por defecto. La habilidad `Search` de ChatAgent delega entonces en SearchAgent mediante `search` y `openUrl`. EnvAgent, PresetAgent y PluginAgent también reciben solo esas dos herramientas y usan la búsqueda y la caché web de su propio ámbito. Sin delegación, ChatAgent investiga directamente con `SearchFull` y EnvAgent puede añadir indicaciones para el mundo actual.

`realFetch({ url, backend })` mantiene la misma interfaz de herramienta:

- `api` solo llama a la API de recuperación elegida.
- `local` usa explícitamente un BrowserAgent temporal, por ejemplo para volver a obtener una página aparentemente truncada.
- `api_then_local` usa el navegador local si la API falla, agota el tiempo o devuelve el cuerpo vacío.
- `auto` sigue la estrategia configurada por defecto.

Si la API no indica de forma fiable la integridad, se registra `unknown`. La captura local no impone límite de caracteres al cuerpo: el original se archiva íntegro, la versión editada se guarda en `page/markdown` y los contenidos largos se leen por páginas desde la base. El resumen usa su propio campo. Se marcan los marcos incrustados inaccesibles para no presentar como completa una captura parcial.

Localice la caché de investigación de la sesión con `api.Library.read(await api.Storage.getLibrary("research"))`. Consulte los resultados y edite los registros autorizados. SearchAgent envía la selección mediante `SearchWorkflow`. Las ramas y los archivos conservan la versión de la caché.

BrowserAgent usa `Browser` para operar la página y recopilar su contenido. Una tarea de recuperación envía el cuerpo mediante `BrowserFetchWorkflow`; una tarea de página de resultados envía sus resultados mediante `BrowserSearchWorkflow`. BrowserAgent también puede usar `SearchFull` para llamar a la API configurada o consultar la caché. La tarea de navegador actual ejecuta las operaciones web locales.

Los agentes pueden crear y gestionar archivos de sesión con `api.ContainerFS` / `api.Assets` y ofrecer enlaces de descarga Markdown en sus respuestas. Las tarjetas OpenUI en Android también admiten imágenes Asset y enlaces de descarga.

Las herramientas de navegador localizan elementos mediante referencias de la instantánea: `browserNavigate`, `browserSnapshot`, `browserClick`, `browserType`, `browserPressKey`, `browserScroll`, `browserWait`, y envían con `capturePage` / `finishFetch`. El escritorio reutiliza Playwright MCP oficial y el SDK MCP de C#; Android implementa la misma interfaz con WebView. Solo el código fijo de captura ejecuta JavaScript en la página. El modelo no dispone de una herramienta de ejecución de código del anfitrión.

Fuentes de diseño: [Playwright MCP](https://playwright.dev/mcp/introduction), [instantáneas y referencias](https://playwright.dev/mcp/snapshots), [agent-browser](https://github.com/vercel-labs/agent-browser), [browser-use](https://docs.browser-use.com/open-source/tools), [Microsoft UFO MCP](https://microsoft.github.io/UFO/mcp/overview/), [controladores computer-use de OpenAI](https://developers.openai.com/api/docs/guides/tools-computer-use-sdk-drivers).

<a id="topic-12"></a>

## Contexto y almacenamiento

Las sesiones y bases SQLite de ChatAgent, EnvAgent y SearchAgent se guardan por separado en `conversations/<preset>/<chat>/agents`. PresetAgent guarda su sesión y base en `preset_sessions/<preset>`, compartidas por todos los chats del escenario. La base del BrowserAgent temporal se encuentra en el directorio `fetch` del chat.

Obtenga la URL de la memoria del agente actual con `api.Storage.getLibrary("memory")` y ábrala con `api.Library.read(url)` para acceder a `notes`. En `history`, el almacén `messages` es de solo lectura. Use `api.Ripgrep.search` para localizar registros y `api.Ripgrep.replace` para editar campos permitidos. Los cambios confirmados se conservan al cancelar o restablecer Code Mode.

Se pide a los agentes que registren de forma proactiva la información duradera y actualicen las notas obsoletas. `api.Library.read(await api.Storage.getLibrary("history"))` buscan y leen por páginas los mensajes originales de su sesión sin depender del contexto del modelo. La compresión actualiza un resumen de tareas, hechos, referencias y claves de base de datos. Al aplicar un punto de control en segundo plano, se sustituye todo el historial que cubre y se conservan los mensajes posteriores. La compresión en primer plano conserva la entrada pendiente. Al aplicar un resumen, se archivan el historial sustituido y el punto de control anterior. El progreso del mundo y la caché de búsqueda se aíslan por chat; las ramas recuperan las versiones correspondientes.

Todos los agentes usan la misma ruta de sesión para construir solicitudes, estimar la entrada y aplicar la compresión. La estimación incluye instrucciones, mensajes, adjuntos y herramientas realmente enviados por el protocolo. Si el proveedor comunica los tokens de entrada, las solicitudes siguientes reutilizan esa referencia mientras siga siendo válida y solo estiman lo añadido. La compresión, reescritura de historial o cambio de modelo invalidan la referencia. PresetAgent lee la configuración con `api.Storage.getContainer("preset")` → `preset.library`; la instantánea permanece en el almacenamiento del escenario.

La compresión asíncrona está activa por defecto. Al alcanzar el 70 % de la ventana, se empieza a preparar un punto de control en segundo plano. A partir del 80 %, se puede aplicar un punto de control terminado y reincorporar los mensajes nuevos. Mientras se prepara, el agente sigue respondiendo hasta alcanzar el 95 % de uso con la configuración predeterminada. Tanto la compresión síncrona como la asíncrona crean una rama de la sesión, continúan con el modelo elegido y añaden al final un mensaje del sistema para generar el punto de control. La rama conserva el prefijo de mensajes originales que cabe en la ventana y tiene acceso de lectura a notas y archivos. El punto de control orienta a agentes futuros hacia hechos relevantes y claves exactas de la base. La reutilización del prefijo en caché depende del proveedor.

Tras aplicar un punto de control, MiniRP vuelve a estimar el uso con el contenido conservado. En los ajustes del modelo guardado, en Android o en la WebUI de escritorio, puedes reducir la ventana de contexto, cambiar los umbrales de compresión y activar o desactivar la compresión asíncrona. Borra o restablece el campo de tamaño para usar el valor indicado por la API del modelo o, si falta, el valor de reserva del proveedor. Se reserva espacio para la salida del modelo.

Los chats del antiguo formato Python se importan automáticamente y se crea una copia del original en `migration/python-v1.json` del directorio del chat. Se conserva el antiguo `world_state.json` y se migran el progreso del mundo y la caché del escenario al importar. El entorno Python se retiró de la rama principal. Su última versión ejecutable es el commit de Git `24a52c2`.

<a id="topic-13"></a>

### Exportar e importar

- Abra los ajustes del chat en el menú de más opciones de la esquina superior derecha para elegir una imagen o restaurar la predeterminada. Cada chat normal y cada chat de grupo tiene su propia imagen. La barra lateral muestra el título y otros datos de la lista. Las imágenes siguen apareciendo en los mensajes y otras vistas pertinentes.
- En salas corales de Android y WebUI, las burbujas muestran otros chats grupales en los que estás presente. Desactiva Copilot para responder directamente. En Android, activa la ventana flotante y permite que MiniRP se muestre sobre otras aplicaciones para seguir usando los mismos controles en segundo plano. Verás todos los grupos en los que estés presente o solo Copilot si está activado. Los avisos de mensajes nuevos se activan por separado y requieren permiso para enviar notificaciones.
- En el Modo profesional, pulsa ⓘ junto al botón de ramificación para ver los detalles de la respuesta o abre «Detalles de la conversación» arriba a la derecha. El consumo suma las solicitudes al modelo. La entrada incluye los tokens en caché y la salida incluye los de razonamiento. La ventana de contexto muestra la entrada de la última solicitud e indica si es una estimación.
- En Android, «Más opciones» exporta la transcripción JSONL de chats ordinarios y de elenco. El botón de descarga también exporta desde las transcripciones del mundo, escenario y subagente de complementos. En este último se exporta la ejecución seleccionada. Espere a que termine la respuesta o herramienta activa, o deténgala antes de exportar. En escritorio ejecute `/export-transcript 文件名.jsonl` en la entrada del chat o panel actual.
- El JSONL usa UTF-8. La primera línea indica tipo y origen de la transcripción. Cada línea siguiente registra un mensaje, razonamiento, llamada de herramienta y resultado, tarjeta o estado de subagente. Los adjuntos solo incluyen nombre y tipo de medio. Revise antes de compartir: el archivo puede contener conversaciones privadas.
- En la lista de Android, mantenga pulsado un Room para exportarlo. Si es de elenco se incluyen todos sus chats.
- En la lista de escenarios Android, mantenga pulsado un escenario para exportarlo o guardar la partida. El escenario contiene configuración y complementos propios. La partida añade Room, sesiones, adjuntos, instantáneas de ramas y datos de complementos dentro del ámbito.
- En Android o WebUI abra el selector de escenarios y use «Importar…» al pie para elegir el tipo o consultar las instrucciones. La WebUI de escritorio importa directamente los archivos de chat `.minirp-room`.
- En escritorio, seleccione el escenario o Room y use `/export-room <文件>`, `/export-preset <文件>` o `/export-save <文件>`. Para recuperar: `/import-preset <文件>` o `/import-save <文件>`.

La importación conserva UUID y firmas. Si coincide el identificador y difiere el contenido, se detiene y conserva los datos locales. Compartir una partida puede revelar chats y adjuntos privados. No se exportan credenciales de proveedores, claves privadas de firma ni borradores sin publicar.

<a id="topic-14"></a>

## Complementos

Android y escritorio usan el mismo paquete `.plugin` firmado. Cada complemento reutiliza su propio isolate V8. El manifiesto declara Actions, Assets, Skill, adjuntos y ajustes. Las Actions entregan eventos por URL; los Assets se leen por flujos de bytes WHATWG. El acceso entre paquetes se verifica por visibilidad y certificado de firma. El complemento integrado `base` ofrece ajustes, guía de creación de escenarios, licencias y herramientas de consulta y edición. Los agentes reciben adjuntos y recursos de herramientas mediante Asset URL. `Assets` está activo por defecto para los agentes autorizados.

[Desarrollar, firmar e instalar](docs/i18n/es/plugins/getting-started.md) · [Referencia completa de la API](docs/i18n/es/plugins/README.md) · [SDK de complementos](sdk/javascript/) · [Ejemplos de complementos](examples/stream-assets/plugin/) · [Licencia MIT](LICENSE)

<a id="topic-15"></a>

## Código y verificación

El núcleo de MiniRP usa .NET 10 y C#. El escritorio sirve la WebUI React incluida mediante ASP.NET Core. WebUI y Android comparten recursos de traducción y renderizador de tarjetas OpenUI. Android usa Kotlin y Jetpack Compose Material 3 Expressive. Los anfitriones llaman al mismo núcleo NativeAOT mediante una ABI C UTF-8.

La [estructura del proyecto](docs/i18n/es/project/README.md) enumera HarnessCore, escritorio, Android, pruebas, SDK y puntos de entrada de compilación.

El núcleo NativeAOT genera P/Invoke mediante `LibraryImport`, usa un generador de código fuente para JSON y el analizador de .NET para SSE. La ABI C gestiona sesiones y eventos con `mc_create`, `mc_dispatch`, `mc_poll`, `mc_release` y `mc_destroy`, y transfiere bytes sin procesar con `mc_binary_take` y `mc_binary_write`. Los anfitriones compatibles con las notificaciones de eventos pueden esperar en su hilo de lectura con `mc_wait_for_events` y finalizar la espera con `mc_stop_waiting_for_events` antes de destruir el núcleo. Los que implementen el protocolo de VM de Code Mode por Run pueden registrar esta capacidad con `mc_enable_code_mode_run_vm`.

```powershell
dotnet run --project tests/MiniRP.Core.Tests
.\apps\android\gradlew.bat -p apps/android :app:connectedDebugAndroidTest
```
