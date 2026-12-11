<a id="topic-1"></a>

# Habilidades y ajustes

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · [繁體中文](../../zh-TW/plugins/skills-settings.md) · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · **Español** · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

Una habilidad declara `{name, title?, description, agents, instructions?, tools?, hooks?}`. Puede ofrecer varias herramientas o solo instrucciones. Cada herramienta figura en `tools` de su habilidad. `agents` puede incluir `chat`, `env`, `preset`, `search`, `fetch` y `temporary`. El complemento base integrado también ofrece habilidades al rol `plugin`. Una herramienta declara `{name, title?, description, parameters, handler, returnType?, presentation?}`: `parameters` es un JSON Schema con `type:"object"` en el nivel superior y `handler` es una Hook URL del paquete. El modelo ve el nombre `plugin_<id>_<name>`, de hasta 64 caracteres. Los nombres de herramientas son únicos en todo el complemento.

Las habilidades y herramientas aceptan un `title` visible para el usuario. En `i18n.locales` traduzca los títulos con `/skills/0/title` o `/skills/0/tools/0/title`. Las llamadas del modelo, las Actions y los archivos siguen usando el `name` estable.

El agente ve primero las descripciones. Tras activar una habilidad con `activate_skill`, sus herramientas están disponibles en la siguiente solicitud. Al invocar una herramienta, el anfitrión llama a la Action declarada y proporciona `event.name = "skill.tool"` junto con `skill`, `tool` y `arguments`. Un complemento también puede llamar a la misma Action URL con `actions.invoke`. En ese caso, el manejador recibe un evento `actions.invoke` con autorización normal de Actions. `skills[].hooks` puede vincular `skill.activated`, `turn.started`, `turn.finished`, `tool.started` y `tool.finished`. Todos los valores de callback son Actions Hook URL del paquete.

Code Mode está activo por defecto. El mensaje de sistema incluye las instrucciones y `exec` ejecuta JavaScript en un entorno V8 nuevo desde la primera solicitud. Llama a `activate_skill({names: ["skill-id"]})` para cargar las instrucciones de varias habilidades y usar sus herramientas en `exec` desde la siguiente solicitud. `skills[skillId][toolName](args)` e `inspect_skill(skillId)` devuelven promesas. La biblioteca integrada de Code Mode contiene la guía completa.

`returnType` vale `"json"` por defecto. Con `"asset-url"`, el manejador devuelve directamente una Asset URL como cadena o un array de cadenas, por ejemplo `return [api.assets.url("report"), api.assets.url("cover")]`. El anfitrión comprueba el acceso del complemento a cada recurso, autoriza a la sesión del agente que llamó a la herramienta y en cada lectura vuelve a verificar firma, visibilidad y ámbito del escenario.

Los adjuntos y los recursos devueltos por herramientas llegan al agente por Asset URL. La URI de un adjunto tiene la forma `minirp://assets/minirp.attachments/<id>`. El modelo puede activar `assets` o pasar la URL tal cual a herramientas de otras habilidades. La herramienta receptora lee el recurso recibido con `api.assets.open(url)` o `api.assets.read(url)`. La autorización para adjuntos del espacio de trabajo y recursos reenviados por el agente se limita a esa llamada. Una herramienta puede declarar `returnType: "asset-url"` y devolver al mismo agente una URL que ya recibió.

El anfitrión ofrece herramientas según las capacidades de la sesión. Las que devuelven Asset URL aparecen en sesiones autorizadas a leerlas. Las que generan tarjetas aparecen en sesiones Chat, Env y Preset que pueden mostrarlas. Al invocarlas se comprueba que el complemento siga instalado y disponible para el escenario actual.

