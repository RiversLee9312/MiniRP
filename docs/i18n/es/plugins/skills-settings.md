<a id="topic-1"></a>

# Habilidades y ajustes

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · **Español** · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

```js
return (await api.Skills.list()).map(({url, active}) => ({url, active}))
```

Pasa la URL de `api.Skills.list()` en el array `names` de la herramienta del modelo. Los manejadores de plugins usan el objeto `api` recibido en cada llamada y abren los Skills autorizados directamente con `api.Skills.open(url)`. En ambos contextos, `api.Skills.inspect(url)` devuelve por nombre las Actions y los Hooks autorizados. Las Actions describen parámetros y resultados. Los Hooks describen el tipo de estado y la URL de suscripción. Lee el campo Hook del Stub vinculado con `current()`, `next()` o un adaptador Flow. La documentación compartida contiene los miembros que el llamador puede leer.

Una propiedad directa inequívoca como `api.Ripgrep` referencia el mismo Stub que `await api.Skills.open("Ripgrep")` o la SkillURL correspondiente. Si el Skill tiene servicio, `api.Actions.stub(service)` devuelve ese Stub. Usa la SkillURL completa si coinciden los nombres cortos.

El campo `kind` de la reflexión describe cómo se invoca un miembro. Los Action RPC ordinarios devuelven una Promise, los Action de flujo devuelven un AsyncIterable y los miembros declarados StateFlow o SharedFlow siguen su contrato Flow correspondiente. Un Action estándar también puede devolver un Flow: su tipo de resultado registra `format: "action-flow"` y `resultFlow`, y los scripts reciben un StateFlow o SharedFlow vinculado a la ejecución actual; un AsyncIterable ordinario no es un Flow. Un Action estándar también puede usar el contrato Task unificado: `Task<Controller>` o `ValueTask<Controller, State>`; todas las tareas ofrecen `task.controller.cancel()`, y solo las tareas con estado ofrecen `task.watch()` y `task.readHistory({cursor?,limit?})`. `kind` es un tipo de tarea registrado y abierto. Las únicas operaciones públicas de Outbox son `api.Outbox.listTasks()` y `api.Outbox.getTask({id})`: `listTasks()` devuelve el `Task[]` completo, incluidas las tareas registradas por extensiones, y `getTask({id})` devuelve la misma referencia de Task invocable sin incrustar estado ni matrices de historial. Los `items` del historial y el `SharedFlow` exponen el mismo tipo State. Los State genéricos son `ShellOutput`, `ExecOutput` y `SubagentOutput`. `Workspace.startShell()` devuelve `ValueTask<ShellController,ShellOutput>` y ya no expone un `StateFlow`; las antiguas `Communications.outboxStatus`/`cancelCall` y `watchRun`/`cancelRun` de `Subagents` ya no son públicos. Los auxiliares locales del SDK como `Actions.stub` son síncronos. El SDK marca como opcionales las capacidades que dependen del rol, la activación, el proveedor o los permisos. Compruébalas con `Skills.open`, `Skills.inspect` o la existencia del miembro antes de llamar.

Harness y los plugins integrados registran y vinculan las Actions y los Hooks públicos mediante el Skill propietario. La detección, la documentación, la vinculación, el despacho y las suscripciones usan el mismo contrato registrado. Los accesos directos del anfitrión usan el mismo vínculo autorizado. Consulta [Plugins y Skills](foundations.md).

<a id="skill-description"></a>

Los Skills activos por defecto incorporan su `description` a las instrucciones del sistema desde la primera solicitud al modelo. Los Skills visibles e inactivos ofrecen un resumen. Usa la herramienta independiente `activateSkill` para activarlos a partir de la siguiente solicitud.

Explica en una frase en `description` cuándo usar el Skill. Si hace falta, añade una lista breve con estos puntos.

- La secuencia principal de llamadas, con la primera Action y el paso siguiente.
- El comportamiento que más se presta a confusión, como la diferencia entre aceptar una solicitud y completarla.
- Las restricciones que afectan al uso, como el ámbito, los efectos secundarios o los permisos. Usa `important` para un recordatorio crítico.

