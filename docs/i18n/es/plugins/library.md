# Libraries y archivos de contenedor

`api.Storage.listLibraries()` enumera bibliotecas disponibles y consultas parametrizadas. Pasa el `kind` y el `scope` correspondientes a `getLibrary` para obtener su AssetURL. Si el proveedor permite observar cambios, `Library.watch(url)` los emite después de confirmar. Vuelve a leer con `read`. Un Flow restaurable puede llegar a la bandeja con `Communications.subscribeFlow({flow})`.

Usa `await using` para cerrar un ámbito de Library. Llama a `api.Library.read(url)` para leer o a `api.Library.transform(url)` para editar. Al salir del ámbito, `await using` llama automáticamente a `finish()` y confirma las modificaciones correctas. Una operación fallida de Library revierte la transacción. Obtén la URL con `api.Storage.getLibrary(kind, scope)` o desde una referencia de documentación. El host vuelve a comprobar el acceso al usarla.

En el manual, el registro `root` del almacén `index` enumera `key`, `title`, `sections` y `assetUrl: AssetURL` de cada tema. El almacén `topics` usa claves de texto para los temas y contiene `text` y `assetUrl: AssetURL`.

El catálogo público de conocimiento de `getLibrary("catalog")` usa objetos AssetURL como claves del almacén `entries`. Cada registro contiene `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` y `writable`. Pasa directamente el objeto `assetUrl` de la entrada para leer, buscar o editar contenido autorizado. El campo `library` identifica el Asset de índice de la Library que contiene la entrada.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        await using edit = await api.Library.transform(asset)
        if (edit.version === 0) {
            const schema = await edit.upgrade(1)
            await schema.createStore("notes", { keyPath: "id" })
            await schema.createIndex("notes", "title", "title", { unique: true })
        }
        const notes = edit.store("notes")
        await notes.put({ id: "today", title: "Night sky", body: "The first star" })
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- Un `ContainerURL` identifica un contenedor de almacenamiento. Un `PathURL` identifica un archivo o directorio. Ambos pertenecen al propietario original. El nombre del paquete y el certificado de firma identifican al plugin.
- PresetAgent abre un borrador existente con `PluginDev.projectOpen({id})` o crea uno con `projectCreate({name})`. `api.Storage.getContainer("pluginDraft")` devuelve el contenedor del proyecto actual. Abre `manifest.library` con ContainerFS y consulta la clave `root` del almacén `manifest`.
- `getDirectory(container, "")` devuelve el PathURL raíz; `stat(path)` consulta archivos o directorios. `rename(path, newName)` cambia el nombre en el mismo directorio y sigue las reglas de bloqueo y conflicto de `move`. No se puede renombrar la raíz ni los archivos administrados.
- `api.ContainerFS.open` abre en modo de lectura de forma predeterminada. Mientras haya un acceso de escritura abierto, el mismo archivo no puede abrirse mediante otro acceso de lectura o escritura. Al terminar la llamada, el anfitrión libera los accesos restantes y aborta las transacciones pendientes.
- `api.Assets.openRead` proporciona un flujo de bytes legible y `api.Assets.openWrite` un flujo de escritura. El cierre confirma la sustitución atómica. Evita escribir directamente en el archivo mientras la base de datos esté abierta.
- Para compartir un recurso con otro plugin, usa la URL que devuelve `api.Assets.grant(asset, packageName, ["read"])`. La concesión solo es válida en el preajuste en que se emitió. En cada acceso se verifica la identidad de firma, el estado de activación y el ámbito de preajuste del propietario original, los intermediarios y el destinatario. Para volver a delegar el acceso, necesitas `ownership` y cada permiso que concedas. Revocar una concesión también revoca las derivadas. Cierra el acceso de escritura antes de avisar al destinatario.
- `store.iterate(range, direction)` devuelve un iterador asíncrono. Los índices admiten `unique` y `multiEntry`. FTS5 indexa automáticamente los campos de cadena. Las consultas de menos de tres caracteres usan coincidencia de texto corto. Declara `dimensions` explícitamente para un índice vectorial y usa `index.nearest(vector, limit)` para la búsqueda exacta por coseno.
- `db.getAllKeys(store, range?, count?)`, `store.getAllKeys(range?, count?)` e `index.getAllKeys(range?, count?)` devuelven solo las claves primarias, no devuelven valores de registros y no relajan los permisos. Usan el mismo rango, orden y límite `count` que `getAll`; los escaneos normales de rangos de claves proyectan solo las claves, mientras que el filtrado de autorización sigue en el anfitrión.
- `LibraryKey` admite cadenas, números, objetos estándar `TypedURL<URLType>` y claves compuestas en arrays, como `["entry", assetUrl]`. La lectura, escritura, los límites del rango (`only`, `lower`, `upper`) y los cursores usan los mismos tipos de clave. Pasa las claves URL como objetos y reutiliza `key` y `primaryKey` del cursor en consultas posteriores. Cada Library puede restringir los tipos de clave.
- Para borrar filas en una sola transacción de lectura y escritura, usa `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. El cursor de índice continúa desde el par de claves de índice y primaria. Al borrar la fila actual no se omite la siguiente. Si cambias la clave de índice y la fila pasa a una posición aún no recorrida, puede volver a aparecer.

## Edición de escenarios y plantillas (PresetEditing)

`PresetEditing` obtiene el contenedor del escenario actual con `api.Storage.getContainer("preset")`. El contenedor solo enumera `preset.library`, `templates/<role>.library` y `catalog.library`. Todas son Libraries SQLite reales gestionadas por el anfitrión: la propiedad, los nombres y el cambio de nombre quedan en manos del anfitrión, y los bytes originales no se exponen mediante Assets ni LibraryFile; se leen y editan con el estándar `api.Library.transform(url)` o `api.Library.read(url)` y se cierran los manejadores tras cada edición. El almacén `preset` de `preset.library` y el almacén `template` de `templates/<role>.library` guardan la versión de trabajo editable bajo la clave `"root"`; un almacén `runnable` privado del anfitrión guarda la última versión ejecutable validada. El rol de edición no ve ni puede modificar `runnable`. `catalog.library` tiene un único almacén `catalog` de solo lectura (clave `"root"`) cuyo contenido `templates` y `backgrounds` genera el anfitrión a partir de las plantillas disponibles y los fondos instalados.

Llama a `api.Library.transform(url)` sobre `preset.library` o un archivo de plantilla, lee el registro con `db.get(store, "root")`, modifícalo, escríbelo con `db.put(store, record, "root")` y llama a `finish()`. La confirmación escribe directamente en la versión de trabajo real, sin la antigua proyección ni reemplazo del archivo completo; un cambio válido según el esquema pero aún no ejecutable también permanece en la versión de trabajo. `db.diagnostic` (o `diagnostic` en el resultado de la confirmación) informa `Unpublished working version:` o `Unpublished template working version:`, y el anfitrión sigue ejecutando la última versión válida. Conserva el registro raíz y los campos ajenos; corrige siguiendo el diagnóstico y vuelve a escribir el mismo registro. Al repararlo se publica automáticamente en `runnable` y en la configuración del anfitrión y surte efecto en el siguiente turno. Los errores de esquema, permisos o creación/actualización de la Library rechazan y revierten toda la escritura. Mientras el escenario tenga un diagnóstico sin resolver, editar una plantilla devuelve un diagnóstico que exige reparar primero el escenario; tras repararlo, las versiones de trabajo de plantilla en espera se reconcilian y publican.

Las Libraries de escenario y plantilla aplican permisos combinados fijados por el anfitrión: el acceso del manejador de archivo, las reglas de lectura/escritura de almacenes de `LibraryPolicy`, las reglas de campos y el esquema del registro se comprueban juntos. El almacén `preset` permite editar los campos declarados del escenario, pero el rol de edición no puede cambiar campos de identidad o del anfitrión como `id` o `agentTemplateAssets`. El almacén `template` solo permite editar `name` e `instructions`; el anfitrión gestiona `role`, `url` y los campos de identidad. La primera edición crea una copia de plantilla propiedad del escenario y actualiza `agentTemplates[role]`. Quien llama no puede elegir rol, crear o borrar almacenes, borrar o vaciar el registro `root` ni leer o escribir `runnable`. `catalog` es de solo lectura para el rol de edición y rechaza escrituras; el archivo de catálogo también sigue gestionado por el anfitrión en sus bytes originales: si se daña, conserva `.before-catalog-repair` y lo reconstruye con los recursos disponibles.

Al leer por primera vez un escenario `.json` antiguo se crea `preset.library` y el JSON original queda intacto. Una Library de escenario o plantilla antigua sin `runnable` se migra al abrirse por primera vez a la estructura de dos almacenes y conserva los bytes originales como `preset.library.before-preset-editing` o `templates/<role>.library.before-template-editing`. Las ediciones temporales de sesiones antiguas pasan a la versión de trabajo y los registros de etapa originales se archivan. Al migrar `agentTemplateAssets` integrados a `templates/<role>.library`, una Library de escenario existente conserva `preset.library.before-template-assets`; un archivo de plantilla existente tiene prioridad y nunca se sobrescribe. La migración de estructura, reparación por daños y reasignación de plantillas conservan copias originales como `templates/<role>.library.before-template-editing`, `.before-template-repair` o `.before-template-reassignment`; la reparación de un escenario conserva `preset.library.before-repair`. Las copias existentes no se sobrescriben, los archivos dañados se aíslan y los demás escenarios siguen siendo utilizables.

Las plantillas integradas siguen disponibles mediante la API pública de plantillas: cada rol tiene una Library de plantilla pública `application/vnd.sqlite3` en `minirp://assets/minirp.base/agent-<role>` (por ejemplo `agent-temporary` para `subagentSpawn`), con los mismos campos `url`, `role`, `name` e `instructions` en `template/root`. El `agentTemplates` del manifiesto de un plugin también puede enumerar las Libraries de plantilla públicas del paquete para el mismo punto de resolución.

