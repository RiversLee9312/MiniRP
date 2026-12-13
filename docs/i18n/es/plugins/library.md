# Libraries y archivos de contenedor

Cada Library es un archivo SQLite independiente. Los documentos y plantillas de los paquetes firmados usan `application/vnd.sqlite3`. Un plugin puede pasar un AssetURL con permiso de lectura a `api.library.open(url)` para abrir una instantánea de solo lectura. Las plantillas del paquete se guardan en el registro `root` del almacén `template`. Tras leer, llama a `await db.close()`. Las actualizaciones de versión y las transacciones de escritura requieren un archivo abierto con permiso de escritura.

Este ejemplo guarda un registro en el directorio privado del plugin mediante Promises y una función de transacción. Solo se pueden crear o borrar almacenes de objetos e índices durante una actualización de versión con `upgrade`. Si la función de transacción lanza una excepción, se revierte la transacción. Si termina normalmente, se confirma.

```ts
async function remember(api: MiniRPApi) {
    const root = await api.storage.plugin()
    const file = await api.containerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.containerFS.open(file, ["read", "write"])
    try {
        const db = await api.library.open(asset, {
            version: 1,
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            return await db.transaction("notes", "readwrite", async tx => {
                const notes = tx.objectStore("notes")
                await notes.put({ id: "today", title: "Cielo nocturno", body: "La primera estrella" })
                return await notes.search("primera")
            })
        } finally { await db.close() }
    } finally { await api.containerFS.close(asset) }
}
```

- Un `ContainerURL` identifica un contenedor de almacenamiento. Un `FileURL` identifica un archivo. Ambos pertenecen al propietario original. El nombre del paquete y el certificado de firma identifican al plugin.
- `containerFS.open` abre en modo de lectura de forma predeterminada. Mientras haya un acceso de escritura abierto, el mismo archivo no puede abrirse mediante otro acceso de lectura o escritura. Al terminar la llamada, el anfitrión libera los accesos restantes y aborta las transacciones pendientes.
- `assets.open` proporciona un flujo de bytes. `assets.write` acepta Blob, ArrayBuffer, Uint8Array o un flujo de bytes y reemplaza el archivo de forma atómica al terminar. Evita escribir directamente en el archivo mientras esté abierta la base de datos.
- Para compartir un recurso con otro plugin, usa la URL que devuelve `assets.grant(asset, packageName, ["read"])`. La concesión solo es válida en el preajuste en que se emitió. En cada acceso se verifica la identidad de firma, el estado de activación y el ámbito de preajuste del propietario original, los intermediarios y el destinatario. Para volver a delegar el acceso, necesitas `ownership` y cada permiso que concedas. Revocar una concesión también revoca las derivadas. Cierra el acceso de escritura antes de avisar al destinatario.
- `store.openCursor(range, direction)` devuelve un iterador asíncrono. Los índices admiten `unique` y `multiEntry`. FTS5 indexa automáticamente los campos de cadena. Las consultas de menos de tres caracteres usan coincidencia de texto corto. Declara `dimensions` explícitamente para un índice vectorial y usa `index.nearest(vector, limit)` para la búsqueda exacta por coseno.

## Incrustaciones de texto e índices vectoriales

En los ajustes de modelos, selecciona un proveedor compatible con OpenAI y un modelo específicos para las incrustaciones de texto. Están desactivadas de forma predeterminada y la configuración se comparte entre ambos modos de asignación. Solo se envía el texto indicado al proveedor cuando hay una llamada explícita. El plugin debe declarar el permiso `model`. Los agentes usan `await skills.library.embed({text})`.

```ts
const vector = await api.library.embed("Mareas del puerto")
const results = await db.transaction("notes", "readonly", tx =>
    tx.objectStore("notes").index("similarity").nearest(vector, 5))
```

Crea el índice en una transacción de actualización con `store.createIndex("similarity", "vector", {dimensions: vector.length})` y escribe el campo `vector` de cada registro. Espera las solicitudes de red para las incrustaciones fuera de la transacción. Al cambiar el modelo de incrustaciones, vuelve a crear los vectores de los registros existentes y usa ese mismo modelo para buscar.

## Contenedor de trabajo Linux

Un plugin firmado que declare `workspace.execute` puede acceder al contenedor de trabajo mientras se ejecuta una Action llamada por un agente con dicho contenedor. El permiso abarca todo el directorio de trabajo Linux y la ejecución de comandos. Concédelo solo a plugins de confianza. Las vistas previas, las notificaciones ordinarias en segundo plano y las sesiones sin contenedor de trabajo no pueden ejecutar comandos. Tampoco se pueden ejecutar mediante el ContainerURL del almacenamiento privado del plugin.

```ts
const workspace = await api.storage.workspace()
await api.workspace.shell(workspace, "printf ready > status", { seconds: 10 })
const file = await api.containerFS.getFile(workspace, "status")
const asset = await api.containerFS.open(file, ["read", "write"])
try {
    const {text} = await api.text.read(asset)
    if (text === "ready") await api.assets.write(asset, await api.text.encode("done"))
} finally {
    await api.containerFS.close(asset)
}
```

ContainerFS accede a archivos normales y directorios bajo `/workspace` mediante rutas relativas. Rechaza rutas que salen del directorio y enlaces simbólicos. Una lectura usa una instantánea de la versión que había cuando se abrió el archivo. El shell ve los cambios tras completar una escritura o confirmar una transacción de Library. Si el shell modifica el archivo, cierra el acceso anterior, vuelve a abrirlo, combina los cambios e inténtalo de nuevo. Puede haber lectores simultáneos. La escritura requiere acceso exclusivo. Cada transferencia tiene un límite de 128 MiB. Los archivos del contenedor de trabajo no admiten `ownership` y no se pueden delegar directamente.

La URL del contenedor de trabajo está vinculada a la llamada actual. Guardarla en los datos del plugin no prolonga el permiso de ejecución. Cada servicio invocado debe declarar su propio permiso de ejecución.

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · [繁體中文](../../zh-TW/plugins/library.md) · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · **Español** · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
