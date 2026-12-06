<a id="topic-1"></a>

# Empezar a desarrollar complementos

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · **Español** · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Primer borrador a cargo de PluginAgent

Ante un encargo como «permitir a los personajes informar del estado de guardia», elija primero un resultado observable: introducir «relevo completado» debe mostrar ese texto en la tarjeta. Consulte la documentación, edite el código y pruebe esa operación concreta. Si duda de un campo o comportamiento, lea el fragmento original y pruebe una entrada.

1. **Consultar el contrato.** Llame a `activate_skill({"name":"plugin-docs"})`. Desde la siguiente solicitud al modelo estará disponible `plugin_docs`. Busque, por ejemplo, campos del manifiesto con `{"topic":"schema","query":"stateEntries","length":1000}` y actualizaciones de estado con `{"topic":"state","query":"state.set","length":1000}`. Use el `next_offset` devuelto como `offset` de la siguiente lectura. Para continuar, conserve `topic` y omita `query`. `found:false` indica que no se encontró el texto; cambie de campo o de tema.
2. **Abrir el código asignado.** Active `plugin-dev` y llame a `plugin_file_list({})`. El borrador ya contiene `manifest.json` y `index.js`. El resultado indica una Asset URL por ruta del paquete. Active `assets` y lea el archivo con `grep` pasando `url` tal cual, `pattern:"^"` y un `limit` pequeño. Use después `text_edit` para sustituir el `old_string` leído por `new_string`. Conserve `id`, `packageName` y `presetId` asignados por el anfitrión. Cada depuración y publicación lee la última versión de los Asset vinculados.
3. **Probar una Action.** Es un manejador identificado por una URL. Incorpore los dos campos de manifiesto siguientes al `manifest.json` del borrador conservando los campos de identidad y entrada. Sustituya `<packageName>` por el nombre del paquete del proyecto. `agents` autoriza a ChatAgent a activar la habilidad y `parameters` describe los argumentos de la herramienta.

   ```json
   {
     "actions": { "handlers": { "report": "report" } },
     "skills": [{
       "name": "duty",
       "description": "报告值班状态",
       "agents": ["chat"],
       "tools": [{
         "name": "report",
         "description": "提交一条值班状态",
         "parameters": {
           "type": "object",
           "properties": { "line": { "type": "string" } },
           "required": ["line"]
         },
         "handler": "minirp://actions/<packageName>/hooks/report"
       }]
     }]
   }
   ```

   En el `index.js` del borrador nuevo, añada el manejador tras el `globalThis.handlers = {};` existente.

   ```js
   globalThis.handlers.report = function (event) {
       const line = String(event.arguments?.line ?? "").trim();
       if (!line) throw new Error("请填写值班状态");
       return { line };
   };
   ```

   Active `plugin-dev` y llame a `plugin_debug`. En la URL siguiente sustituya `<packageName>` por el nombre del paquete que acaba de leer; `report` corresponde a la clave del manifiesto.

   ```json
   {
     "handler": "minirp://actions/<packageName>/hooks/report",
     "event": { "arguments": { "line": " 已交班 " } }
   }
   ```

   El resultado esperado es `{"ok":true,"result":{"line":"已交班"}}`. Cambie la entrada por un espacio: debería aparecer «请填写值班状态» (introduzca el estado de guardia). Corrija según el resultado o el error y vuelva a probar la misma entrada. Con solo `{}`, la herramienta se limita a cargar el script. Para el contrato de llamada en un chat real, consulte `topic:"api", query:"skill.tool"`.