## Suscribirse a cambios confirmados

Los cambios en `memory` y en `history` de la sesión actual, cuando están autorizados, se guardan en la misma transacción que sus avisos en la bandeja de entrada. La suscripción puede despertar al agente y sigue entregando avisos al reabrir la misma sesión.

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Los avisos de la bandeja de entrada y las suscripciones de `api.Communications.inboxStatus()` describen un origen Library como `{type:"library", url:AssetURL}`. Si `source.type === "library"`, pasa `source.url` directamente a `api.Library.read`. La lista de suscripciones pertenece a la bandeja de entrada, no a tareas de Outbox; el script lee la carga completa de la suscripción mediante `Library.read` o el Flow de `Library.watch`.

Los avisos Flow en la bandeja de entrada solo llevan información de ubicación, como el ID de notificación, el origen, la revisión o el estado. Tras recibir uno, lee el valor original con `await api.Storage.getLibrary("flows")` y `api.Library.read`: el almacén `values` guarda el valor original completo con el ID de notificación como clave, y `notifications` guarda `{id,source,mode,revision,status,value}`. La lectura vuelve a comprobar los permisos actuales; no se puede leer tras una revocación, un cambio de identidad de firma o un corte de rama.

Cuando una suscripción Shared de `Library.watch(url)` de Room o Preset Library encuentra un historial de observación fuera de la ventana de retención, un reinicio de epoch o una discontinuidad del historial, recibe un aviso de hueco solo con información de ubicación: `kind: "gap"`, `needsResync: true` y `reason` igual a `"retention"`, `"epoch"` o `"discontinuity"`. No lleva carga de negocio y ni `values` ni `notifications` de la Library `flows` generan un valor falso para ese hueco. Tras emitirse el aviso de hueco, el cursor de la suscripción avanza a la revisión actual; vuelve a leer primero la Library actual y después consume los eventos posteriores. Que el `seq` global del Hook journal salte entre distintas fuentes es normal y no se informa un hueco solo porque los números no sean contiguos.

