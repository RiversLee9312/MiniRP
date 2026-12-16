<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · [English](../../en/plugins/harness.md) · [日本語](../../ja/plugins/harness.md) · [한국어](../../ko/plugins/harness.md) · **Español** · [Français](../../fr/plugins/harness.md) · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

`api.Harness.selfUUID` identifica al mismo sujeto entre ejecuciones y `callerUUID` al llamante directo. `execution` y `callerExecution` identifican sus respectivas ejecuciones. Las llamadas anidadas no heredan permisos. `getCaller()` describe al llamante directo. `getExecution(id)` solo acepta el ID de la ejecución actual o de la del llamante directo. Por defecto consulta la actual.

## Sessions

La entrada en la cola solo confirma la recepción. Antes de ejecutar la solicitud, el sistema comprueba el acceso a los preajustes de origen y destino. Revocar cualquiera de los permisos invalida la solicitud. Cuando se restablezca el acceso, envía una nueva solicitud.

Los plugins solo ven métodos autorizados en `api.Sessions`. El sistema comprueba los permisos en cada llamada. Usa `api.Storage.getLibrary("sessions", scope)` para leer vistas autorizadas.

Todas las funciones devuelven una Promise. Los identificadores de destino opcionales se toman por defecto de `environment`; se rechaza la llamada si falta el contexto necesario. Las lecturas usan `offset` (desde 0) y `limit` (30 por defecto, de 1 a 100). Los mensajes tienen la forma `{role,agent,text}`. Solo se devuelven mensajes de usuario, asistente y sistema, con un máximo de 8192 unidades UTF-16 de texto por mensaje.

Preset, Room y Chat usan UUID estándar en minúsculas, por ejemplo `7844467a-14ae-48eb-8ef7-9c34d21b484d`. En una conversación ordinaria, Room y Chat comparten UUID. En un elenco, el Room y cada Chat tienen UUID independientes. Obtenga los identificadores reales de Environment o de las API de listado. La función `workspaceId(value)` del SDK valida los valores guardados o recibidos de fuentes externas. Las API rechazan los antiguos identificadores cortos; los nombres legibles sirven para mostrar y seleccionar elementos.

| API | Permiso | Parámetros y resultado |
| --- | --- | --- |
| `api.Sessions.waitForCommand` | `harness.write` | `{request}` → `{request,status}`, con `completed`, `failed` o `cancelled`. Solo la instalación actual del complemento y el preajuste de origen pueden leer el recibo. Espera desde una invocación independiente del plugin, fuera del comando del espacio de trabajo y de sus callbacks de herramienta. Cancelar la espera no cancela el comando. |
| `api.Sessions.getSessionInfo()` | `harness.read` | Si el callback está vinculado a una sesión de modelo, devuelve `{model,provider,contextWindow,usedTokens,remainingTokens}`. Si no hay sesión con contexto calculado, devuelve `null`. |
| `api.Sessions.createChat` | `harness.write` | `{preset?}` → crea y selecciona un chat en un escenario ordinario. |
| `api.Sessions.createRoom` | `harness.write` | `{preset?}` → crea un Room en un escenario de elenco e inicializa los personajes y Chat según el escenario. EnvAgent puede crear, modificar y archivar los grupos del Room. |
| `api.Sessions.createPreset` | `harness.write` | `{name?}` → crea un borrador de escenario. Si se omite el nombre, se usa el predeterminado. PresetAgent completa la configuración al abrirlo. |
| `api.Sessions.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → envía un mensaje y solicita una respuesta al modelo. Agentes posibles: `chat`, `env` o `preset`. EnvAgent decide si procede avanzar según la solicitud y las reglas. Los complementos antiguos pueden seguir usando `stage:true` para sugerir un avance. Al enviar a `chat` en un elenco, indique el Room o reutilice el del evento. Los adjuntos deben estar autorizados para la llamada actual. |
| `api.Sessions.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`. Pone un mensaje en la bandeja del agente de la sala activa. En un elenco lo reciben los personajes activos y presentes en el Chat elegido. Si el modelo está generando, se interrumpe el flujo. Las herramientas iniciadas pueden terminar. PresetAgent debe estar generando. |
| `api.Sessions.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → inserta un mensaje del sistema durante la generación ordinaria y devuelve `{accepted:true}`. Si el agente está inactivo, lo pone en cola para escribirlo en el historial. Para enviar a `chat` en un elenco, use `participant` para un personaje o `room` para la sala. |
| `api.Sessions.generateTitle` | `harness.write` | `{chat?}` → Solicita un título para la conversación activa. En chats normales, TitleAgent solo lee la sesión de ChatAgent y elige el primer modelo disponible entre Título, Chat y Mundo, en ese orden. En elencos, EnvAgent actualiza el título del Room con el campo `title` de la Library `world`. |
| `api.Sessions.branchChat` | `harness.write` | `{chat?,block}` → crea una rama a partir del identificador de un mensaje de usuario con punto de control y vuelve a ejecutar ese mensaje. |
| `api.Sessions.createTemporarySession` | `harness.write` | `{}` → `{id}`. Crea en memoria una sesión con el modelo actual del Chat, sin añadirla a la lista. Máximo de 16 por anfitrión. |
| `api.Sessions.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`. Se ejecuta en la sesión temporal del complemento y conserva los intercambios anteriores de esa sesión. |
| `api.Sessions.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`. Libera la sesión; el identificador deja de ser utilizable. |
| `api.Sessions.generate` | `model` | `{text,system?}` → `{text}`. Generación independiente con el modelo de Chat, hasta 384 tokens de salida, sin sesión ni herramientas. |

