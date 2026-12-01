<a id="topic-1"></a>

# Modos de conversación y salas

<!-- doc-languages -->
[简体中文](../../../presets/modes.md) · [繁體中文](../../zh-TW/presets/modes.md) · [English](../../en/presets/modes.md) · [日本語](../../ja/presets/modes.md) · [한국어](../../ko/presets/modes.md) · **Español** · [Français](../../fr/presets/modes.md) · [Deutsch](../../de/presets/modes.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Elegir un modo de conversación

| Modo | Qué verá | Reparto de tareas |
| --- | --- | --- |
| Un personaje y un mundo cambiante | Habla con un personaje mientras cambia el mundo que lo rodea. | ChatAgent interpreta al personaje y EnvAgent gestiona los hechos confirmados y los cambios. Las búsquedas respetan los límites de lo que el personaje puede saber. |
| Elenco de personajes y mundo cambiante | Abra una sala y elija una de sus conversaciones. Un personaje puede participar en varias conversaciones de la misma sala. | Cada personaje tiene su propia sesión, memoria y sesión de búsqueda. EnvAgent gestiona las conversaciones y sus miembros dentro de la sala. Los participantes reciben cada mensaje como un mensaje del sistema que indica su procedencia. |
| Juego de rol de mesa | Habla con el director de juego. Él describe la escena, explica las reglas y resuelve las consecuencias; usted decide cómo actuar. | ChatAgent dirige la partida y EnvAgent gestiona el mundo. Para una tirada, el director puede invocar un complemento de reglas habilitado o pedir al jugador el resultado. La búsqueda prioriza las reglas y los documentos de contexto y distingue entre reglas originales y variantes. |

Los escenarios de elenco tienen una estructura distinta de la de los escenarios ordinarios. Para cambiar a la otra estructura, cree un escenario nuevo. El modo de un personaje y el juego de mesa usan la estructura ordinaria.

<a id="topic-3"></a>

## Personajes y estado de un escenario de elenco

Una sala de elenco requiere al menos dos personajes y un Chat. PresetAgent define para cada personaje un `id` estable, nombre visible, motivación y punto de vista, y asigna identificadores de miembros a cada Chat. La aplicación asigna UUID distintos al Room nuevo y a cada uno de sus Chat. Por defecto se comparte un pequeño número de Chat organizados por escena. Un personaje puede aparecer en varias: en un restaurante nocturno, el dueño participa en la cocina y el comedor, los clientes solo en el comedor.

**Cada personaje del Room tiene un ChatAgent exclusivo.** La sala prepara en paralelo a los personajes y sus SearchAgent opcionales. Mientras el usuario permanezca en el Room, todos siguen recibiendo los mensajes de sus escenas y deciden cuándo actuar, hablar o esperar. Siguen trabajando al cambiar de escena o regresar a la vista general de la sala. Hablan en los Chat de los que son miembros mediante `chat_send`. EnvAgent gestiona el mundo y las pertenencias e informa a los interesados mediante Chat o mensaje privado.

La sesión, la memoria y el estado de las habilidades se identifican por **Room e identificador de personaje**. Al reabrir un Room, cada personaje retoma su sesión persistente. Un Room nuevo parte de las definiciones iniciales del escenario. Los mensajes conservan su origen y remitente y llegan a los personajes autorizados. Un personaje puede contar más adelante lo que ha visto; el escenario debe definir cuándo se permite y con qué consecuencias.

Un Room nuevo se abre cuando todos los personajes han terminado la preparación y la apertura. Cada uno informa de su progreso con `room_progress` y confirma con `room_ready` que ha asimilado su papel y las reglas. Si hay instrucciones de apertura, cada personaje realiza una apertura por sala, consulta sus chats grupales con `my_chats` y usa `chat_send` para intervenir en ninguno, uno o varios. Los mensajes posteriores indican su origen y cada personaje sigue eligiendo dónde hablar. El manifiesto del complemento puede declarar un máximo de progreso por personaje. [Declaración de progreso](../plugins/runtime.md#topic-5)

EnvAgent crea chats grupales con `create_ensemble_chat`, cambia sus miembros con `set_chat_members` y archiva con `delete_ensemble_chat` los que salen de la trama. El archivo conserva el historial y las trazas de ejecución. El grupo sale de la lista activa y se detienen las respuestas pendientes que había provocado. Si el usuario estaba viendo ese chat, vuelve a la vista general del Room. [Guiar a EnvAgent desde un complemento](../plugins/harness.md#topic-3)

En la vista general del Room en WebUI o Android, abra «Más → Chats grupales archivados» para consultar el historial en modo de solo lectura. Después vuelva a la lista de archivos.

La escena muestra las intervenciones públicas y los personajes que están pensando. En «Mensajes privados», abajo a la derecha de la sala, elija un personaje para hablar en privado o consultar su traza de ejecución detallada.

PresetAgent puede usar `configure_experience` para configurar `ensemble.direct_messages_in_story`. Con `true` los mensajes privados forman parte de la historia. Con `false` la entrada muestra un aviso de fuera de personaje (OOC) y los privados solo reciben mensajes del sistema. Los escenarios antiguos sin ese campo conservan el modo narrativo.

PresetAgent escribe en `configure_experience`, en el campo `ensemble.loading_messages`, entre 3 y 6 frases rotativas. Use el idioma del usuario; cada frase debe evocar una imagen breve con topónimos, escenas cotidianas, sonidos u objetos del mundo. Evite secretos, sucesos futuros y progresos de carga ficticios. En una estación espacial: «Una fila de balizas pasa ante el ventanal». «A la entrada de la bodega, el cuadrante de anoche sigue sujeto al tablón». La interfaz muestra el progreso real.

Al diseñar el elenco, PresetAgent especifica primero a quién pertenece cada estado, quién lo modifica, quién puede verlo y cómo se sincroniza.

- **Estado del Room.** Registra hechos compartidos, fases de misión y sucesos públicos. El estado `room` del complemento del escenario es la fuente autorizada; los personajes con permiso lo confirman y modifican con las herramientas del complemento. Defina los valores iniciales de los Room nuevos y las condiciones para avanzar en la escena.
- **Estado y mensajes del Chat.** Recogen acuerdos de ese Chat, pistas locales y comunicaciones entre miembros. Use el estado `chat` del complemento para datos de lectura estructurada. Los personajes envían mensajes a sus Chat con `chat_send` y EnvAgent dirige los suyos con `notify_chat`. Distinga canales homónimos mediante un identificador estable de Chat.
- **Información privada de los personajes.** Guárdela en la sesión del personaje, en sus mensajes privados o en un estado de complemento limitado expresamente a ese personaje. Un secreto de un Chat permanece en su ámbito. El ámbito Preset sirve para reglas y plantillas iniciales comunes a varios Room.
- **Sincronización.** El complemento valida y confirma la nueva revisión y luego publica un mensaje de Chat con el origen para los personajes que deben conocerlo. Los destinatarios pueden leer el estado estructurado o suscribirse mediante la Skill del complemento y contrastar los hechos importantes con la revisión actual antes de actuar. Asigne identificadores estables a eventos que puedan reintentarse. Detecte escrituras simultáneas mediante la revisión y, si hay conflicto, vuelva a leer antes de decidir.

Para implementar estado compartido, facilite al PluginAgent del escenario los campos, ámbitos, permisos de lectura y escritura, eventos y casos de prueba. Use al menos dos Chat en un Room para comprobar que los miembros comunes mantienen el estado, que quienes no pertenecen al Chat no reciben información local y que un evento repetido solo se confirma una vez. Compruebe después la recuperación al reabrir el Room y el aislamiento entre distintos Room. Véase la [guía de integración de complementos](../plugins/automation.md).
