<a id="topic-1"></a>

# Empezar a desarrollar complementos

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · **Español** · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Desarrollar en un proyecto de complemento del escenario

En la conversación del escenario, indica a PresetAgent qué complemento quieres crear, reparar, actualizar o desinstalar. PresetAgent usa `PluginDev.projectList()` para consultar los borradores del escenario actual, `projectOpen({id})` para abrir un borrador existente, incluidos los migrados, y `projectCreate({name})` para crear uno independiente. Solo PresetAgent puede usar `PluginDev`. No crees subagentes para desarrollar complementos.

Si quieres que un personaje del escenario informe del estado de guardia, verifica primero una llamada. La entrada « Relevo completado » debe devolver «Relevo completado». Consulta el contrato, edita el código y prueba esa operación. Si dudas de un campo o comportamiento, lee el pasaje correspondiente y prueba una entrada.

1. **Consulta el contrato.** En el `exec` de PresetAgent, ejecuta `return (await api.Skills.list()).map(({url,name,active}) => ({url,name,active}))`. Comprueba `PluginDev`, `Assets` y `Library`, y activa juntos los elementos inactivos con la herramienta de modelo independiente `activateSkill`, por ejemplo `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`. Antes de cambiar de proyecto, cierra todos los archivos abiertos del borrador actual y abre el siguiente con `projectOpen({id})`.
2. **Abre el código fuente del proyecto de complemento actual.** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainer("pluginDraft")
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: await db.get("manifest", "root")}
   } finally { await fs.close(url) }
   ```

3. **Escribe el servicio.** Declara la interfaz en `index.ts`, documenta cada método con JSDoc y registra la implementación. Consulta [Cómo escribir la descripción de un Skill](skills-settings.md#skill-description) para el resumen del manifiesto.

   ```ts
   interface Reports {
       /** Recorta espacios y rechaza un informe en blanco. */
       report(input: {line: string}): Promise<{line: string}>
   }
   const reports: Reports = {
       async report({line}) {
           line = line.trim()
           if (!line) throw new Error("Indica el estado de guardia.")
           return {line}
       }
   }
   globalThis.services = {reports}
   ```

4. **Escribe la guía.** Crea el archivo con `api.ContainerFS.getFile(container,"guide.library",{create:true})`, ábrelo y pasa su AssetURL a la siguiente transacción. Crea el almacén únicamente en un archivo nuevo. Edita con `readwrite` y `put` y cierra el acceso al terminar.

   ```js
   const file = await fs.getFile(container, "guide.library", {create:true})
   const url = await fs.open(file, ["read", "write"])
   try {
     await using edit = await api.Library.transform(url)
     if (edit.version === 0) await (await edit.upgrade(1)).createStore("documentation")
     await edit.put("documentation", {body: "Use report to submit a status line."}, "root")
     await edit.finish()
   } finally { await fs.close(url) }
   ```

5. **Declara la exportación y el acceso.** Integra estos campos en `manifest/root` sin cambiar identidad ni entrada, y sustituye `example.duty` por el nombre del paquete del borrador. El ejemplo permite plugins del mismo grupo de confianza: el llamador debe declarar el mismo `groupId` en su manifiesto firmado y usar el mismo certificado. Para permitir ChatAgent, añade `"agents":["chat"]` a `access`.

   ```json
   {
     "groupId": "example.duty",
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"Reports", "description":"Envía el estado de guardia.",
       "service":{ "type": "action", "href": "minirp://actions/example.duty/reports" },
       "documentation":{ "type": "asset", "href": "minirp://assets/example.duty/guide" },
       "access":{"plugins":["protected"]}
     }]
   }
   ```

6. **Verifica la instalación.** Cierra los accesos del proyecto con `api.ContainerFS.close(url)`. `await (await api.Skills.open("PluginDev")).pluginDebug({})` verifica compilación, manifiesto, documentación y carga de la entrada. Cuando el usuario autorice explícitamente la publicación, llama a `pluginPublish`; devuelve el descriptor de despliegue y `verification`. `verification.ok:false` significa que la instalación se completó pero falló la comprobación posterior; vuelve a probar la versión instalada actual con `pluginVerify`. Después abre `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` desde un plugin autorizado. Llama a `report` en el Stub con una entrada válida y con espacios en blanco. Comprueba que un plugin con otro certificado no puede descubrir ni llamar al Skill. Consulta [empaquetado y despliegue](packaging.md).

<a id="topic-3"></a>

## Consultar la referencia incluida

Consulta el tema `skills` de `api.Storage.getLibrary("manual")` para [exportaciones y acceso](foundations.md) y el [índice de Skills integrados](host-skills.md). `schema` ofrece el esquema del manifiesto, `sdk-types` las declaraciones TypeScript y `sdk` los auxiliares incluidos. Busca las firmas y tipos de métodos en la Library de cada Skill.

<a id="topic-5"></a>

## Desarrollar y publicar con TypeScript

Los borradores usan `index.ts` por defecto. Los scripts usan `.ts` y los módulos `.mts`. Al depurar o publicar se compilan a `.js` o `.mjs` y solo se modifica el manifiesto del paquete. Usa la extensión compilada en importaciones relativas e `import type` para tipos. El JavaScript del plugin se ejecuta en su propio isolate V8 y el `exec` del agente usa PsychoScript. Desde la raíz del repositorio instala las dependencias y verifica los tipos por separado.

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### Empezar con un ejemplo

El [ejemplo mínimo TypeScript](../../../../examples/typed-actions/plugin/) incluye un servicio tipado, un Hook y una Library de documentación. El [ejemplo de flujos](../../../../examples/stream-assets/plugin/) muestra un recurso dinámico y una suscripción estática.

<a id="topic-4"></a>

## JavaScript con varios archivos

En `index.mts`, importa `format.ts` con `import {format} from "./format.js"`. El paquete firmado incluye `index.mjs` y el módulo compilado. Las rutas distinguen mayúsculas. Registra servicios en `globalThis.services` y controladores Hook privados en `globalThis.handlers`. Para exportar un Hook, declara un campo de evento de solo lectura en la interfaz y configura `access` en el Skill. Consulta [Plugins y Skills](foundations.md).

<a id="topic-7"></a>

## Usar subagentes para tareas independientes

El desarrollo de complementos se hace directamente en el proyecto de complemento activo de PresetAgent y no usa subagentes. Para trabajos independientes que puedan ejecutarse en paralelo, PresetAgent puede usar `subagentSpawn` de `Subagents`. El parámetro obligatorio `template` es el Asset URL autorizado de una plantilla SQLite Library; la plantilla integrada del agente temporal es `minirp://assets/minirp.base/agent-temporary`. Las plantillas solo aportan instrucciones; los subagentes siempre se ejecutan con permisos `temporary` y no pueden obtener el rol de escenario, proyectos de complemento ni `PluginDev`. Copilot usa el rol independiente `copilot`. Los complementos declaran en `agentTemplates` los Assets públicos `application/vnd.sqlite3` de su paquete. En `template/root` incluye `role`, `name` e `instructions`. La antigua plantilla `agent-plugin` y los trabajadores de complementos antiguos solo quedan como historial de lectura y no pueden crear subagentes.