Las escrituras suelen devolver `{queued:true,request}`, que confirma la puesta en cola en el espacio de trabajo. Compruebe la ejecución mediante el evento correspondiente del anfitrión o una lectura posterior. Un mensaje ordinario admite hasta 64 000 caracteres. Enviar un mensaje con rol de sistema inicia generación; insertar un mensaje del sistema en reposo solo lo añade al historial.

<a id="topic-3"></a>

### Hacer avanzar una sala de elenco

En un evento narrativo del Room, use `api.Sessions.send` para dar instrucciones a EnvAgent. Este puede consultar grupos y miembros, crear grupos, sustituir miembros o archivar grupos que salen de la trama. El complemento describe lo ocurrido y los grupos a ajustar. Compruebe el resultado con `api.Storage.getLibrary("sessions", {view: "chats"})`. Los grupos archivados se conservan en la partida del Room; la lista activa y las lecturas ordinarias solo usan grupos vigentes.

```js
async function closeStation(event, api) {
  return api.Sessions.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

Para suspender o reincorporar a un personaje, el complemento guía a EnvAgent mediante el mismo `api.Sessions.send`. La Skill `EnsembleManagement` ofrece `api.EnsembleManagement.disableChatAgent({ participant })` y `api.EnsembleManagement.enableChatAgent({ participant, message? })`. Las herramientas devuelven de forma asíncrona `accepted`, `requested` y el `lifecycle` actual. Desactivar requiere `enabled` y activar requiere `disabled`. Las solicitudes repetidas, durante una transición o en estados inválidos devuelven un error de herramienta inmediato. Consulte con `directory.agents` en la Library `chats` el `lifecycle` del personaje (`enabled`, `stopping`, `disabled` o `starting`). El estado se guarda con el Room. El complemento determina las condiciones narrativas, el momento y la interacción.

- Al solicitar la desactivación, el anfitrión deja de aceptar tareas de respuesta y reúne los mensajes en curso y pendientes en una notificación del sistema. Si hay un turno activo, la entrega mediante steer. El personaje decide si atender o descartar los mensajes. La desactivación se hace efectiva tras confirmar con la Skill temporal `ChatAgentLifecycle` y su herramienta `confirmChatAgentStopped`. Las conversaciones públicas y privadas mantienen sus límites de visibilidad.
- Al solicitar la activación, el personaje confirma mediante `confirmChatAgentEnabled` de la misma Skill. Se cierra el turno y se retira la Skill temporal. El anfitrión registra la notificación de activación en la sesión con el `message` opcional de EnvAgent y acepta mensajes nuevos con una cola de respuestas vacía. Se conservan las pertenencias a grupos, los mensajes privados y el historial.

`getSessionInfo()` no admite destino. Devuelve una instantánea de la sesión que provocó el callback, por ejemplo el Hook de una llamada de herramienta o de un turno de modelo. `model` es el identificador del modelo y `provider` el del proveedor configurado en el anfitrión. `contextWindow` es la ventana completa; `usedTokens` usa la estimación de compresión de contexto y se calibra con el consumo de entrada comunicado por el proveedor. `remainingTokens` es la ventana menos el uso actual, con mínimo de 0, sin descontar la reserva de salida.

Cada Room guarda su fecha. Antes de avanzar la de un evento, lea la fecha actual y envíe la actualización. Confirme el cambio en `world.changed` mediante `calendar` y `request`.

Abra una página filtrada con `api.Storage.getLibrary("sessions", {view, ...target, offset, limit})` y el almacén `records` con `api.Library.openDB`. Las vistas son `presets`, `rooms`, `chats`, `room`, `chat`, `worldDate` y `session`: use `getAll()` para listas y `get("value")` para un elemento. Cada página contiene hasta 100 elementos. Solo se pueden modificar `name` y la fecha `date`; el anfitrión encola el cambio y lo comprueba antes de ejecutarlo. Rechaza páginas obsoletas. Con solo permiso de escritura, indique `writeOnly: true` para escribir sin leer el valor anterior. Cierre la base y el Asset.

```js
async function finishScene({ nextDate }, api) {
  const url = await api.Storage.getLibrary("sessions", { view: "worldDate" });
  try {
    const db = await api.Library.openDB(url);
    try {
      const tx = db.transaction("records", "readwrite");
      const store = tx.objectStore("records");
      const clock = await store.get("value");
      if (clock.mode === "plugin" && clock.date !== nextDate) {
        clock.date = nextDate;
        await store.put(clock, "value");
      }
      await tx.done;
    } finally { await db.close(); }
  } finally { await api.ContainerFS.close(url); }
}
```
