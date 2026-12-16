<a id="topic-1"></a>

# Conectar agentes, eventos e interfaces con un complemento

<!-- doc-languages -->
[简体中文](../../../plugins/automation.md) · [繁體中文](../../zh-TW/plugins/automation.md) · [English](../../en/plugins/automation.md) · [日本語](../../ja/plugins/automation.md) · [한국어](../../ko/plugins/automation.md) · **Español** · [Français](../../fr/plugins/automation.md) · [Deutsch](../../de/plugins/automation.md)
<!-- /doc-languages -->

Si el jugador dice «Puede que cierren la compuerta del puente», ChatAgent puede seguir interpretando al personaje presente. También puede avisar del riesgo mediante una habilidad, dejar que EnvAgent determine si el mundo cambia y mostrar el resultado en una tarjeta de estado. La conversación es el punto de entrada; reglas, estado e interfaz tienen funciones diferenciadas.

<a id="topic-2"></a>

## Ejemplo de principio a fin

Parta del [ejemplo de estado de la terminal](../../../../examples/room-status/plugin/). Mantiene un estado de guardia dentro de la sala e ilustra el siguiente proceso.

1. ChatAgent o EnvAgent activa `minirp://skills/example.minichat.roomstatus/status` para leer el estado autorizado, mostrar tarjetas y registrar cambios con `report`.
2. El agente llama a `report` con una breve descripción del estado nuevo. El manejador JavaScript lee la revisión actual, valida la entrada y llama a `db.transaction`.
3. Tras guardar, el anfitrión programa `state.changed`. El manejador compara el valor anterior y el actual del evento y pide a EnvAgent mediante `api.Sessions.send` que decida si procede avanzar el mundo. La API acusa recibo de la puesta en cola.
4. EnvAgent determina el cambio según las reglas del mundo. En una conversación ordinaria, active `minirp://skills/example.minichat.roomstatus/notifications` del complemento y llame a `notifyStatus`; el complemento envía a ChatAgent un mensaje del sistema mediante `api.Sessions.insertSystemMessage`. Para un elenco, use `api.Communications.chatSend` de `Communications` para avisar a un chat y `api.Communications.sendMessage` de `Communications` para escribir a un Agent del mismo Room. El ejemplo usa el ámbito Room, así que varios Chat del mismo Room leen el mismo estado de la terminal.
5. El agente llama a `api.OpenUI.show({skill: "minirp://skills/example.minichat.roomstatus/status", id: "station"})` y Android muestra una tarjeta OpenUI. Cuando cambia el estado subyacente, se actualiza la tarjeta abierta. Al reabrir una conversación antigua, la tarjeta también lee el estado actual del complemento.

