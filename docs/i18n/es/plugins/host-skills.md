# Índice de Skills integrados

Usa `api.Skills.list()` para consultar los Skills disponibles y su documentación. La tabla relaciona las propiedades del SDK con los sufijos de URL. Para `api.Skills.open()`, añade el sufijo a `minirp://skills/minirp.api/` respetando las mayúsculas.

```ts
const probe = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.api/FFprobe" })
const result = await probe.run({args:["-v","error","-show_format","-of","json",url.href], readAssets:[url]})
```

## Buscar por finalidad

| SDK | URL | Finalidad | Permisos del manifiesto | Library de documentación |
| --- | --- | --- | --- | --- |
| `api.Harness` | `Harness` | Consultar la identidad propia, el llamante directo y las ejecuciones | Reglas de acceso al recurso | [`Harness.library`](minirp://assets/minirp.api/Harness) |
| `api.Ripgrep` | `Ripgrep` | Buscar y editar texto, datos binarios y recursos autorizados | Reglas de acceso al recurso | [`Ripgrep.library`](minirp://assets/minirp.api/Ripgrep) |
| `api.Skills` | `Skills` | Encontrar y abrir Skills | Reglas de acceso al recurso | [`skills.library`](minirp://assets/minirp.api/skills) |
| `api.Storage` | `Storage` | Localizar contenedores de almacenamiento | Reglas de acceso al recurso | [`storage.library`](minirp://assets/minirp.api/storage) |
| `api.Workspace` | `Workspace` | Ejecutar comandos en el espacio de trabajo Linux | `workspace.execute` | [`workspace.library`](minirp://assets/minirp.api/workspace) |
| `api.ContainerFS` | `ContainerFS` | Gestionar archivos y accesos abiertos | Reglas de acceso al recurso | [`containerFS.library`](minirp://assets/minirp.api/containerFS) |
| `api.Library` | `Library` | Abrir bases de datos y ejecutar transacciones | Reglas de acceso al recurso | [`Library.library`](minirp://assets/minirp.api/Library) |
| `api.Assets` | `Assets` | Leer y escribir recursos y conceder acceso | Reglas de acceso al recurso | [`assets.library`](minirp://assets/minirp.api/assets) |
| `api.Text` | `Text` | Codificar y decodificar texto | Reglas de acceso al recurso | [`text.library`](minirp://assets/minirp.api/text) |
| `api.FFmpeg` | `FFmpeg` | Procesar medios con FFmpeg del anfitrión | Reglas de acceso al recurso | [`ffmpeg.library`](minirp://assets/minirp.api/ffmpeg) |
| `api.FFprobe` | `FFprobe` | Consultar pistas, códecs y duración | Reglas de acceso al recurso | [`ffprobe.library`](minirp://assets/minirp.api/ffprobe) |
| `api.Curl` | `Curl` | Transferir datos con cURL del anfitrión | `http` | [`curl.library`](minirp://assets/minirp.api/curl) |
| `api.Pdf` | `Pdf` | Leer y generar PDF | Reglas de acceso al recurso | [`pdf.library`](minirp://assets/minirp.api/pdf) |
| `api.Hooks` | `Hooks` | Emitir estado, consumir flujos activos y suscribirse a eventos del ciclo de vida | Reglas de acceso al recurso | [`hooks.library`](minirp://assets/minirp.api/hooks) |
| `CodeMode` | `CodeMode` | `SdkModule`, `ScriptGlobals` | — | `api.Skills.inspect("CodeMode")` |
| `api.Attachments` | `Attachments` | Leer adjuntos de esta llamada | Reglas de acceso al recurso | [`attachments.library`](minirp://assets/minirp.api/attachments) |
| `api.Picker` | `Picker` | Seleccionar archivos o medios | `picker` | [`picker.library`](minirp://assets/minirp.api/picker) |
| `api.Secrets` | `Secrets` | Guardar, autorizar y usar credenciales | `secrets` y `http` | [`secrets.library`](minirp://assets/minirp.api/secrets) |
| `api.Sessions` | `Sessions` | Ejecutar operaciones de sesión autorizadas | Cada método comprueba `harness.read`, `harness.write` o `model` | [`harness.library`](minirp://assets/minirp.api/harness) |

## Leer firmas de métodos

Consulta `await api.Skills.inspect("CodeMode")` para los tipos comunes del SDK o pasa el nombre de otra Skill autorizada. Busca la entrada de `exportedTypes` o `importedTypes` por su clave completa `package.Skill.Type`.

```ts
const info = (await api.Skills.list()).find(s => s.url.href === "minirp://skills/minirp.api/FFprobe")
if (info) {
    await using doc = await api.Library.read(info.documentation)
    return (await Selector.where(Selector.key().eq("run")).select(doc.tables.actions).result())[0]
}
```

`hooks/onChatLoaded` → `(await api.Skills.inspect("Hooks")).hooks.onChatLoaded.url` → `actions.subscriptions[].source`

Al actualizar un paquete antiguo, el empaquetador puede convertir las declaraciones antiguas compatibles del campo de nivel superior `hooks`. Una asociación conservada conecta un evento del ciclo de vida registrado del host con un controlador local del mismo paquete. Si el mismo evento tiene una suscripción estándar y un controlador local, el host lo entrega a la suscripción estándar.

Los agentes pueden consultar el índice en el tema `api` de `api.Storage.getLibraryAssetURL("manual", {})` y leer registros de documentación directamente desde Code Mode.

```js
await using db = await api.Library.read({type:"asset", href:"minirp://assets/minirp.api/ffprobe"})
return (await Selector.where(Selector.key().eq("run")).select(db.tables.actions).result())[0]
```

FFmpeg y cURL se ejecutan en el anfitrión sin un espacio de trabajo Linux. FFmpeg puede usar aceleración por hardware si el dispositivo y el formato la admiten. Declara en el manifiesto los orígenes permitidos para acceder a la red.

Los Skills protegidos del anfitrión marcados con `@agentSkill` solo están disponibles durante una llamada a la Skill integrada correspondiente. El anfitrión comprueba el origen de la llamada al listar Skills, abrir documentación y ejecutar métodos. Los controladores de desarrollo y de subagentes utilizan la acción y los argumentos ya validados por el anfitrión y no pueden elegir otra acción.

La depuración, publicación y verificación de PluginDev, así como OpenUI.preview, reciben una HookURL en el parámetro opcional `handler`. Debe identificar un controlador declarado en el proyecto asignado. Consulta [PluginDev](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/host-skills.md) · [繁體中文](../../zh-TW/plugins/host-skills.md) · [English](../../en/plugins/host-skills.md) · [日本語](../../ja/plugins/host-skills.md) · [한국어](../../ko/plugins/host-skills.md) · **Español** · [Français](../../fr/plugins/host-skills.md) · [Deutsch](../../de/plugins/host-skills.md)
<!-- /doc-languages -->
