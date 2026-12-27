<a id="topic-1"></a>

# Modos de conversación y salas

## Juego automático con Copilot

Pide a PresetAgent que active Copilot en el editor de preajustes. `copilot` configura `enabled` y, si se indica, `player_prompt` con el personaje, lo que sabe y su objetivo inicial. Funciona en salas con un solo chat y en el modo de elenco.

Copilot sigue el objetivo del jugador. Si hay una decisión que cambia el rumbo de la historia, se detiene y muestra opciones encima del campo de texto. Elige una o escribe tu propia respuesta. En los demás momentos, usa el campo para darle instrucciones privadas. Copilot responde brevemente a tu mensaje o elección y te informa al revisar pistas, cambiar de escena o avanzar en la historia. Los mensajes cortos no interrumpen la historia y las respuestas largas te dan tiempo para leer.

En el modo de elenco, Copilot sigue las reglas de cada grupo al entrar y salir de escenas. Al explorar otros chats, una ventana flotante muestra su escena actual. Tócala para abrir Copilot y vuelve para regresar a la página anterior. En el modo manual, únete desde abajo y sal con el icono de salida superior. Puedes añadir una nota en Más opciones.

<!-- doc-languages -->
[简体中文](../../../presets/modes.md) · [繁體中文](../../zh-TW/presets/modes.md) · [English](../../en/presets/modes.md) · [日本語](../../ja/presets/modes.md) · [한국어](../../ko/presets/modes.md) · **Español** · [Français](../../fr/presets/modes.md) · [Deutsch](../../de/presets/modes.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Elegir un modo de conversación

| Modo | Qué verá | Reparto de tareas |
| --- | --- | --- |
| Un personaje y un mundo cambiante | Habla con un personaje mientras cambia el mundo que lo rodea. | ChatAgent interpreta al personaje y EnvAgent gestiona los hechos confirmados y los cambios. Las búsquedas respetan los límites de lo que el personaje puede saber. |
| Elenco de personajes y mundo cambiante | Abra una sala y elija una de sus conversaciones. Un personaje puede participar en varias conversaciones de la misma sala. | Cada personaje tiene su propia sesión y memoria. EnvAgent gestiona las conversaciones y sus miembros dentro de la sala. Los participantes reciben cada mensaje como un mensaje del sistema que indica su procedencia. |
| Juego de rol de mesa | Habla con el director de juego. Él describe la escena, explica las reglas y resuelve las consecuencias; usted decide cómo actuar. | ChatAgent dirige la partida y EnvAgent gestiona el mundo. Para una tirada, el director puede invocar un complemento de reglas habilitado o pedir al jugador el resultado. La búsqueda prioriza las reglas y los documentos de contexto y distingue entre reglas originales y variantes. |

Los escenarios de elenco tienen una estructura distinta de la de los escenarios ordinarios. Para cambiar a la otra estructura, cree un escenario nuevo. El modo de un personaje y el juego de mesa usan la estructura ordinaria.

<a id="topic-3"></a>

## Personajes y estado de un escenario de elenco

Una sala de elenco requiere al menos dos personajes y un Chat. PresetAgent define para cada personaje un `id` estable, nombre visible, motivación y punto de vista, y asigna identificadores de miembros a cada Chat. La aplicación asigna UUID distintos al Room nuevo y a cada uno de sus Chat. Por defecto se comparte un pequeño número de Chat organizados por escena. Un personaje puede aparecer en varias: en un restaurante nocturno, el dueño participa en la cocina y el comedor, los clientes solo en el comedor.

**Cada personaje del Room tiene un ChatAgent exclusivo.** La sala prepara en paralelo a los personajes. Mientras el usuario permanezca en el Room, todos siguen recibiendo los mensajes de sus escenas y deciden cuándo actuar, hablar o esperar. Siguen trabajando al cambiar de escena o regresar a la vista general de la sala. Hablan en los Chat de los que son miembros mediante `api.Communications.chatSend`. EnvAgent gestiona el mundo y las pertenencias e informa a los interesados mediante Chat o mensaje privado.

El parámetro opcional `attachments` de `chatSend` y `sendMessage` es una lista `AssetURL[]` autorizada, por ejemplo `[assetUrl]`, donde cada elemento es un objeto `{type:"asset",href:...}` y concede lectura al destinatario. El cuerpo `text` sigue siendo textual. Usa `assetUrl.href` para un enlace Markdown en el cuerpo.

La sesión, la memoria y el estado de las habilidades se identifican por **Room e identificador de personaje**. Al reabrir un Room, cada personaje retoma su sesión persistente. Un Room nuevo parte de las definiciones iniciales del escenario. Los mensajes conservan su origen y remitente y llegan a los personajes autorizados. Un personaje puede contar más adelante lo que ha visto; el escenario debe definir cuándo se permite y con qué consecuencias.

Un Room nuevo se abre cuando todos los personajes han terminado la preparación y la apertura. Cada personaje decide cuándo informar de su progreso con `api.RoomLoading.roomProgress`. Informa del máximo cuando termina todo el trabajo de carga, incluida la apertura que indique el escenario. Si hay instrucciones de apertura, cada personaje realiza una apertura por sala, consulta sus chats grupales con la Library `chats` y usa `api.Communications.chatSend` para intervenir en ninguno, uno o varios. Los mensajes posteriores indican su origen y cada personaje sigue eligiendo dónde hablar. El manifiesto del complemento puede declarar un máximo de progreso por personaje. [Declaración de progreso](../plugins/runtime.md#topic-5)

EnvAgent crea chats de grupo, cambia sus miembros y archiva los que salen de la trama mediante la Library `chats`. El archivo conserva el historial y las trazas de ejecución. El grupo sale de la lista activa y se detienen las respuestas pendientes que había provocado. Si el usuario estaba viendo ese chat, vuelve a la vista general del Room. [Guiar a EnvAgent desde un complemento](../plugins/harness.md#topic-3)

En la vista general del Room en WebUI o Android, abra «Más → Chats grupales archivados» para consultar el historial en modo de solo lectura. Después vuelva a la lista de archivos.

La sala muestra juntos los chats grupales y privados, cada uno en su grupo. Activa el modo profesional en Ajustes → Apariencia y comportamiento para ver el selector de listas y los accesos rápidos a modelos en el campo de entrada.

PresetAgent habilita los chats privados con `ensemble.private_chat_group` en `preset.library`. Define su `name` y usa `prompt` para explicar a los personajes cómo usar el canal y quién puede leerlo. Usa `null` para desactivarlo. Los chats existentes conservan su ID y su historial. El personaje de `ensemble.player` usa el mismo ID de agente con el control manual y con Copilot.

PresetAgent escribe en `preset.library`, en el campo `ensemble.loading_messages`, entre 3 y 6 frases rotativas. Use el idioma del usuario; cada frase debe evocar una imagen breve con topónimos, escenas cotidianas, sonidos u objetos del mundo. Evite secretos, sucesos futuros y progresos de carga ficticios. En una estación espacial: «Una fila de balizas pasa ante el ventanal». «A la entrada de la bodega, el cuadrante de anoche sigue sujeto al tablón». La interfaz muestra el progreso real.

Al diseñar el elenco, PresetAgent especifica primero a quién pertenece cada estado, quién lo modifica, quién puede verlo y cómo se sincroniza.

- **Estado del Room.** Registra hechos compartidos, fases de misión y sucesos públicos. El estado `room` del complemento del escenario es la fuente autorizada; los personajes con permiso lo confirman y modifican con las herramientas del complemento. Defina los valores iniciales de los Room nuevos y las condiciones para avanzar en la escena.
- **Estado y mensajes del Chat.** Recogen acuerdos de ese Chat, pistas locales y comunicaciones entre miembros. Use el estado `chat` del complemento para datos de lectura estructurada. Los personajes envían mensajes a sus Chat con `api.Communications.chatSend` y EnvAgent dirige los suyos con `api.Communications.chatSend`. Distinga canales homónimos mediante un identificador estable de Chat.

En PresetAgent, elige un nombre para las intervenciones de EnvAgent, como Director de juego, Narrador o Avisos de estado. `env_agent.chat_identity` lo guarda en `env_agent.chat_identity`. EnvAgent puede publicar con ese nombre mediante `api.Communications.chatSend` en Chats ordinarios y en Chats públicos de un elenco. Borra el nombre para desactivar la función. Los preajustes anteriores la tienen desactivada. Sirve para dirigir partidas de mesa, mostrar el estado y hacer avanzar la historia. Las instrucciones de cada Agent definen su función.
- **Información privada de los personajes.** Guárdela en la sesión del personaje, en sus mensajes privados o en un estado de complemento limitado expresamente a ese personaje. Un secreto de un Chat permanece en su ámbito. El ámbito Preset sirve para reglas y plantillas iniciales comunes a varios Room.
- **Sincronización.** El complemento valida y confirma la nueva revisión y luego publica un mensaje de Chat con el origen para los personajes que deben conocerlo. Los destinatarios pueden leer el estado estructurado o suscribirse mediante la Skill del complemento y contrastar los hechos importantes con la revisión actual antes de actuar. Asigne identificadores estables a eventos que puedan reintentarse. Detecte escrituras simultáneas mediante la revisión y, si hay conflicto, vuelva a leer antes de decidir.

Pida a PresetAgent que implemente el estado compartido con `PluginDev`. Indíquele el nombre del complemento, los campos de estado, los ámbitos, los permisos de lectura y escritura, los eventos y los casos de prueba. Use al menos dos Chat en un Room para comprobar que los miembros comunes mantienen el estado, que quienes no pertenecen al Chat no reciben información local y que un evento repetido solo se confirma una vez. Compruebe después la recuperación al reabrir el Room y el aislamiento entre distintos Room. Véase la [guía de integración de complementos](../plugins/automation.md).