Expanda la traza de `report` para ver el aviso y el valor realmente guardado. Se muestran en dos tarjetas de solo lectura y se pueden copiar los argumentos y el resultado originales. Las tarjetas reciben los datos de esa llamada; véase la [presentación de trazas de herramientas](skills-settings.md#topic-3).

Empaquete el código del ejemplo, firme el paquete y actívelo en el escenario. Para delegar el trabajo, pida a PresetAgent que encargue a PluginAgent leer esta guía, crear el proyecto, depurarlo y desplegarlo según sus indicaciones. Para empaquetar manualmente, véase la [guía de desarrollo](packaging.md).

El ejemplo usa `manifest.library` y su `i18n` para ofrecer en chino simplificado ajustes, títulos de tarjetas y textos de habilidades. Los errores de entrada de estado se generan en ejecución según el `api.environment.locale` del callback. Véase la [localización del manifiesto y en ejecución](runtime.md#topic-6).

<a id="topic-3"></a>

## Declarar estados y tarjetas

En `manifest.library`, la lista de nivel superior `stateEntries` declara para cada entrada `key`, `scope`, `description`, `initial` y opcionalmente `onChange`. `initial` es un objeto JSON; el valor inicial se lee con revisión 0. La descripción indica al agente qué representa el estado y cuándo consultarlo. Valide los cambios en el manejador de negocio.

Cada entrada de `cards` declara `id`, `title`, `program` y opcionalmente `state` y `labels`. El campo `state` contiene la cadena `key` de la entrada de estado. El programa OpenUI Lang usa `$line` para referenciar el campo `line` del valor de la entrada. El ejemplo usa la [localización de tarjetas](state.md#topic-4) para proporcionar `$title` y `$labels.current`.

```json
{
  "stateEntries": [
    {"key":"station","scope":"room","description":"最新值班状态","initial":{"line":"尚无变化。"}}
  ],
  "cards": [
    {"id":"station","title":"值班状态","state":"station","program":"root = Col([Title(\"值班状态\", \"md\"), Text($line)])\n$line = \"尚无变化。\""}
  ]
}
```

Use los componentes admitidos por el renderizador. Los formularios y botones pueden devolver la elección al agente con la acción de continuar la conversación de OpenUI; el agente invoca entonces las herramientas del complemento. El renderizador gestiona el estado temporal del formulario; el complemento confirma y persiste el estado duradero.

`skills[].stateEntries` y `skills[].cards` limitan los datos y tarjetas disponibles. Tras activar la Skill, usa `api.Skills.inspect` en Code Mode para obtener `stateLibrary` de solo lectura y `cards`. Cada registro de `state` incluye `value`, `revision`, `scope`, `description` y la clave de notificación `db_key`. Modifica el estado mediante los métodos exportados por `skills[].service`.

```ts
const info = await api.Skills.inspect("minirp://skills/example.minichat.roomstatus/status")
const db = await api.Library.openDB(info.stateLibrary)
try {
  const tx = db.transaction("state")
  const station = await tx.objectStore("state").get("station")
  await tx.done
  if (info.cards?.includes("station")) await api.OpenUI.show({skill: info.name, id: "station"})
  return station.value
} finally {
  await db.close()
}
```

<a id="topic-4"></a>

## Depurar tarjetas en el borrador

Tras activar `plugin-dev`, PluginAgent puede realizar por sí solo en Android el ciclo siguiente.

1. Abre la Library de solo lectura de `(await api.Skills.inspect("OpenUI")).catalog`. Lee `root` en el almacén `catalog`, comprueba `available` y busca en `text` las firmas de los componentes del motor de renderizado de Android.
2. Escriba la tarjeta en el `manifest.library` del borrador y previsualice la declaración con `api.OpenUI.preview({id})`. La vista previa firma y carga el borrador y devuelve diagnósticos OpenUI, texto, dimensiones, desbordamiento horizontal y controles. Indique `width` y `dark` para comprobar distintas disposiciones y los temas claro y oscuro.
3. Añada `handler` y `event` para ejecutar primero la Action del borrador y rellenar el estado vinculado con datos de prueba. Una conversación ordinaria usa el mismo identificador virtual para Chat y Room; `ensemble: true` usa identificadores diferentes. Cada vista previa parte de un almacenamiento temporal independiente.
4. Tome las etiquetas de los controles de la vista previa y reproduzca hasta seis pasos con `steps`. Sin `value`, se pulsa el control; para entradas nativas que admiten asignación directa, pase `value`. Compruebe los resultados, el contenido y el estado tras cada paso. El envío de un formulario o la apertura de un enlace se registra con sus argumentos para revisar la carga real.
5. Los modelos que admiten imágenes pueden pasar `screenshot: true`. Tras la interacción, el anfitrión captura la tarjeta y adjunta el PNG a la siguiente solicitud al modelo. En tarjetas largas captura la primera pantalla y el resultado incluye `cropped`.
6. Obtenga la Asset URL del código con `plugin-dev`, corríjalo con `assets` y repita las mismas vistas previas. Si el encargo incluye despliegue, envíe una prueba de Action que pueda ejecutarse por sí sola junto a `pluginPublish`. En una conversación del escenario de destino, muestre la tarjeta con la Skill correspondiente y observe una interacción real. Véase [verificar el complemento desplegado](packaging.md#topic-6) para los roles y puntos de entrada.

La vista previa reutiliza la WebView Android y los componentes OpenUI del chat. Devuelve resultados estructurados sin conexión; las imágenes remotas y los mapas base requieren red durante el uso real. La WebUI de escritorio abre la vista previa interactiva en el navegador.

<a id="topic-5"></a>

## Leer, actualizar y suscribirse

- `await api.Storage.getContainer("plugin", scope)` → `state.library` → `db.transaction("state", "readonly").store.get(key)` → `{key,value,revision}`
- [`const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done`](state.md)
- El `onChange` opcional usa una Hook URL del paquete. El evento contiene `name:"state.changed"`, `key`, `scope`, `revision`, `value` y `previous`. Se emite después de persistir el cambio. Mantenga la idempotencia y deduplique los efectos externos mediante revisiones procesadas o identificadores de negocio.
- Lee el estado en la Library de solo lectura del Skill autorizado. Usa las acciones del plugin para modificarlo. Suscríbete a las revisiones. Los cambios llegan antes de la siguiente solicitud al modelo y pueden agruparse en la última revisión. `api.Hooks.watch({key:state.db_key})` / `api.Hooks.unwatch({key:state.db_key})`. `api.Hooks.watch(assetUrl)` / `api.Hooks.unwatch(assetUrl)`.
- El agente solicita la escritura mediante las herramientas de negocio del complemento. Este comprueba las condiciones y guarda en su propio almacenamiento. La proyección en la base de sesión sirve para lectura y suscripción; el estado del complemento es la fuente autorizada.

<a id="topic-6"></a>

## Elegir el ámbito

| Ámbito | Datos adecuados | Ejemplo |
| --- | --- | --- |
| `session` | Estado de trabajo privado de un agente. | Una pista de investigación de un personaje. |
| `room` | Datos compartidos entre todos los Chat de un Room de elenco. En una conversación ordinaria equivale a Chat. | Estado de la compuerta de una sala. |
| `chat` | Datos exclusivos de una conversación. | Registro de investigación exclusivo del Chat del puente de mando. |
| `preset` | Configuración o documentación compartida en un escenario. | Lista de mapas disponibles. |

En un elenco, `api.environment.room` identifica el Room, `chat` el Chat actual dentro de ese Room y `participant` el personaje actual. La lista de salas puede tener `room` sin `chat`. Los personajes hablan en sus Chat con `api.Communications.chatSend` y EnvAgent gestiona los miembros con la Library `chats`.

Un personaje conserva una sola sesión dentro del Room; el Chat actual cambia con la interacción. Identifique eventos y ámbitos mediante los identificadores de Room, Chat y personaje. El complemento escribe los hechos estructurados compartidos por revisión. Guarde primero el estado y avise después a los Chat autorizados. Los datos locales pertenecen al ámbito Chat. La Skill proyecta los campos accesibles al personaje; `api.Hooks.watch({key})` permite recibir cambios de revisión antes de la siguiente solicitud al modelo. Véase [diseño de personajes y estado](../presets/modes.md#topic-3).

<a id="topic-7"></a>

## Diseñar una integración mantenible

Nombre los eventos por su significado, por ejemplo «relevo confirmado» o «pista verificada». Haga que la herramienta que los activa compruebe entradas y permisos. Mantenga en la capa del entorno las reglas que solo conoce EnvAgent. Comunique al personaje las consecuencias que debe conocer y su procedencia. Use `api.Hooks.source<T>(service).ready.emit(value)` y Assets firmados para intercambiar eventos y contenido entre complementos. Vincule los botones a operaciones existentes para que elección, presentación y llamadas de agentes compartan reglas.

Pruebe al menos una actualización ordinaria, una entrada repetida, escrituras simultáneas, ausencia de contexto de sala, claves homónimas en dos Chat de un Room, retirada del ámbito del complemento y reapertura de un chat antiguo. Compruebe el estado real y el resultado visible; una confirmación de puesta en cola no prueba la ejecución. Para un elenco, pruebe dos Chat de un mismo Room y al menos un personaje que solo pertenezca a uno.

Los personajes del elenco y sus SearchAgent opcionales se preparan en paralelo. Mientras el Room esté abierto, procesan los mensajes de sus escenas y pueden activar herramientas aunque el usuario cambie o cierre la vista de escena. Declare en el manifiesto el estado compartido necesario para la preparación y la apertura, o inicialícelo de forma idempotente en la primera herramienta que lo use. `room.loaded` se entrega de forma asíncrona tras la apertura y sirve para operaciones que solo deben empezar entonces. Resuelva la concurrencia mediante revisiones; los eventos de inicio y fin de los personajes pueden llegar en distinto orden.