- `view_url_metadata` consulta el nombre del paquete, identificador del recurso, origen, tipo MIME, tamaño conocido en bytes y posibilidad de observar cambios.
- `watch_asset({url})` suscribe la sesión a un Asset que puede leer y que declara `listenable: true`. La herramienta devuelve el origen de eventos declarado. Cancele la suscripción con `unwatch_asset({url})`.
- `grep` busca en el texto original o en el extraído por el manejador de adjuntos. `pattern` usa por defecto la sintaxis de expresiones regulares de ripgrep; `literal: true` busca texto literal. Los resultados indican líneas, columnas y contexto. `from_line` empieza en 1; continúe con `next_line`.
- `raw_grep` busca bytes sin procesar. Cada línea muestra hasta 32 bytes separados por espacios y agrupados de ocho en ocho con ` | `. Las expresiones regulares se aplican a una sola línea HEX visible. `literal: true` interpreta entradas como `50 4B 03 04` como bytes contiguos, incluso entre líneas o bloques del flujo. `from_offset`, `next_offset` y `match_offset` se cuentan en bytes originales desde 0.
- `view_image` muestra imágenes; `view_video` y `view_audio` permiten examinar audio y vídeo completos. El vídeo completo se envía por la entrada multimedia de Gemini.
- `view_video_frame` extrae un fotograma con `start_ms`. `view_video_audio_clip` extrae la pista de audio usando `start_ms` y `duration_ms`: por defecto 10 segundos desde el inicio, hasta 30 por llamada. `view_pdf_page` renderiza la `page` indicada; las páginas empiezan en 1.
- `view_pdf_metadata`, `view_image_metadata` y `view_video_metadata` consultan respectivamente propiedades de PDF, imágenes y vídeos. Los campos dependen de la plataforma y de los atributos disponibles en el archivo.

Ambas herramientas de búsqueda aceptan `context` para obtener hasta cinco líneas anteriores y posteriores. `limit` vale por defecto 20 líneas coincidentes; también se aplica un límite de longitud de salida. Use `pattern: "^"` para recorrer texto o HEX de forma continua.

El lado mayor de imágenes, fotogramas, páginas PDF y capturas de tarjetas OpenUI se limita a 4096 píxeles. Las herramientas aceptan la región opcional `viewport: {x, y, width, height}` desde la esquina superior izquierda del original. Use píxeles originales en imágenes, fotogramas y tarjetas, y puntos de página en PDF. Primero se recorta o renderiza la región y luego se limita el tamaño. `source_width` y `source_height` indican los límites antes del recorte. La vista previa de una página PDF completa mantiene 1400 píxeles; una región puede alcanzar 4096. Las capturas normales de tarjetas mantienen el menor tamaño de vista previa.

`assets` modifica los Asset escribibles autorizados para la sesión. Un complemento de terceros declara `writable: true` en el manifiesto firmado; la edición se aplica a la copia del recurso del escenario actual. Editar un Asset de investigación actualiza la versión de la rama actual.