Toda operación que lleve tiempo debe ofrecer una Promise para el resultado final. Por defecto, resuélvela al terminar y recházala si falla o se cancela. El trabajo en segundo plano o prolongado usa el contrato Task unificado de Skill Action: devuelve `Task<Controller>` o `ValueTask<Controller, State>`, con `task.controller.cancel()`, `task.watch()` que devuelve un `SharedFlow` y `task.readHistory({cursor?,limit?})`. `api.Outbox.listTasks()` devuelve el `Task[]` completo y `api.Outbox.getTask({id})` la misma referencia; los State son `ShellOutput`, `ExecOutput` o `SubagentOutput`. La bandeja de entrada solo entrega notificaciones, no seguimiento de tareas. `kind` es un tipo de tarea registrado y abierto. Las únicas operaciones públicas de Outbox son `api.Outbox.listTasks()` y `api.Outbox.getTask({id})`; `getTask({id})` devuelve la Task completa invocable (la misma referencia) sin incrustar estado ni matrices de historial. Solo las tareas con estado ofrecen `task.watch()` y `task.readHistory({cursor?,limit?})`, y los `items` del historial y el `SharedFlow` exponen el mismo tipo State. Documenta la cancelación, las esperas repetidas y las tareas ya terminadas. Los Hooks de progreso solo muestran avances. No obligues al agente a consultar el estado repetidamente.

Espera las promesas en el mismo `exec`. Usa `Promise.all` para tareas independientes. Los Skill Action usan el contrato Task unificado: `Task<Controller>` o `ValueTask<Controller, State>`. Tras activar `Subagents`, `subagentSpawn` devuelve `ValueTask<SubagentController,SubagentOutput>`. Usa `task.watch()` para un `SharedFlow`, `task.readHistory({cursor?,limit?})` para el historial y `task.controller.cancel()` para solicitar la cancelación. `api.Outbox.listTasks()` devuelve el `Task[]` completo, incluidas las tareas registradas por extensiones, y `api.Outbox.getTask({id})` devuelve la misma referencia. La bandeja de entrada solo entrega notificaciones, no sirve para seguir tareas en paralelo. Solo las tareas con estado ofrecen `task.watch()` y `task.readHistory({cursor?,limit?})`; los `items` del historial y el `SharedFlow` exponen el mismo tipo State. Los mensajes ordinarios pueden llegar por separado.