Importar el historial no envía avisos retroactivos. Una respuesta del agente generada por un aviso de historial sigue disponible en el historial y en el Flow en directo. La misma suscripción no recibe otro aviso por esa respuesta, lo que evita un bucle de reactivación.

`world`, `knowledge` del ámbito de sala y `searchCache` del ámbito de sala (la dirección heredada `research` también funciona) observan la sala actual autorizada. `searchCache` del ámbito del preajuste y la semilla `knowledge` del contexto de edición del preajuste observan los recursos autorizados del preajuste actual. El `knowledge` de cada sala es una instantánea independiente; los cambios posteriores de la semilla del preajuste no modifican esa sala ni notifican sus suscripciones. Las suscripciones se reanudan al reabrir la misma sesión y emiten `invalidate` tras confirmar un cambio pertinente. Solo se emiten avisos cuando el anfitrión confirma registros de la caché. Cada origen de observación de sala o preajuste conserva sus últimas 64 revisiones de cambios para recuperar avisos pendientes. Usa `await using` con `Library.read` para leer los registros actuales tras un aviso.

La Library `chats` también admite suscripciones persistentes con `Library.watch(url)`. Las vistas de directorio y gestión observan cambios en los chats y las membresías visibles para quien llama. Una vista `history` observa además el historial autorizado de un UUID de Chat específico. Incluso con `current:true`, la URL devuelta conserva el Chat elegido en ese momento. Los filtros `query`, `before` y `limit` solo afectan a la lectura. Los avisos comunican revisiones confirmadas de la proyección autorizada, respetando los chats privados de otras personas y los mensajes anteriores a la incorporación que no se podían leer. La pérdida de permisos, membresía o rol autorizado invalida la suscripción. Al volver a incorporarse se requiere una suscripción nueva. Una suscripción todavía autorizada recupera las revisiones al reabrir la misma sesión. Las ramas no heredan los registros de observación.