Indica el AssetURL de la Library pública de documentación en `documentation`. El anfitrión lo incluye con el Skill activo. Documenta cada Action, Hook y propiedad local en `actions/<actionName>`, `hooks/<fieldName>` y `properties/<propertyName>` con `description`, `usage` opcional y `examples`; añade la guía en `documentation/root`. Describe los miembros en JSDoc de TypeScript. Al publicar, el empaquetador rellena los campos de contrato desde el servicio TypeScript y rechaza registros ausentes, extra o que no coincidan.

```json
{
  "name": "Reports",
  "description": "Record a shift handoff.\n- Submit it with report.\n- Read ready for the saved status. It starts empty.",
  "important": "Keep credentials out of reports.",
  "access": {"agents":["chat"]},
  "service": { "type": "action", "href": "minirp://actions/example.reports/reports" },
  "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" }
}
```

En Code Mode del agente, llama a `activateSkill` con `{"names":[{"type":"skill","href":"minirp://skills/example.reports/Reports"}]}`. Lee la entrada que necesites en el siguiente `exec`.

```js
const skill = { type: "skill", href: "minirp://skills/example.reports/Reports" }
const {documentation: url} = await api.Skills.inspect(skill)
await using db = await api.Library.read(url)
return await db.get("actions", "report")
```


[TypeScript → Skill](getting-started.md) · [SDK](README.md)

<a id="topic-3"></a>

## Presentación de trazas de herramientas

Puede ampliar `skills[].display.<method>` con `presentation` para mostrar tarjetas OpenUI de solo lectura en las trazas de Android y WebUI. `arguments` y `result` indican las tarjetas de argumentos y resultado; basta con una. Sus valores corresponden a los identificadores en la sección superior `cards` del mismo manifiesto firmado, el campo `id`. Puede declararlas por separado de las tarjetas de respuestas ordinarias. Omita `state` en las tarjetas de traza.

