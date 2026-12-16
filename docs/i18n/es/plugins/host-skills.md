# Índice de Skills integrados

Usa `api.Skills.list()` para consultar los Skills disponibles y su documentación. La tabla relaciona las propiedades del SDK con los sufijos de URL. Para `api.Skills.open()`, añade el sufijo a `minirp://skills/minirp.api/` respetando las mayúsculas.

```ts
const probe = await api.Skills.open("minirp://skills/minirp.api/ffprobe")
const result = await probe.run({args:["-v","error","-show_format","-of","json",url], readAssets:[url]})
```

## Buscar por finalidad

| SDK | URL | Finalidad | Permisos del manifiesto | Library de documentación |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | Consultar la identidad propia, el llamante directo y las ejecuciones | Reglas de acceso al recurso | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | Buscar y editar texto, datos binarios y recursos autorizados | Reglas de acceso al recurso | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `skills` | Encontrar y abrir Skills | Reglas de acceso al recurso | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `storage` | Localizar contenedores de almacenamiento | Reglas de acceso al recurso | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `workspace` | Ejecutar comandos en el espacio de trabajo Linux | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `containerFS` | Gestionar archivos y accesos abiertos | Reglas de acceso al recurso | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `library` | Abrir bases de datos y ejecutar transacciones | Reglas de acceso al recurso | [`library.library`](minirp://assets/minirp.api/library) |
| `api.Assets` | `assets` | Leer y escribir recursos y conceder acceso | Reglas de acceso al recurso | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `text` | Codificar y decodificar texto | Reglas de acceso al recurso | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `ffmpeg` | Procesar medios con FFmpeg del anfitrión | Reglas de acceso al recurso | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `ffprobe` | Consultar pistas, códecs y duración | Reglas de acceso al recurso | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `curl` | Transferir datos con cURL del anfitrión | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `pdf` | Leer y generar PDF | Reglas de acceso al recurso | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `hooks` | Emitir estado, consumir flujos activos y suscribirse a eventos del ciclo de vida | Reglas de acceso al recurso | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `api.Actions` | `actions` | Usar Stubs de RPC | Reglas de acceso al recurso | [`actions.library`](minirp://assets/minirp.api/actions) |
| `api.Attachments` | `attachments` | Leer adjuntos de esta llamada | Reglas de acceso al recurso | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `picker` | Seleccionar archivos o medios | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `secrets` | Guardar, autorizar y usar credenciales | `secrets` y `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `harness` | Ejecutar operaciones de sesión autorizadas | Cada método comprueba `harness.read`, `harness.write` o `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Leer firmas de métodos

Consulta el propósito y la firma completa de cada método por nombre en el almacén `methods`. Los tipos del SDK que se nombran en las firmas están en el campo `types` del registro `root` del almacén `documentation` de la misma Library. Por ejemplo, `types.NativeCommand` enumera los campos disponibles para los comandos de FFmpeg.

```ts
const info = (await api.Skills.list()).find(s => s.url === "minirp://skills/minirp.api/ffprobe")
if (info) {
    const doc = await api.Library.openDB(info.documentation)
    try {
        const tx = doc.transaction("methods", "readonly")
        const result = await tx.store.get("run")
        await tx.done
        return result
    } finally {
        await doc.close()
    }
}
```

El Skill integrado `hooks` exporta los eventos del anfitrión. Encuentra su Library de documentación con `api.Skills.list()` y lee registros como `event:chat-loaded` del almacén `methods`. Usa `actions.subscriptions` para asignar la URL de un evento del anfitrión o de un plugin a una Action tipada de tu paquete. El campo antiguo `hooks` sigue disponible para las llamadas locales de los eventos del anfitrión.

Los agentes pueden consultar el índice en el tema `api` de `api.Storage.getLibrary("manual")` y leer registros de documentación directamente desde Code Mode.

```js
const db = await api.Library.openDB("minirp://assets/minirp.api/ffprobe")
const tx = db.transaction("methods")
const method = await tx.store.get("run")
await tx.done; await db.close()
return method
```

FFmpeg y cURL se ejecutan en el anfitrión sin un espacio de trabajo Linux. FFmpeg puede usar aceleración por hardware si el dispositivo y el formato la admiten. Declara en el manifiesto los orígenes permitidos para acceder a la red.

Los servicios protegidos del anfitrión marcados con `@agentSkill` solo están disponibles durante una llamada a la Skill integrada correspondiente. El anfitrión comprueba el origen de la llamada al listar servicios, abrir documentación y ejecutar métodos. Los controladores de desarrollo y de subagentes utilizan la acción y los argumentos ya validados por el anfitrión y no pueden elegir otra acción.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · **Español** · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