Para otras proyecciones, consulta el modo `watch` de `Storage.listLibraries()`, las capacidades del proveedor y los permisos actuales. Las suscripciones a la bandeja de entrada requieren un origen restaurable.

## Incrustaciones de texto e índices vectoriales

En los ajustes de modelos, selecciona un proveedor compatible con OpenAI y un modelo específicos para las incrustaciones de texto. Están desactivadas de forma predeterminada y la configuración se comparte entre ambos modos de asignación. Solo se envía el texto indicado al proveedor cuando hay una llamada explícita. El plugin debe declarar el permiso `model`. Los agentes usan `await api.Library.embed(text)`.

```ts
const vector = await api.Library.embed("Mareas del puerto")
await using db = await api.Library.read(asset)
return await db.store("notes").index("similarity").nearest(vector, 5)
```

Crea el índice en una transacción de actualización con `schema.createIndex("notes", "similarity", "vector", {dimensions: vector.length})` y escribe el campo `vector` de cada registro. Espera las solicitudes de red para las incrustaciones fuera de la transacción. Al cambiar el modelo de incrustaciones, vuelve a crear los vectores de los registros existentes y usa ese mismo modelo para buscar.

## Contenedor de trabajo Linux

El contenedor utiliza Alpine Linux 3.25 ARM64 (`aarch64`). La actualización conserva los archivos, puntos de restauración y ramas existentes. Recompile los binarios ELF x86-64, las extensiones nativas de Python y las dependencias nativas de npm para Linux ARM64 según sea necesario.

Un plugin firmado que declare `workspace.execute` puede acceder al contenedor de trabajo mientras se ejecuta una Action llamada por un agente con dicho contenedor. El permiso abarca todo el directorio de trabajo Linux y la ejecución de comandos. Concédelo solo a plugins de confianza. Las vistas previas, las notificaciones ordinarias en segundo plano y las sesiones sin contenedor de trabajo no pueden ejecutar comandos. Tampoco se pueden ejecutar mediante el ContainerURL del almacenamiento privado del plugin.

`Workspace.shell(input)` espera dentro de la ejecución actual, une stdout y stderr y entrega la salida completa hasta el límite del invitado; si lo supera, falla claramente. `Workspace.startShell(input)` devuelve `ValueTask<ShellController,ShellOutput>`. El trabajo Shell lo gestiona la Outbox de la sesión de origen; terminar el `exec` que lo creó no cancela el trabajo. Usa `task.watch()` para `SharedFlow<ShellOutput>`, `task.readHistory({cursor?,limit?})` para el historial (omite los argumentos para el historial predeterminado) y `task.controller.cancel()` para solicitar la cancelación; con `const outbox = await api.Skills.open("Outbox")`, `outbox.listTasks()` y `outbox.getTask({id})` devuelven la misma referencia de tarea. El estado terminal conserva la AssetURL inherente fijada al inicio con la salida completa, sujeta a permisos de recursos; los valores de salida no se sustituyen por un Asset según su tamaño. Las antiguas API `waitShell`, `watchShell` y `cancelShell` se eliminaron, y `startShell` ya no expone un `StateFlow`.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await ReadableStream.from([await api.Text.encode("done")]).pipeTo(await api.Assets.openWrite(asset))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS accede a archivos normales y directorios bajo `/workspace` mediante rutas relativas. Rechaza rutas que salen del directorio y enlaces simbólicos. Una lectura usa una instantánea de la versión que había cuando se abrió el archivo. El shell ve los cambios tras completar una escritura o confirmar una transacción de Library. Si el shell modifica el archivo, cierra el acceso anterior, vuelve a abrirlo, combina los cambios e inténtalo de nuevo. Puede haber lectores simultáneos. La escritura requiere acceso exclusivo. Cada transferencia tiene un límite de 128 MiB. Los archivos del contenedor de trabajo no admiten `ownership` y no se pueden delegar directamente.

La URL del contenedor de trabajo está vinculada a la llamada actual. Guardarla en los datos del plugin no prolonga el permiso de ejecución. Cada servicio invocado debe declarar su propio permiso de ejecución.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · **Español** · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