Por ejemplo, la herramienta `report` declara `"presentation": {"arguments":"report-input", "result":"report-output"}`. Declare las tarjetas correspondientes en el mismo manifiesto.

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` contiene los argumentos o el resultado de esta llamada. Tras analizar el JSON, se pasa como objeto, array, número, booleano, cadena o `null`. Una herramienta que devuelve texto simple proporciona una cadena. En el ejemplo los argumentos incluyen `line` y el resultado `value.line`.
- `$tool` es el nombre completo de herramienta proporcionado por el anfitrión, por ejemplo `report`. `$phase` vale `arguments` o `result`.
- `$title` es el título resuelto en el idioma actual y se puede mostrar directamente. `$locale` es la etiqueta de idioma solicitada o una cadena vacía si no se indicó.
- Declare `labels` en la tarjeta y lea los títulos de campos y ayudas traducidos mediante `$labels.<key>`. Las tarjetas de respuestas ordinarias usan el mismo [contrato de localización](state.md#topic-4).
- Componentes de traza: `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title` y `ToolFacts`. La página de solo lectura deshabilita acciones y la política de seguridad bloquea red, imágenes, Assets y Workers. Las expresiones puras pueden calcular valores visibles. Pase los argumentos y resultados como datos y mantenga fijo el programa OpenUI firmado.
- El modelo recibe las definiciones y valores originales de las herramientas. La traza conserva el texto original de argumentos y resultado para copiarlo. Si no se declaró presentación, la tarjeta no está disponible o no se renderiza, la herramienta falla o se superan los límites, el anfitrión muestra el texto o JSON original.

Pruebe la herramienta desde un chat real. Expanda la traza, compruebe argumentos, resultado y copia de los datos originales. Provoque un error o use una tarjeta imposible de renderizar; el texto original debe seguir legible y copiable. Compruebe campos largos en una ventana estrecha o teléfono. Manifiesto completo en el [ejemplo de estado de la terminal](../../../../examples/room-status/plugin/manifest.jsonl).

`ToolFacts(rows, status, note, more, less)` se usa en trazas de solo lectura. Proporcione hasta 18 campos de forma `{label, value, mono?}`. Los títulos y valores son cadenas de texto simple; `mono` muestra el valor en fuente monoespaciada. El texto se puede seleccionar y los campos largos se expanden por separado. `status` y `note` se ocultan si están vacíos; `more` y `less` dan las etiquetas de expandir y contraer. Use el `$labels` de la tarjeta para traducir estos textos.

<a id="topic-4"></a>

## Ajustes

[`api.Storage.getContainer("plugin")` → `settings.library` → `settings`](state.md) · `settings.changed`

<a id="topic-5"></a>

### Secrets API

Configura el ID, la URL HTTPS de confianza y el método HTTP en los detalles del complemento. Declara secrets, http y cada origen. El host vincula las claves al paquete y al firmante. El complemento no puede leer ni guardar claves ni cambiar el destino. Evita servicios que devuelvan las cabeceras de la solicitud.

```ts
const id = "reports"
const status = await api.Secrets.status({ id })
if (status.authorized) {
  const { status, body } = await api.Secrets.request({ id })
}
```

[OAuth 2.0 Device Authorization Grant](https://www.rfc-editor.org/rfc/rfc8628) · `api.Secrets.authorize({id})` → `{ verificationUri, userCode, interval, expiresIn }` → `await api.Secrets.waitForAuthorization({id})` → `{ authorized: true }` · `api.Secrets.poll({id})` → `{ authorized, interval? }` · [`api.Secrets.refresh({id})`](https://www.rfc-editor.org/rfc/rfc6749#section-6) · [`api.Secrets.revoke({id})`](https://www.rfc-editor.org/rfc/rfc7009)

Los ajustes de búsqueda y recuperación web de Base usan el mismo almacenamiento con el nombre del servicio como identificador. Windows usa DPAPI del usuario actual, Android usa Android Keystore y Linux cifra con una clave del directorio de configuración privado del usuario.

Android y escritorio comparten la declaración `minirp.base` integrada en HarnessCore para grupos, orden de páginas, opciones de recuperación y licencias de código abierto. Los enlaces declarados abren los editores del anfitrión para modelos, proveedores y ajustes específicos de plataforma.

| Nodo `type` | Campos y comportamiento |
| --- | --- |
| `group` | `items` declara nodos hijos bajo el mismo título. |
| `page` | `items` declara una subpágina que se abre por separado. |
| `boolean` | `default` es booleano y se muestra como interruptor. |
| `choice` | `options:[{value,title}]`, de 1 a 20 entradas. `default` puede definir el valor predeterminado. |
| `text` | `default` es una cadena; `multiline:true` activa varias líneas. Máximo de 16 000 caracteres. |
| `link` | `url: {handler:"open-report"}` vincula un controlador registrado en `actions.handlers` del paquete. Al pulsar, el cliente envía el ID del plugin y la clave `key` del ajuste. El host comprueba los permisos antes de ejecutar el controlador. |
| `markdown` | `content` apunta a un identificador de Asset con MIME `text/markdown`; `markdown` también admite texto en línea. Carga limitada a 256 KiB en Android. |
| `openui` | `assetUrl` es un objeto AssetURL para un Asset `text/plain` declarado en el paquete. El host lee el recurso estático o dinámico y muestra OpenUI en la lista. |

Las referencias a los controladores de terceros se quedan en su paquete. El cliente recibe los identificadores necesarios para la interacción. El host publica los enlaces de ajustes integrados como HookURL. Durante la migración, el empaquetador reconoce `icon` y `assetUrl` antiguos de tipo cadena y los enlaces antiguos, y escribe el formato actual en el nuevo manifiesto firmado.

Cada nodo usa un `key` único en todo el paquete y, salvo Markdown, un `title`. Traduzca títulos, descripciones, Markdown en línea y títulos de opciones con la [localización del manifiesto](runtime.md#topic-6). Los mapas de idioma `titles` existentes siguen siendo válidos. Máximo de 50 entradas por grupo y 5 niveles de anidación. Solo los complementos integrados acceden a los vínculos de ajustes internos del anfitrión.

En Android, el campo opcional `icon` muestra un icono, por ejemplo `"icon": {"type":"asset", "href":"minirp://assets/example.minichat.roomstatus/settings-icon"}`. La URL apunta a un recurso PNG, JPEG o WebP declarado en `Assets` del paquete; se admiten Assets privados. Los archivos estáticos y Assets dinámicos pasan por el flujo Asset del anfitrión y la comprobación del ámbito. Android lee hasta 256 KiB.

Los ajustes OpenUI respetan el ámbito y la visibilidad del Asset. El anfitrión proporciona a la tarjeta las cadenas de estado `$appPlatform` y `$appVersion` para mostrar la plataforma y versión de la aplicación.