4. **Conectar la función real.** Ahora el ejemplo debe guardar el estado y mostrar una tarjeta. Consulte `topic:"automation", query:"声明状态和卡片"` para las declaraciones y el renderizado. Localice los componentes con `plugin_card_catalog` y pase a `plugin_card_preview` en Android el `id` de la tarjeta, el `handler` y el `event` de prueba. Compruebe que el texto contiene el valor guardado. Si hay interacción, reproduzca un paso con el nombre del control devuelto y verifique los argumentos y el resultado. Véase [depurar tarjetas en el borrador](automation.md#topic-4).
5. **Repetir las pruebas tras desplegar.** Si el encargo incluye despliegue, pase a `plugin_publish` los `handler` y `event` probados, además de `expected_result_json: "{\"line\":\"已交班\"}"`. El anfitrión comprueba con la misma entrada el borrador firmado y la versión instalada. Revise el `verification` devuelto, la activación y el ámbito, y pruebe desde el punto de entrada real. Indique a PresetAgent el personaje o pantalla, la entrada y el resultado esperado. Véase [verificar el complemento desplegado](packaging.md#topic-6).

<a id="topic-3"></a>

### Consultar la documentación integrada según la tarea

- `development` incluye esta guía, el empaquetado, la instalación y la depuración. En `api` busque por nombre de método o evento sus permisos, parámetros y resultados. `schema` es el JSON Schema del manifiesto distribuido con el anfitrión.
- En `assets`, busque `query:"## Assets"` para consultar declaraciones de recursos, permisos y métodos de lectura.
- `state` explica ámbitos, revisiones y tarjetas. `automation` conecta varios agentes mediante habilidades, eventos, estados y tarjetas, e incluye la vista previa en Android.
- Si los argumentos o resultados estructurados se prestan a una presentación visual, consulte `topic:"api", query:"工具轨迹展示"` para declarar tarjetas de solo lectura y probar la alternativa de datos sin procesar.
- `preset` explica los roles, la búsqueda y los flujos del escenario. Para las salas de elenco o la búsqueda delegada, consulte `rooms` o `search` respectivamente.

<a id="topic-4"></a>

## JavaScript en varios archivos

En `manifest.json`, establezca `"entry": "index.mjs"` e importe los archivos del paquete por ruta relativa. El ejemplo declara en `actions.handlers` la asociación `"report": "report"` y la entrada registra la función homónima en `globalThis.handlers`.

`index.mjs`

```javascript
import { formatStatus } from "./lib/status.js";

globalThis.handlers = {
    report(event) {
        return formatStatus(event.arguments?.line);
    },
};
```

`lib/status.js`

```javascript
export function formatStatus(line) {
    return { line: String(line ?? "").trim() };
}
```

PluginAgent crea ambos archivos con `create_asset`, elige `text/javascript` y usa `plugin_file_add` para vincularlos a `index.mjs` y `lib/status.js` respectivamente. Tras modificar la entrada del manifiesto, llame a `plugin_debug` con `handler: "minirp://actions/<packageName>/hooks/report"` y `event: {"arguments":{"line":" 已交班 "}}` y compruebe que el `line` devuelto vale `已交班`. Al migrar un borrador antiguo, desvincule la entrada anterior solo después de verificar la nueva. Tras publicar, compruebe `verification` con la misma entrada.

Las rutas son relativas al archivo que contiene `import`. Use `./` o `../`, respete las mayúsculas y especifique la extensión `.js` o `.mjs`. Incluya todos los módulos en el mismo paquete firmado. Para versiones antiguas de MiniRP, siga publicando una entrada `.js` de un solo archivo.

<a id="topic-5"></a>

## Desarrollar un complemento en local

La firma y el empaquetado requieren [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0) en la versión indicada en [global.json](../../../../global.json). Para JavaScript puro basta con un editor y el SDK. Para TypeScript o módulos externos, instale también [Node.js LTS](https://nodejs.org/) y el empaquetador que prefiera. En Android, los complementos requieren Android 10 o posterior. La edición interactiva de escritorio usa el mismo contrato de API V8.

Active la comprobación de tipos JavaScript en el editor o añada el [SDK JavaScript](../../../../sdk/javascript/) como dependencia del espacio de trabajo. Ofrece declaraciones TypeScript, utilidades de URL, [utilidades de localización en ejecución](runtime.md#topic-7) y el esquema del manifiesto. Distribuya el manifiesto, la entrada, los módulos internos y los recursos declarados. Mantenga TypeScript, la configuración npm y los directorios de dependencias fuera del paquete.

<a id="topic-6"></a>

## Partir de un ejemplo

El [ejemplo Stream assets](../../../../examples/stream-assets/plugin/) incluye una entrada lista para empaquetar, recursos dinámicos, orígenes de eventos, un suscriptor y una página de ajustes basada en recursos. La entrada registra funciones en el objeto global. El anfitrión resuelve la declaración mediante la Actions URL y llama a la función con el nombre exportado vinculado.

    globalThis.handlers = {
        async run(event, api) {
            const resource = await api.assets.open(api.assets.url("sample"));
            let size = 0;
            for await (const chunk of resource.body) size += chunk.byteLength;
            return { size };
        }
    };

Para verificar tipos estáticamente con el SDK, ponga el siguiente JSDoc al principio del archivo. Adapte la ruta relativa al SDK que usa su proyecto.

    /** @typedef {import("../../../sdk/javascript/index.js").MiniRPApi} MiniRPApi */
    /** @type {import("../../../sdk/javascript/index.js").Handler} */
    async function run(event, api) {
        return { chat: api.environment.chat ?? null };
    }
    globalThis.handlers = { run };

Para empaquetar TypeScript o dependencias npm, elija ECMAScript 2022 y salida IIFE, y asigne la entrada a `globalThis.handlers`. Por ejemplo, ejecute el comando siguiente en el directorio del complemento tras instalar esbuild.

    npx esbuild src/index.ts --bundle --format=iife --target=es2022 --outfile=plugin/index.js

El anfitrión solo carga la entrada JavaScript del manifiesto. Para modelos, red, archivos o persistencia del anfitrión, use los puntos de entrada de la [API de complementos](README.md).

<a id="topic-7"></a>

## Delegar el desarrollo desde un escenario

En la conversación del escenario, describa desde dónde quiere usar el complemento, qué debería ver y si desea desplegarlo. PresetAgent usa `subagent` para delegar, seguir proyectos existentes, esperar resultados y archivar. Cada proyecto tiene su PluginAgent, que consulta documentación, edita código, depura y despliega. Las fuentes, la identidad de firma, el chat y la memoria persisten con el escenario y pueden recuperarse de su partida guardada. Para consultar los roles del escenario, la búsqueda o las salas de elenco, PresetAgent puede activar `preset-docs` y llamar a `preset_docs`.

`subagent_wait` devuelve el estado en ese instante. Si PluginAgent termina o falla más tarde, el resultado o error se entrega como mensaje del sistema al PresetAgent del escenario. Durante un turno activo, la notificación interrumpe la generación mediante steer y continúa el mismo turno. Si ya terminó, el escenario actual inicia otro turno automáticamente. Si se abrió otro escenario, la notificación espera hasta que se vuelva al original. Se deduplican los resultados ya devueltos por `subagent_wait` y procesados.

Tras una interrupción prolongada de la conexión al modelo, la tarea pasa a `interrupted`. Al restablecerse la conexión, PresetAgent puede usar `subagent_send` para enviar instrucciones al mismo identificador de PluginAgent. Se conservan el borrador, la sesión y el registro de herramientas ya ejecutadas.

Para añadir un archivo, active `assets` y use `create_asset` para escribir contenido nuevo con `text` o `source_url` para copiar un recurso existente. Use después `plugin_file_add` para asociar el `url` devuelto a la ruta relativa `path` del paquete. Así puede convertir un recurso temporal en archivo persistente. Para desvincular un archivo, use `plugin_file_remove` pasando `url` y `path`. El Asset original se conserva.

PresetAgent y PluginAgent de un escenario pueden intercambiar Asset URL y comparten el `/workspace` del contenedor. PresetAgent puede consultar en modo de solo lectura un Asset de borrador recibido y proponer ajustes según el uso real. El PluginAgent original actualiza los archivos vinculados al proyecto y repite las pruebas. Con la habilidad `curl` del anfitrión, PluginAgent guarda descargas como Asset; con `search` llama a `search` y `open_url` para usar los servicios de búsqueda y recuperación configurados y la alternativa del navegador local.

El primer despliegue limita el ámbito al escenario actual. Las actualizaciones conservan el ámbito configurado. Si el encargo solicita desinstalar, `plugin_uninstall` retira el complemento instalado y el borrador del proyecto sigue siendo editable.

## Desarrollo con el SDK incluido

En la aplicación, usa `plugin-dev` para editar, depurar y publicar plugins JavaScript. El tema `sdk` de `plugin_docs` contiene las declaraciones de tipos, las funciones auxiliares y el esquema del manifiesto. Vincula `minirp://assets/minirp.library/sdk-runtime` a `lib/minirp-sdk.mjs` con `plugin_file_add` e impórtalo desde la entrada `.mjs`. Para comprobar los tipos en el contenedor, copia los archivos del SDK al directorio de desarrollo con `export_asset`.
