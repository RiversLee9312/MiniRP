<a id="topic-1"></a>

# Base de datos y estado estructurado

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · **Español** · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Library

```ts
const volume = await api.Storage.getContainer("plugin")
const file = await api.ContainerFS.getFile(volume, "settings.library")
const asset = await api.ContainerFS.open(file, ["read"])
try {
    const db = await api.Library.openDB(asset)
    try {
        const tx = db.transaction("settings", "readonly")
        const flag = await tx.store.get("flag")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(asset) }
```

Tras actualizar con la misma identidad de paquete y el mismo certificado de firma, `api.Storage.getContainer("plugin", scope)` migra los datos de la API `db` anterior en el primer acceso. Abre `data.library` mediante `api.ContainerFS`. El almacén `entries` conserva las claves originales y cada registro contiene `content`, `revision` y `updatedAt`. Puedes editar la biblioteca. El anfitrión verifica la migración y conserva la base de datos anterior para recuperarla si es necesario.

<a id="topic-3"></a>

## Estado estructurado y tarjetas

`api.environment` puede indicar `session`, `chat`, `room`, `preset`, `agent` y, en un elenco, `participant`. Si falta el objeto correspondiente, el campo puede faltar o valer `null`. La API de base de datos y el estado estructurado admiten `session`, `room`, `chat` y `preset`. En una conversación ordinaria, `room` y `chat` identifican el mismo ámbito. En un elenco, el ámbito Room abarca todos sus Chat y el anfitrión aísla cada ámbito Chat por Room y luego por Chat.

| API | Parámetros y resultado |
| --- | --- |
| `db.transaction("state", "readonly").store.get(key)` | `{key,value,revision}` |
| `const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | Tras guardar el valor, envía `{name:"state.changed",key,scope,value,previous,revision}` al Hook del paquete. Un valor idéntico conserva la revisión. |
| `skills[].stateEntries` | Lee el estado en la Library de solo lectura del Skill autorizado. Usa las acciones del plugin para modificarlo. `api.Skills.inspect(skillUrl)` → `stateLibrary` → `state` → `db_key` → `api.Hooks.watch({key})`. |
| `skills[].cards` | Autoriza a los roles indicados a referenciar tarjetas declaradas del paquete. El estado vinculado se lee en el ámbito actual. |

Una entrada que declara `onChange` reserva un lugar para la notificación antes de escribir en SQLite. Si la cola está llena, `tx.done` devuelve un error y se conservan el valor y la revisión. El llamante puede reintentar después con la revisión actual.

```js
const container = await api.Storage.getContainer("plugin", "room")
const file = await api.ContainerFS.getFile(container, "state.library")
const url = await api.ContainerFS.open(file, ["read", "write"])
try {
    const db = await api.Library.openDB(url)
    try {
        const tx = db.transaction("state", "readwrite")
        const {revision} = await tx.store.get("station")
        await tx.store.put({revision, value: {line: "Ready"}}, "station")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(url) }
```

Para los campos completos, ejemplos de programas, suscripciones y deduplicación de eventos, véase la [guía de integración de complementos](automation.md).

<a id="topic-4"></a>

### Localización de tarjetas

Declare en `cards[].labels` los textos traducibles. Cada tarjeta admite de 1 a 48 claves. Cada clave empieza por una letra inglesa y admite hasta 48 letras inglesas, números o guiones bajos. Cada texto se limita a 240 caracteres.

```json
{
  "cards": [{
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
  }],
  "i18n": {
    "locales": {
      "zh-Hans": {
        "/cards/0/title": "值班状态",
        "/cards/0/labels/current": "最新上报"
      },
      "zh-Hant": {
        "/cards/0/title": "值班狀態",
        "/cards/0/labels/current": "最新回報"
      }
    }
  }
}
```

Una tarjeta que declara `labels` recibe automáticamente `$labels`, `$title` y `$locale`. Evite estas tres claves en el estado vinculado. Al abrir o cambiar el idioma, el anfitrión resuelve de nuevo los textos según las [reglas de localización del manifiesto](runtime.md#topic-6), conservando el estado guardado y el mismo programa firmado. Entradas de usuario, informes y demás campos de datos mantienen el texto original. Las [tarjetas de traza](skills-settings.md#topic-3) también pueden usar esta declaración.

Para generar contenido dependiente del idioma en un manejador, use `defineI18n` del SDK. Por ejemplo, una herramienta puede añadir una traducción al resultado y la tarjeta consultarla mediante `$data`. Calcule el texto según el idioma de cada callback. Coloque en `cards[].labels` las etiquetas independientes que deban actualizarse de inmediato al cambiar el idioma de la interfaz.
