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
- `getDirectory(container, "")` devuelve el PathURL raíz; `stat(path)` consulta archivos o directorios. `rename(path, newName)` cambia el nombre en el mismo directorio y sigue las reglas de bloqueo y conflicto de `move`. No se puede renombrar la raíz ni los archivos administrados.
- `api.ContainerFS.open` abre en modo de lectura de forma predeterminada. Mientras haya un acceso de escritura abierto, el mismo archivo no puede abrirse mediante otro acceso de lectura o escritura. Al terminar la llamada, el anfitrión libera los accesos restantes y aborta las transacciones pendientes.
- `api.Assets.openRead` proporciona un flujo de bytes legible y `api.Assets.openWrite` un flujo de escritura. El cierre confirma la sustitución atómica. Evita escribir directamente en el archivo mientras la base de datos esté abierta.
- Para compartir un recurso con otro plugin, usa la URL que devuelve `api.Assets.grant(asset, packageName, ["read"])`. La concesión solo es válida en el preajuste en que se emitió. En cada acceso se verifica la identidad de firma, el estado de activación y el ámbito de preajuste del propietario original, los intermediarios y el destinatario. Para volver a delegar el acceso, necesitas `ownership` y cada permiso que concedas. Revocar una concesión también revoca las derivadas. Cierra el acceso de escritura antes de avisar al destinatario.
- `store.iterate(range, direction)` devuelve un iterador asíncrono. Los índices admiten `unique` y `multiEntry`. FTS5 indexa automáticamente los campos de cadena. Las consultas de menos de tres caracteres usan coincidencia de texto corto. Declara `dimensions` explícitamente para un índice vectorial y usa `index.nearest(vector, limit)` para la búsqueda exacta por coseno.
- `LibraryKey` admite cadenas, números, objetos estándar `TypedURL<URLType>` y claves compuestas en arrays, como `["entry", assetUrl]`. La lectura, escritura, los límites del rango (`only`, `lower`, `upper`) y los cursores usan los mismos tipos de clave. Pasa las claves URL como objetos y reutiliza `key` y `primaryKey` del cursor en consultas posteriores. Cada Library puede restringir los tipos de clave.
- Para borrar filas en una sola transacción de lectura y escritura, usa `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. El cursor de índice continúa desde el par de claves de índice y primaria. Al borrar la fila actual no se omite la siguiente. Si cambias la clave de índice y la fila pasa a una posición aún no recorrida, puede volver a aparecer.

## Suscribirse a cambios confirmados

Los cambios en `memory` y en `history` de la sesión actual, cuando están autorizados, se guardan en la misma transacción que sus avisos en la bandeja de entrada. La suscripción puede despertar al agente y sigue entregando avisos al reabrir la misma sesión.

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Los avisos de la bandeja de entrada y las suscripciones de `api.Communications.inboxStatus()` describen un origen Library como `{type:"library", url:AssetURL}`. Si `source.type === "library"`, pasa `source.url` directamente a `api.Library.read`.

Importar el historial no envía avisos retroactivos. Una respuesta del agente generada por un aviso de historial sigue disponible en el historial y en el Flow en directo. La misma suscripción no recibe otro aviso por esa respuesta, lo que evita un bucle de reactivación.

`world`, `facts` y `research` del ámbito de sala observan la sala actual autorizada. `research` y `knowledge` del ámbito del preajuste observan recursos autorizados del preajuste actual. Las suscripciones se reanudan al reabrir la misma sesión y emiten `invalidate` tras confirmar un cambio pertinente. Los borradores de investigación no generan avisos hasta entrar en la caché. Cada origen de observación de sala o preajuste conserva sus últimas 64 revisiones de cambios para recuperar avisos pendientes. Usa `await using` con `Library.read` para leer los registros actuales tras un aviso.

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

`Workspace.shell(input)` espera dentro de la ejecución actual. `Workspace.startShell(input)` inicia una tarea en segundo plano y devuelve su `id`. Observa su estado con `watchShell({id})` o espera el resultado final con `waitShell({id})`. Un agente puede suscribir el Flow a la bandeja de la sesión con `Communications.subscribeFlow({flow})`. Terminar la lectura libera el lector. Para cancelar la tarea, usa `cancelShell({id})`. Las AssetURL de salida requieren autorización.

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
