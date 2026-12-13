# Índice de Skills integrados

`api.skills.list()` enumera los Skills que el plugin actual puede encontrar, con sus descripciones y referencias a las Libraries de documentación. La URL de un Skill integrado es `minirp://skills/minirp.api/<nombre>`. El SDK también ofrece propiedades de acceso directo con el mismo nombre. Ambas vías comparten implementación y controles de acceso.

```ts
const media = await api.skills.open("minirp://skills/minirp.api/media")
const result = await media.ffprobe({args:["-v","error","-show_format","-of","json",url], read_assets:[url]})
```

## Buscar por finalidad

| Skill | Finalidad | Permisos del manifiesto | Library de documentación |
| --- | --- | --- | --- |
| `skills` | Encontrar y abrir Skills | Reglas de acceso al recurso | [`skills.library`](minirp://assets/minirp.api/skills) |
| `storage` | Localizar contenedores de almacenamiento | Reglas de acceso al recurso | [`storage.library`](minirp://assets/minirp.api/storage) |
| `workspace` | Ejecutar comandos en el espacio de trabajo Linux | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `containerFS` | Gestionar archivos y accesos abiertos | Reglas de acceso al recurso | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `library` | Abrir bases de datos y ejecutar transacciones | Reglas de acceso al recurso | [`library.library`](minirp://assets/minirp.api/library) |
| `assets` | Leer y escribir recursos y conceder acceso | Reglas de acceso al recurso | [`assets.library`](minirp://assets/minirp.api/assets) |
| `text` | Codificar y decodificar texto | Reglas de acceso al recurso | [`text.library`](minirp://assets/minirp.api/text) |
| `media` | Procesar medios con FFmpeg del anfitrión | Reglas de acceso al recurso | [`media.library`](minirp://assets/minirp.api/media) |
| `network` | Transferir datos con cURL del anfitrión | `http` | [`network.library`](minirp://assets/minirp.api/network) |
| `pdf` | Leer y generar PDF | Reglas de acceso al recurso | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `hooks` | Emitir estado, consumir flujos activos y suscribirse a eventos del ciclo de vida | Reglas de acceso al recurso | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `actions` | Usar Stubs de RPC | Reglas de acceso al recurso | [`actions.library`](minirp://assets/minirp.api/actions) |
| `attachments` | Leer adjuntos de esta llamada | Reglas de acceso al recurso | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `picker` | Seleccionar archivos o medios | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `secrets` | Guardar, autorizar y usar credenciales | `secrets` y `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `harness` | Ejecutar operaciones de sesión autorizadas | Cada método comprueba `harness.read`, `harness.write` o `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Leer firmas de métodos

Consulta el propósito y la firma completa de cada método por nombre en el almacén `methods`. Los tipos del SDK que se nombran en las firmas están en el campo `types` del registro `root` del almacén `documentation` de la misma Library. Por ejemplo, `types.NativeCommand` enumera los campos disponibles para los comandos de FFmpeg.

```ts
const info = (await api.skills.list()).find(s => s.url === "minirp://skills/minirp.api/media")
if (info) {
    const doc = await api.library.open(info.documentation)
    try {
        return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("ffprobe"))
    } finally {
        await doc.close()
    }
}
```

El Skill integrado `hooks` exporta los eventos del anfitrión. Encuentra su Library de documentación con `api.skills.list()` y lee registros como `event:chat-loaded` del almacén `methods`. Usa `actions.subscriptions` para asignar la URL de un evento del anfitrión o de un plugin a una Action tipada de tu paquete. El campo antiguo `hooks` sigue disponible para las llamadas locales de los eventos del anfitrión.

Los agentes pueden consultar el índice en el tema `api` de `read_manual` y leer registros de documentación directamente desde Code Mode.

```js
return await skills.library.transaction({
    url: "minirp://assets/minirp.api/media", store: "methods",
    operations: [{op: "get", key: "ffprobe"}]
})
```

FFmpeg y cURL se ejecutan en el anfitrión sin un espacio de trabajo Linux. FFmpeg puede usar aceleración por hardware si el dispositivo y el formato la admiten. Declara en el manifiesto los orígenes permitidos para acceder a la red.

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · **Español** · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
