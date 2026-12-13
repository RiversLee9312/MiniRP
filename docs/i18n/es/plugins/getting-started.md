<a id="topic-1"></a>

# Empezar a desarrollar complementos

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · **Español** · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Primer borrador a cargo de PluginAgent

Si la tarea consiste en que un personaje informe del estado de guardia, verifica primero una llamada. La entrada « Relevo completado » debe devolver «Relevo completado». Consulta el contrato, edita el código y prueba esa operación.

1. **Consultar el contrato.** Activa `library`. En la siguiente solicitud, usa `exec` para llamar a `skills.library.read_manual`. Usa, por ejemplo, `{"topic":"schema","query":"stateEntries","length":1000}` y actualizaciones de estado con `{"topic":"state","query":"state.library","length":1000}`. Use el `next_offset` devuelto como `offset` de la siguiente lectura. Para continuar, conserve `topic` y omita `query`. `found:false` indica que no se encontró el texto; cambie de campo o de tema.
2. **Abre el código fuente asignado.** `plugin-dev` + `assets` + `library`

   ```js
   const container = await skills["plugin-dev"].getContainer({})
   const fs = skills.containerFS
   const { files } = await fs.entries({container})
   const file = await fs.getFile({container, path:"manifest.library"})
   const url = await fs.open({file})
   const {results:[manifest]} = await skills.library.transaction({url, store:"manifest", operations:[{op:"get",key:"root"}]})
   await fs.close({url})
   return {files,manifest}
   ```

3. **Escribe el servicio.** Declara la interfaz en `index.ts`, documenta cada método con JSDoc y registra la implementación.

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

4. **Escribe la guía.** Crea el archivo con `containerFS.getFile({container,path:"guide.library",create:true})`, ábrelo y pasa su AssetURL a la siguiente transacción. Crea el almacén únicamente en un archivo nuevo. Edita con `readwrite` y `put` y cierra el acceso al terminar.

   ```js
   await skills.library.transaction({
       url, store:"documentation", mode:"versionchange", version:1,
       operations:[{op:"createStore"}, {op:"put", key:"root", value:{
           body:"Usa report para enviar una línea de estado. Por ejemplo, {line:' Relevo completado '} devuelve {line:'Relevo completado'}."
       }}]
   })
   ```

5. **Declara la exportación y el acceso.** Integra los campos en `manifest/root`, conservando la identidad y el punto de entrada. Sustituye `example.duty` por el `packageName` del borrador. El ejemplo permite plugins firmados con el mismo certificado. Para permitir ChatAgent, añade `"agents":["chat"]` a `access`.

   ```json
   {
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"Envía el estado de guardia.",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["same-signer"]}
     }]
   }
   ```

6. **Verifica la instalación.** Cierra los accesos del proyecto con `skills.containerFS.close({container,path:"."})`. `plugin_debug({})` verifica compilación, manifiesto, documentación y carga de la entrada. Tras publicar, abre `api.skills.open<Reports>("minirp://skills/example.duty/duty")` desde un plugin autorizado. Llama a `report` en el Stub con una entrada válida y con espacios en blanco. Comprueba que un plugin con otro certificado no puede descubrir ni llamar al Skill. Consulta [empaquetado y despliegue](packaging.md).

<a id="topic-3"></a>

## Consultar la referencia incluida

Consulta el tema `skills` de `read_manual` para [exportaciones y acceso](foundations.md) y el [índice de Skills integrados](host-skills.md). `schema` ofrece el esquema del manifiesto, `sdk-types` las declaraciones TypeScript y `sdk` los auxiliares incluidos. Busca las firmas y tipos de métodos en la Library de cada Skill.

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

PresetAgent invoca `subagent_spawn` en `subagents`. El parámetro obligatorio `template` es el Asset URL de una plantilla SQLite Library. Los agentes integrados usan los mismos registros. El rol determina los permisos, que el nombre o las instrucciones no amplían. Copilot usa el rol `copilot`. Declara en `agentTemplates` los Assets públicos `application/vnd.sqlite3` de tu paquete. En `template/root` incluye `role`, `name` e `instructions`. La plantilla de desarrollo es `minirp://assets/minirp.base/agent-plugin`.

PresetAgent obtiene el contenedor con `skills["preset-editing"].getContainer({})`. Consulta `catalog/root` de `catalog.library` y escribe la URL elegida en `agentTemplates[role]` del registro `preset/root` de `preset.library`. Cuando editas `template/root` de `templates/<role>.library`, el anfitrión guarda una copia en el preajuste actual. Ambos agentes usan `read_manual` en `library`. El agente principal recibe el informe en su bandeja de entrada.

Usa `send_message` con el ID del subagente como `to` para instrucciones posteriores. Publica mensajes con `chat_send`. `attachments` acepta Asset URLs autorizados y concede lectura al destinatario.

Para añadir un archivo, usa `create_asset` y luego `skills.containerFS.getFile({container,path,create:true,source})`. Abre el FileURL con `open({file})` y cierra el AssetURL con `close({url})`. `remove({file})` retira el archivo del borrador y conserva el Asset de origen.

Los agentes del mismo preajuste comparten Asset URLs y `/workspace`. PresetAgent puede leer los Assets recibidos y pedir cambios. PluginAgent los implementa y los vuelve a probar. Guarda descargas con `curl` o usa `search` y `open_url` del Skill `search` con los servicios configurados y el navegador local como alternativa.

La primera instalación se limita al preajuste actual. Las actualizaciones mantienen el ámbito configurado. `plugin_uninstall` elimina la copia instalada y deja el borrador editable.
