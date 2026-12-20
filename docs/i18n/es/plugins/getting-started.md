<a id="topic-1"></a>

# Empezar a desarrollar complementos

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · **Español** · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Primer borrador a cargo de PluginAgent

Si la tarea consiste en que un personaje informe del estado de guardia, verifica primero una llamada. La entrada « Relevo completado » debe devolver «Relevo completado». Consulta el contrato, edita el código y prueba esa operación.

1. **Consulta el contrato.** Activa `Library` y abre `api.Storage.getLibrary("manual")` en el siguiente `exec`. Lee los temas necesarios en el almacén `topics`, por ejemplo `schema`, `state` o `development`.
2. **Abre el código fuente asignado.** `PluginDev` + `Assets` + `Library`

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

6. **Verifica la instalación.** Cierra los accesos del proyecto con `api.ContainerFS.close(url)`. `await (await api.Skills.open("PluginDev")).pluginDebug({})` verifica compilación, manifiesto, documentación y carga de la entrada. Tras publicar, abre `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` desde un plugin autorizado. Llama a `report` en el Stub con una entrada válida y con espacios en blanco. Comprueba que un plugin con otro certificado no puede descubrir ni llamar al Skill. Consulta [empaquetado y despliegue](packaging.md).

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

## Delegar el desarrollo en un preajuste

PresetAgent invoca `subagentSpawn` en `Subagents`. El parámetro obligatorio `template` es el Asset URL de una plantilla SQLite Library. Los agentes integrados usan los mismos registros. El rol determina los permisos, que el nombre o las instrucciones no amplían. Copilot usa el rol `copilot`. Declara en `agentTemplates` los Assets públicos `application/vnd.sqlite3` de tu paquete. En `template/root` incluye `role`, `name` e `instructions`. La plantilla de desarrollo es `minirp://assets/minirp.base/agent-plugin`.

Toda operación que lleve tiempo debe ofrecer una Promise para el resultado final. Por defecto, resuélvela al terminar y recházala si falla o se cancela. Si una tarea en segundo plano devuelve un acuse de inicio, ofrece también un método de espera por ID de tarea. Documenta la cancelación, las esperas repetidas y las tareas ya terminadas. Usa los Hooks de progreso para mostrar avances sin exigir consultas periódicas al agente.

Espera las promesas en el mismo `exec`. Usa `Promise.all` para tareas independientes. Tras activar `Subagents`, pasa el `run` de `subagentSpawn` a `watchRun({run})`. El Flow reproduce el informe final si ya existe, también al reabrir la misma sesión, y después termina. Terminar la lectura libera el lector. Usa `cancelRun({run})` para cancelar la tarea. Los mensajes ordinarios pueden llegar por separado.

```js
const workers = await api.Skills.open("Subagents")
const { run } = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-plugin"},
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const update of workers.watchRun({run})) {
  if (update.status !== "running") return update
}
```

PresetAgent obtiene el contenedor con `api.Storage.getContainer("preset")`. Consulta `catalog/root` de `catalog.library` y escribe la URL elegida en `agentTemplates[role]` del registro `preset/root` de `preset.library`. Cuando editas `template/root` de `templates/<role>.library`, el anfitrión guarda una copia en el preajuste actual. Ambos agentes usan `api.Storage.getLibrary("manual")` en `Library`. El agente principal puede recibir el informe final en su bandeja de entrada mediante `api.Communications.subscribeFlow({flow: workers.watchRun({run})})`.

Envía instrucciones posteriores con `api.Communications.sendMessage` e indica el ID del subagente en `to`. Publica en el chat con la operación `chatSend` autorizada actualmente. El parámetro opcional `attachments` de `chatSend` y `sendMessage` es una lista `AssetURL[]` autorizada, por ejemplo `[assetUrl]`, donde cada elemento es un objeto `{type:"asset",href:...}` y concede lectura al destinatario. El cuerpo `text` sigue siendo textual. Usa `assetUrl.href` para un enlace Markdown en el cuerpo.

Para añadir un archivo, usa `api.Storage.getContainer("session") → api.ContainerFS.getFile(root, path, {create:true}) → api.ContainerFS.open(file, ["read","write"])` y luego `api.ContainerFS.getFile(container,path,{create:true}) → api.ContainerFS.open(file,["read","write"]) → (await api.Assets.openRead(source)).body.pipeTo(await api.Assets.openWrite(url))`. Abre el PathURL con `api.ContainerFS.open(file,["read","write"])` y cierra el AssetURL con `api.ContainerFS.close(url)`. `api.ContainerFS.remove(file)` retira el archivo del borrador y conserva el Asset de origen.

Los agentes del mismo preajuste comparten Asset URLs y `/workspace`. PresetAgent puede leer los Assets recibidos y pedir cambios. PluginAgent los implementa y los vuelve a probar. Guarda descargas con `Curl` o usa `realSearch` y `openUrl` del Skill `SearchFull` con los servicios configurados y el navegador local como alternativa.

La primera instalación se limita al preajuste actual. Las actualizaciones mantienen el ámbito configurado. `pluginUninstall` elimina la copia instalada y deja el borrador editable.