```js
const workers = await api.Skills.open("Subagents")
const task = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-temporary"},
  name: "Calendar", message: "Read the notes and report three open questions. Do not modify any files."
})
const page = await task.readHistory()
const initial = page.items[0]
if (!initial) throw new Error("Subagent initial state is unavailable")
await api.Communications.sendMessage({to: initial.id, text: "Please include your sources."})
for await (const update of await task.watch()) {
  if (update.status !== "running") return update
}
```

`task.id` es el ID de ejecución. El primer `SubagentOutput.id` es el ID del worker al que se envían mensajes; `SubagentOutput.run` es el ID de ejecución. También puedes consultar el ID del worker con `subagentList`.

PresetAgent obtiene el contenedor con `api.Storage.getContainer("preset")`. Consulta `catalog/root` de `catalog.library`, que es de solo lectura, y escribe la URL elegida en `agentTemplates[role]` del registro `preset/root` de `preset.library`. El almacén `preset` de `preset.library` y el almacén `template` de `templates/<role>.library` son versiones de trabajo reales gestionadas por el anfitrión que se confirman con el estándar `api.Library.transform`; al editar una plantilla, el anfitrión guarda una copia en el preajuste actual, los cambios validados surten efecto en el siguiente turno y los diagnósticos no publicados permanecen en `db.diagnostic` para continuar la reparación. PresetAgent lee la documentación incluida con `api.Storage.getLibrary("manual")` desde `Library`. `api.Outbox.getTask({id})` devuelve la misma referencia de tarea y `api.Outbox.listTasks()` la lista completa. Lee el progreso y los informes con `task.watch()` o `task.readHistory({cursor?,limit?})`; la bandeja de entrada solo entrega notificaciones, no seguimiento paralelo de tareas.

Envía instrucciones posteriores con `api.Communications.sendMessage` e indica el ID del subagente en `to`. Publica en el chat con la operación `chatSend` autorizada actualmente. El parámetro opcional `attachments` de `chatSend` y `sendMessage` es una lista `AssetURL[]` autorizada, por ejemplo `[assetUrl]`, donde cada elemento es un objeto `{type:"asset",href:...}` y concede lectura al destinatario. El cuerpo `text` sigue siendo textual. Usa `assetUrl.href` para un enlace Markdown en el cuerpo.

Crea los archivos directamente en el borrador abierto. Obtén el contenedor con `const container = await api.Storage.getContainer("pluginDraft")` y el PathURL con `const file = await api.ContainerFS.getFile(container, path, {create:true})`. `const url = await api.ContainerFS.open(file, ["read","write"])` devuelve el AssetURL. Después de escribir, ciérralo en `finally` con `await api.ContainerFS.close(url)`. Para eliminar el archivo, pasa el PathURL a `await api.ContainerFS.remove(file)`.

PresetAgent usa el espacio de trabajo compartido del preajuste (`/workspace`) y los Assets autorizados, y puede leer o crear archivos del borrador en el proyecto de complemento activo. Puede guardar descargas como Assets con el Skill `Curl` del anfitrión, o usar `search` y `openUrl` del Skill `Search` con los servicios configurados y el navegador local como alternativa.

La primera instalación se limita al preajuste actual. Las actualizaciones mantienen el ámbito configurado. Cuando el usuario pide eliminarlo, `pluginUninstall` quita el complemento instalado y deja el borrador del proyecto editable.

## Retomar proyectos antiguos

Los trabajadores `PluginAgent` antiguos y sus registros solo quedan como historial de lectura: no pueden recibir mensajes, reanudarse, archivarse ni crearse de nuevo, y la antigua plantilla `agent-plugin` también está retirada. Al abrir un escenario o su lista de proyectos de complemento, el anfitrión registra los borradores reconocibles de proyectos antiguos como copias que conservan el código fuente, el nombre de paquete, el material de firma y el registro de despliegue existente, sin modificar el directorio original del trabajador. PresetAgent busca las entradas con `legacy: true` mediante `PluginDev.projectList()` y abre el borrador que necesita reparar con `projectOpen({id})`.

La ruta de actualización debe funcionar con el complemento de destino completamente desactivado. Revisa primero el código fuente, el nombre de paquete, la firma y el ámbito del proyecto original; mantén desactivado el paquete antiguo y nunca ejecutes su entrada antigua para que se migre a sí mismo. Conserva la identidad de paquete y el firmante originales; si falta material de firma, indícalo en lugar de volver a firmar o ampliar permisos. Depura primero con datos aislados y luego verifica los recursos y las entradas referenciados; tras una interrupción, comprueba qué operaciones ya tuvieron efecto antes de continuar. Consulta [actualizar complementos antiguos](packaging.md#actualizar-complementos-antiguos).