Todas las sesiones con `assets` pueden suscribirse, incluidas las temporales. Las suscripciones se guardan por sesión. Los cambios siguen los [eventos de cambio de Asset](actions-assets.md#topic-5) y se notifican antes de la siguiente solicitud al modelo. Si hay varios cambios entre solicitudes, se notifica el más reciente. El anfitrión comprueba permisos y ámbito al entregar. Una sesión inactiva recibe la notificación en la próxima solicitud.

`search` ofrece `search` y `open_url` a ChatAgent con búsqueda delegada activa y a EnvAgent, PresetAgent y PluginAgent. `search-full` ofrece además `real_search`, `real_fetch`, `virtual_search`, `cache_page` y `cache_search_results` a ChatAgent sin delegación, a SearchAgent y a BrowserAgent. Solo se asigna una de las dos habilidades por turno. SearchAgent envía los resultados al llamante con `search-workflow`. Un ChatAgent que busca por sí mismo puede guardarlos en caché y continuar su respuesta.

BrowserAgent usa `browser` para navegar, consultar el árbol de accesibilidad, operar la página y recopilar Markdown. Las tareas de recuperación usan `browser-fetch-workflow` y su `finish_fetch`; las de páginas de resultados usan `browser-search-workflow` y su `finish_search`. Ambos flujos ofrecen `fail_request`.

Las sesiones persistentes también pueden gestionar sus archivos al activar `assets`. Con `create_asset` indique el nombre y opcionalmente el tipo MIME para crear un archivo escribible a partir de texto UTF-8, una Asset URL autorizada o contenido vacío. Gestione los archivos con `list_assets`, `rename_asset` y `delete_asset`; reescriba el contenido con `text_edit`, `bin_patch` o `container.import_asset`. En una respuesta, `[下载报告](minirp://assets/minirp.agent/<uuid>)` permite compartir la URL real devuelta al crear. El enlace conserva el nombre y la versión del archivo en el momento de publicación.

`text_edit` sustituye exactamente `old_string`. Si el contenido se repite, facilite más contexto o indique `replace_all` explícitamente. `bin_patch` comprueba en la posición `offset` el valor `old_hex` antes de escribir `new_hex`, con los espacios del formato `raw_grep` y sus grupos `|`. Las versiones correspondientes de ambos tipos de Asset escribibles se recuperan con la partida.

Todas las herramientas de consulta aceptan `url`. Los modelos compatibles reciben el contenido multimedia; el `sample_url` devuelto puede usarse en otras herramientas. El anfitrión respeta las modalidades de entrada declaradas y los límites del protocolo. Si el modelo no las publica, usa los tipos del protocolo. Android muestrea con componentes del sistema; el escritorio usa Poppler (`pdftoppm`, `pdfinfo`) y FFmpeg (`ffmpeg`, `ffprobe`) en PATH para muestrear y leer metadatos.

Si el modelo actual no admite imágenes o audio y hay un modelo de descripción correspondiente seleccionado en los ajustes, la herramienta devuelve `source_url` y el texto `description`.

<a id="topic-3"></a>

## Presentación de trazas de herramientas

Puede ampliar `skills[].tools[]` con `presentation` para mostrar tarjetas OpenUI de solo lectura en las trazas de Android y WebUI. `arguments` y `result` indican las tarjetas de argumentos y resultado; basta con una. Sus valores corresponden a los identificadores en la sección superior `cards` del mismo manifiesto firmado, el campo `id`. Puede declararlas por separado de las tarjetas de respuestas ordinarias. Omita `state` en las tarjetas de traza.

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
- `$tool` es el nombre completo de herramienta proporcionado por el anfitrión, por ejemplo `plugin_room-status_report`. `$phase` vale `arguments` o `result`.
- `$title` es el título resuelto en el idioma actual y se puede mostrar directamente. `$locale` es la etiqueta de idioma solicitada o una cadena vacía si no se indicó.
- Declare `labels` en la tarjeta y lea los títulos de campos y ayudas traducidos mediante `$labels.<key>`. Las tarjetas de respuestas ordinarias usan el mismo [contrato de localización](state.md#topic-4).
- Componentes de traza: `Badge`, `Card`, `Chart`, `Col`, `Divider`, `Row`, `Table`, `Text`, `Title` y `ToolFacts`. La página de solo lectura deshabilita acciones y la política de seguridad bloquea red, imágenes, Assets y Workers. Las expresiones puras pueden calcular valores visibles. Pase los argumentos y resultados como datos y mantenga fijo el programa OpenUI firmado.
- El modelo recibe las definiciones y valores originales de las herramientas. La traza conserva el texto original de argumentos y resultado para copiarlo. Si no se declaró presentación, la tarjeta no está disponible o no se renderiza, la herramienta falla o se superan los límites, el anfitrión muestra el texto o JSON original.

Pruebe la herramienta desde un chat real. Expanda la traza, compruebe argumentos, resultado y copia de los datos originales. Provoque un error o use una tarjeta imposible de renderizar; el texto original debe seguir legible y copiable. Compruebe campos largos en una ventana estrecha o teléfono. Manifiesto completo en el [ejemplo de estado de la terminal](../../../../examples/room-status/plugin/manifest.json).

`ToolFacts(rows, status, note, more, less)` se usa en trazas de solo lectura. Proporcione hasta 18 campos de forma `{label, value, mono?}`. Los títulos y valores son cadenas de texto simple; `mono` muestra el valor en fuente monoespaciada. El texto se puede seleccionar y los campos largos se expanden por separado. `status` y `note` se ocultan si están vacíos; `more` y `less` dan las etiquetas de expandir y contraer. Use el `$labels` de la tarjeta para traducir estos textos.

<a id="topic-4"></a>

## Ajustes

`settings.get({key})` requiere el permiso `settings`. Lee un nodo declarado del paquete que admite valor y devuelve una cadena, un booleano o `null` predeterminado. El anfitrión gestiona las escrituras del usuario y un cambio activa `settings.changed` del paquete.

<a id="topic-5"></a>

### Secret Storage

En `permissions` del manifiesto firmado, declare `secrets`. Guarde el identificador del secreto como ajuste ordinario y lea su valor con `api.secretStorage` en ejecución. Los identificadores admiten de 1 a 128 letras ASCII minúsculas, números o guiones.

- `getSecret(id)` devuelve una cadena o `null` si no existe el identificador.
- `setSecret(id, secret)` escribe o sustituye una cadena de hasta 16 KiB en UTF-8.
- `listSecrets()` enumera los nombres de los secretos del complemento por orden de identificador.
- `deleteSecret(id)` elimina el secreto indicado; la eliminación se puede repetir sin riesgo.

Las llamadas son asíncronas. Los secretos se aíslan por espacio de trabajo, paquete e identidad de firma y respetan el ámbito del escenario. Una vista previa de borrador no accede a secretos del complemento instalado. Permanecen locales y se excluyen de exportaciones de escenarios y sesiones. Lea sus valores solo para autenticar; los resultados de herramientas y Actions y los registros normales solo deben contener información no sensible necesaria.

```js
const id = await api.settings.get({ key: "credential" });
const token = typeof id === "string" && id ? await api.secretStorage.getSecret(id) : null;
```

Los ajustes de búsqueda y recuperación web de Base usan el mismo almacenamiento con el nombre del servicio como identificador. Windows usa DPAPI del usuario actual, Android usa Android Keystore y Linux cifra con una clave del directorio de configuración privado del usuario.

Android y escritorio comparten la declaración `minirp.base` integrada en HarnessCore para grupos, orden de páginas, opciones de recuperación y licencias de código abierto. Los enlaces declarados abren los editores del anfitrión para modelos, proveedores y ajustes específicos de plataforma.

| Nodo `type` | Campos y comportamiento |
| --- | --- |
| `group` | `items` declara nodos hijos bajo el mismo título. |
| `page` | `items` declara una subpágina que se abre por separado. |
| `boolean` | `default` es booleano y se muestra como interruptor. |
| `choice` | `options:[{value,title}]`, de 1 a 20 entradas. `default` puede definir el valor predeterminado. |
| `text` | `default` es una cadena; `multiline:true` activa varias líneas. Máximo de 16 000 caracteres. |
| `link` | `url` es una Actions Hook URL. Al pulsar, se entrega la Action. |
| `markdown` | `content` apunta a un identificador de Asset con MIME `text/markdown`; `markdown` también admite texto en línea. Carga limitada a 256 KiB en Android. |
| `openui` | `assetUrl` apunta a un Asset `text/plain` declarado por el paquete. El anfitrión lee el recurso estático o dinámico y muestra OpenUI en la propia lista. El manifiesto solo guarda la dirección del recurso. |

Cada nodo usa un `key` único en todo el paquete y, salvo Markdown, un `title`. Traduzca títulos, descripciones, Markdown en línea y títulos de opciones con la [localización del manifiesto](runtime.md#topic-6). Los mapas de idioma `titles` existentes siguen siendo válidos. Máximo de 50 entradas por grupo y 5 niveles de anidación. Solo los complementos integrados acceden a los vínculos de ajustes internos del anfitrión.

En Android, el campo opcional `icon` muestra un icono, por ejemplo `"icon": "minirp://assets/example.minichat.roomstatus/settings-icon"`. La URL apunta a un recurso PNG, JPEG o WebP declarado en `assets` del paquete; se admiten Assets privados. Los archivos estáticos y Assets dinámicos pasan por el flujo Asset del anfitrión y la comprobación del ámbito. Android lee hasta 256 KiB.

Los ajustes OpenUI respetan el ámbito y la visibilidad del Asset. El anfitrión proporciona a la tarjeta las cadenas de estado `$appPlatform` y `$appVersion` para mostrar la plataforma y versión de la aplicación.
