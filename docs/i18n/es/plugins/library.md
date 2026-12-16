# Libraries y archivos de contenedor

Cada Library es un archivo SQLite independiente. Los documentos y plantillas de los paquetes firmados usan `application/vnd.sqlite3`. Un plugin puede pasar un AssetURL con permiso de lectura a `api.Library.openDB(url)` para abrir una instantánea de solo lectura. Las plantillas del paquete se guardan en el registro `root` del almacén `template`. Tras leer, llama a `await db.close()`. Las actualizaciones de versión y las transacciones de escritura requieren un archivo abierto con permiso de escritura.

El ejemplo guarda un registro en el directorio privado del plugin. Los almacenes de objetos y los índices solo se crean o eliminan durante una actualización de versión mediante `upgrade`. `db.transaction` devuelve la transacción de forma síncrona; espera a `tx.done` después de las operaciones para confirmar la confirmación automática. Llama a `tx.abort()` para revertirla explícitamente.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const db = await api.Library.openDB(asset, 1, {
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            const tx = db.transaction("notes", "readwrite")
            const notes = tx.store
            await notes.put({ id: "today", title: "Cielo nocturno", body: "La primera estrella" })
            const results = await notes.search("primera")
            await tx.done
            return results
        } finally { await db.close() }
    } finally { await api.ContainerFS.close(asset) }
}
```

- Un `ContainerURL` identifica un contenedor de almacenamiento. Un `PathURL` identifica un archivo o directorio. Ambos pertenecen al propietario original. El nombre del paquete y el certificado de firma identifican al plugin.
- `getDirectory(container, "")` devuelve el PathURL raíz; `stat(path)` consulta archivos o directorios. `rename(path, newName)` cambia el nombre en el mismo directorio y sigue las reglas de bloqueo y conflicto de `move`. No se puede renombrar la raíz ni los archivos administrados.
- `api.ContainerFS.open` abre en modo de lectura de forma predeterminada. Mientras haya un acceso de escritura abierto, el mismo archivo no puede abrirse mediante otro acceso de lectura o escritura. Al terminar la llamada, el anfitrión libera los accesos restantes y aborta las transacciones pendientes.
- `api.Assets.open` proporciona un flujo de bytes. `api.Assets.write` acepta Blob, ArrayBuffer, Uint8Array o un flujo de bytes y reemplaza el archivo de forma atómica al terminar. Evita escribir directamente en el archivo mientras esté abierta la base de datos.
- Para compartir un recurso con otro plugin, usa la URL que devuelve `api.Assets.grant(asset, packageName, ["read"])`. La concesión solo es válida en el preajuste en que se emitió. En cada acceso se verifica la identidad de firma, el estado de activación y el ámbito de preajuste del propietario original, los intermediarios y el destinatario. Para volver a delegar el acceso, necesitas `ownership` y cada permiso que concedas. Revocar una concesión también revoca las derivadas. Cierra el acceso de escritura antes de avisar al destinatario.
- `store.iterate(range, direction)` devuelve un iterador asíncrono. Los índices admiten `unique` y `multiEntry`. FTS5 indexa automáticamente los campos de cadena. Las consultas de menos de tres caracteres usan coincidencia de texto corto. Declara `dimensions` explícitamente para un índice vectorial y usa `index.nearest(vector, limit)` para la búsqueda exacta por coseno.
- Para borrar filas en una sola transacción de lectura y escritura, usa `for await (const row of store.iterate()) await store.delete(row.primaryKey)`. El cursor de índice continúa desde el par de claves de índice y primaria. Al borrar la fila actual no se omite la siguiente. Si cambias la clave de índice y la fila pasa a una posición aún no recorrida, puede volver a aparecer.

## Incrustaciones de texto e índices vectoriales

En los ajustes de modelos, selecciona un proveedor compatible con OpenAI y un modelo específicos para las incrustaciones de texto. Están desactivadas de forma predeterminada y la configuración se comparte entre ambos modos de asignación. Solo se envía el texto indicado al proveedor cuando hay una llamada explícita. El plugin debe declarar el permiso `model`. Los agentes usan `await api.Library.embed(text)`.

```ts
const vector = await api.Library.embed("Mareas del puerto")
const tx = db.transaction("notes", "readonly")
const results = await tx.store.index("similarity").nearest(vector, 5)
await tx.done
```

Crea el índice en una transacción de actualización con `store.createIndex("similarity", "vector", {dimensions: vector.length})` y escribe el campo `vector` de cada registro. Espera las solicitudes de red para las incrustaciones fuera de la transacción. Al cambiar el modelo de incrustaciones, vuelve a crear los vectores de los registros existentes y usa ese mismo modelo para buscar.

## Contenedor de trabajo Linux

Un plugin firmado que declare `workspace.execute` puede acceder al contenedor de trabajo mientras se ejecuta una Action llamada por un agente con dicho contenedor. El permiso abarca todo el directorio de trabajo Linux y la ejecución de comandos. Concédelo solo a plugins de confianza. Las vistas previas, las notificaciones ordinarias en segundo plano y las sesiones sin contenedor de trabajo no pueden ejecutar comandos. Tampoco se pueden ejecutar mediante el ContainerURL del almacenamiento privado del plugin.

El anfitrión selecciona el espacio de trabajo de la llamada actual. Los plugins y los agentes pasan un objeto con `command` y los campos opcionales `seconds`, `memoryMiB` y `async`. Los resultados síncronos incluyen `exitCode` y `output`. Las tareas en segundo plano devuelven `status`, `dbKey` y `assetUrl`. Solo las operaciones con archivos necesitan una ContainerURL. Usa `await api.Workspace.waitShell({dbKey: job.dbKey})` para esperar a que termine la tarea en la misma sesión y obtener su estado final y la URL del Asset de salida.

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await api.Assets.write(asset, await api.Text.encode("done"))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS accede a archivos normales y directorios bajo `/workspace` mediante rutas relativas. Rechaza rutas que salen del directorio y enlaces simbólicos. Una lectura usa una instantánea de la versión que había cuando se abrió el archivo. El shell ve los cambios tras completar una escritura o confirmar una transacción de Library. Si el shell modifica el archivo, cierra el acceso anterior, vuelve a abrirlo, combina los cambios e inténtalo de nuevo. Puede haber lectores simultáneos. La escritura requiere acceso exclusivo. Cada transferencia tiene un límite de 128 MiB. Los archivos del contenedor de trabajo no admiten `ownership` y no se pueden delegar directamente.

La URL del contenedor de trabajo está vinculada a la llamada actual. Guardarla en los datos del plugin no prolonga el permiso de ejecución. Cada servicio invocado debe declarar su propio permiso de ejecución.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · **Español** · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
