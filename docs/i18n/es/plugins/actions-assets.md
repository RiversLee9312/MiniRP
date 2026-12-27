<a id="topic-1"></a>

# Actions, Assets y E/S de la plataforma

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · **Español** · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Actions & Hooks

Los campos públicos usan camelCase. Usa `nextOffset` de `api.Text.read` como posición inicial de la siguiente lectura hasta obtener `null`. `api.Pdf.renderPage` devuelve las dimensiones originales en `sourceWidth` y `sourceHeight`. `api.Actions.publishOutput` devuelve el texto completo en `output` para cualquier entrada sin convertirlo en Asset por tamaño; solo la proyección de `exec` al modelo guarda los resultados extensos como Asset. En Code Mode, `api.Skills.inspect` devuelve `displayName`.

Un Skill documentado expone un servicio TypeScript, incluso si solo lo usan otros plugins. El Stub contiene métodos que devuelven una Promise y Hooks de solo lectura que emiten eventos. Los manejadores locales son privados. El anfitrión comprueba los permisos en cada llamada y entrega.

Solo el propietario publica eventos. Los suscriptores asignan la URL a un manejador propio en `actions.subscriptions`. Una notificación admite hasta 16 URL de Assets con nombre. La Promise del método comunica los resultados y los errores.

Vincula el Stub con la ActionURL del servicio y lee el Hook como un campo de solo lectura del Stub. La URL del Hook identifica el destino de la suscripción. Harness y los plugins integrados se registran y vinculan del mismo modo. El consumidor vincula su propia Action tipada en `actions.subscriptions`.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    refresh(): Promise<void>
    readonly ready: HookField<number>
}
const reports = api.Actions.stub<Reports>("minirp://actions/example.reports/reports")
await reports.refresh()
const latest = await reports.ready.current()
const state = api.Hooks.stateFlow(reports.ready)
const events = api.Hooks.sharedFlow(reports.ready)
```

[Skills](skills-settings.md) · [API](README.md) · [SDK](../../../../sdk/javascript/index.d.ts)

Si quien publica o recibe pierde el acceso a un preajuste, el sistema cancela los eventos pendientes de ese preajuste. Al restaurar el acceso, los eventos anteriores no se reenvían. Los agentes deben volver a suscribirse a los Hooks afectados. Las suscripciones de los demás preajustes autorizados siguen activas.

<a id="topic-3"></a>

### Salidas extensas de herramientas

Devuelve el texto de páginas o los registros junto con títulos, códigos de salida o URL de origen. Code Mode recibe el resultado íntegro y puede filtrarlo o combinarlo. `api.Actions.publishOutput` también devuelve el texto completo en `{output}` sin convertirlo en Asset por tamaño. Si el resultado final de `exec` supera el presupuesto del modelo, se devuelve una vista previa; las sesiones con acceso a Assets reciben además la URL del resultado completo, consultable con `api.Ripgrep.search`. La vista previa visible para el modelo es distinta de la salida persistente de `exec` (exec output): un JSONL ordenado por orden de producción (`log.verbose`, `log.err`, `err`, `result`) guardado 7 días en la base de datos de la sesión. Los bloques o segmentos muy largos devuelven una vista previa breve y una URL de Asset de solo lectura de la misma proyección; el contenido completo se lee segmento a segmento con `api.Ripgrep.search` de solo lectura o `api.Assets.openRead` autorizado, comprobando la sesión propietaria, el rango confirmado, los permisos y la caducidad. Consulta la [guía de Code Mode](codemode.md).

```js
return {
  source: page.url,
  output: page.markdown,
};
```

Una Action de flujo devuelve el progreso como `AsyncIterable<T>`; usa `for await` para recogerlo en esta ejecución. Una Action estándar también puede devolver directamente un `StateFlow<T>` o `SharedFlow<T>`; el Flow está vinculado a la ejecución actual y terminar el iterador solo libera su lector. Un AsyncIterable ordinario no es un Flow restaurable.

<a id="topic-4"></a>

## Assets

Elige una sola fuente para `api.Ripgrep.search` y `api.Ripgrep.replace`. Usa `string` para texto, `blob` para bytes, `asset` para una AssetURL autorizada o `path` para la PathURL de un archivo o directorio. `before` y `after` cuentan las líneas fuera de la coincidencia completa. En `edits`, reutiliza `path`, `version` y el intervalo con extremo final excluido, en unidades UTF-16 o bytes. Para una `.library`, conserva también `store`, `key` y `pointer`. Edita solo registros autorizados. Comprueba los cambios con `dryRun: true`. Cada archivo se confirma por separado.

La Asset URL tiene la forma `minirp://assets/<packageName>/<id>`. Cada entrada del manifiesto indica `id`, `type`, `mimeType` y, opcionalmente, `accessibility`.

- Para `type: "file"`, indique `path` dentro del ZIP. El anfitrión lee la entrada cuya firma se ha verificado. La URL no se interpreta como ruta de archivo. Las rutas solo admiten letras ASCII, números, puntos, guiones, guiones bajos y el separador `/`; ningún segmento puede estar vacío.
- Para `type: "dynamic"`, use `handler: {handler: "name"}` para vincular un manejador local. El manejador recibe `asset.requested`, con los campos `url`, `request` (parámetros de lectura), `sender` (nombre del paquete que llama o `null` del anfitrión) y `attachment` para vistas previas de adjuntos. Devuelve `Uint8Array`, `ReadableStream<Uint8Array>` o la Promise correspondiente.
- `private` es el valor predeterminado y solo permite al plugin propietario y al anfitrión. `protected` exige el mismo `groupId` efectivo y la misma huella verificada del certificado X.509. `public` permite lectura a otros plugins. El nombre del paquete, el sujeto del certificado o la clave pública no sustituyen la comprobación de huella.

<a id="topic-5"></a>

### Observar cambios de un Asset

Activa `listenable: true` en la declaración del Asset y asigna a `changeEvent` la HookURL exportada por un Skill estándar del paquete. Usa un Hook propio para cada Asset. En `actions.subscriptions`, vincula el Hook a una Action con retorno `Promise<void>` del Skill del paquete suscriptor.

```json
{
  "actions": {
    "services": { "notes": { "source": "index.ts", "interface": "Notes" } },
    "subscriptions": [{
      "source": {"type":"hook","href":"minirp://hooks/com.example.notes/notes-changed"},
      "target": {"service": { "type": "action", "href": "minirp://actions/com.example.notes/notes" },"method":"refresh"}
    }]
  },
  "skills": [{
    "name": "Notes",
    "description": "Watch note changes.",
    "access": {"plugins": ["same-signer"]},
    "service": {"type":"action","href":"minirp://actions/com.example.notes/notes"},
    "documentation": {"type":"asset","href":"minirp://assets/com.example.notes/guide"}
  }],
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "mimeType": "application/vnd.sqlite3", "accessibility": "public"
  }, {
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": { "type": "hook", "href": "minirp://hooks/com.example.notes/notes-changed" }
  }]
}
```

```ts
interface Notes {
    /** This Asset's committed revision changed. */
    readonly notesChanged: HookField<AssetChangedEvent>;
    /** Refresh the local notes view. */
    refresh(input: { name: string; url: AssetURL; source: HookURL; sender: string;
        reason: string; size?: number; assets: { asset: AssetURL } }): Promise<void>;
}
```

El anfitrión entrega `asset.changed` tras confirmar una versión nueva de un Asset escribible. El propietario de un Asset dinámico puede llamar a `await api.Assets.notifyChanged(api.Assets.url("summary"))` después de actualizar los datos. Solo los Assets dinámicos declarados admiten avisos manuales. El anfitrión genera los eventos de este origen.

La Action recibe `url`, `source`, `sender`, `assets.asset` y `reason`. Una escritura tiene por motivo `write` e incluye el `size` del contenido nuevo. Una notificación dinámica tiene por motivo `invalidate`. El evento incluye la URL; al leerla se obtiene el contenido actual del escenario correspondiente. El anfitrión usa el escenario y el idioma vigentes en el momento del cambio. Solo reciben el evento los suscriptores autorizados a leer el Asset en ese escenario. Antes de entregar, el anfitrión reserva espacio en la cola para todos los suscriptores estáticos que se notificarán; si alguna cola está llena, la publicación de la notificación falla en lugar de omitir solo a ese suscriptor. Cuando tiene éxito, `notifyChanged` devuelve el número de suscriptores encolados.

<a id="topic-6"></a>

### Publicar y leer texto dinámico

Sustituya `com.example.notes` en el ejemplo por el `packageName` del manifiesto. En `actions.handlers` declare `"summary": "summary"` y añada esta declaración `Assets`.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler": {"handler":"summary"}}
```

Registre el manejador en el punto de entrada. El anfitrión le pasa `api` como segundo argumento. Los módulos auxiliares pueden recibir `api` como parámetro.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.Text.encode("Ready");
    },
};
```

Tras publicar, PresetAgent abre `minirp://assets/com.example.notes/summary` con `api.Ripgrep.search` en el proyecto de complemento actual y comprueba `Ready`. La lectura ejecuta el manejador instalado en el escenario actual. Assets está activo por defecto para los agentes autorizados; el punto de autoverificación del proyecto solo expone los recursos públicos instalados de este proyecto.

| API | Parámetros y resultado |
| --- | --- |
| `api.Assets.url(id)` | Genera de forma síncrona la URL de un recurso del paquete. Lanza un error si el identificador tiene sintaxis inválida. |
| `api.Assets.openRead(url, options?)` | Devuelve `{name, mimeType, length, body, close}`. Una longitud desconocida vale `null`. `body` es un flujo de bytes legible WHATWG que admite lector predeterminado, lector BYOB, iteración asíncrona y cancelación. El llamante debe consumirlo, liberarlo o cancelarlo. |
| `api.Assets.openWrite(url)` | Devuelve un `WritableStream<Uint8Array>` estándar. Al cerrarlo se confirma la sustitución atómica y al abortarlo se descarta. Admite writer, pipeTo y await using. |
| `api.Assets.read(url, options?)` | Devuelve `{mimeType, bytes:Uint8Array}`. Para recursos pequeños, lee hasta 8 MiB. Para recursos mayores, use `open`. |

Un agente puede pasar Asset URL autorizadas a herramientas de una Skill. En esa llamada, `api.Assets.openRead` y `api.Assets.read` pueden abrir recursos pasados como argumentos, incluidos adjuntos del espacio de trabajo y recursos de otras herramientas. Al abrirlos se vuelve a comprobar la autorización original. Véase la [documentación de habilidades](skills-settings.md).

El agente puede enlazar un Asset autorizado en Markdown; al pulsar se abre el diálogo del sistema para guardar. `Link` en OpenUI admite la misma descarga; `Image` puede cargar imágenes ráster PNG, JPEG, GIF, WebP, AVIF y otros formatos. La lectura se limita a la respuesta o tarjeta correspondiente. Los archivos creados en la sesión y sus versiones compartidas se exportan con el Room o la partida.

`Search` proporciona Asset URL de solo lectura de la caché gestionada de búsqueda para páginas recuperadas y resultados. El cuerpo de las páginas es Markdown y las entradas son JSON. La caché vive en la Library `searchCache` de solo lectura del Room o escenario actual; el anfitrión escribe registros completos con transacciones estándar de Library y las ramas y partidas conservan la instantánea de la base de datos correspondiente. Las direcciones históricas `research` y los Assets antiguos de investigación siguen siendo legibles. Los recursos en caché se exportan con el Room o la partida del escenario. El anfitrión guarda los cuerpos por hash de contenido y los verifica al importar.

<a id="topic-7"></a>

## Fondo de chat del escenario

Declare una imagen, GIF o vídeo corto como Asset en el complemento firmado del escenario. El `presetId` del manifiesto debe coincidir con el UUID del escenario y su ámbito debe cubrirlo. El agente del escenario usa `PresetEditing` y su `catalog.library` para buscar el recurso y después `appearance.background_url` para configurar el fondo. Son habituales PNG, JPEG, WebP, GIF, MP4 y WebM. Los vídeos se reproducen en bucle sin sonido.

El escenario almacena los ajustes en `appearance`. `background_url` es la Asset URL declarada y `background_blur` se activa por defecto. `theme_color` acepta `#RRGGBB` para sustituir el color del tema extraído del fondo. En imágenes animadas y vídeos se usa un fotograma de vista previa para mantener estable el color durante la reproducción. Una cadena vacía en `background_url` o `theme_color` borra el ajuste correspondiente. El desenfoque requiere Android 12 o posterior. El chat también ajusta el brillo al modo claro u oscuro. El recurso se exporta con su complemento.

**HEIF → JPEG** Usa este ejemplo solo para un complemento dedicado al fondo. Pide a PresetAgent que cree un proyecto nuevo o abra el proyecto correspondiente. Dentro de ese proyecto, PresetAgent activa FFmpeg, PluginDev, Library y Assets y sustituye el marcador por la AssetURL del adjunto. Depura antes de publicar con permiso y verifica la URL instalada en el catálogo del preajuste.

```js
async function installBackgroundFile(src) {
  const fs = api.ContainerFS
  const root = await api.Storage.getContainer("pluginDraft")
  const file = await fs.getFile(root, "postcard.jpg", {create:true, mime:"image/jpeg"})
  const dst = await fs.open(file, ["read","write"])
  try {
    const r = await api.FFmpeg.run({readAssets:[src], assetUrl:dst,
      args:["-nostdin","-y","-v","error","-i",src.href,"-frames:v","1","-c:v","mjpeg","-q:v","2","-f","image2pipe","pipe:1"]})
    if (r.exitCode !== 0) throw new Error(r.stderr)
  } finally { await fs.close(dst) }
  const url = await fs.open(await fs.getFile(root,"manifest.library"), ["read","write"])
  try {
    await using db = await api.Library.transform(url)
    const m = await db.get("manifest","root")
    const asset = {id:"postcard",type:"file",path:"postcard.jpg",mimeType:"image/jpeg",accessibility:"public"}
    m.assets = [...(m.assets || []).filter(a => a.id !== asset.id), asset]
    await db.put("manifest",m,"root")
    await db.finish()
    return {type:"asset", href:"minirp://assets/" + m.packageName + "/" + asset.id}
  } finally { await fs.close(url) }
}
return await installBackgroundFile({type:"asset", href:"REPLACE_WITH_ATTACHMENT_ASSET_URL"})
```

Añada `backgroundVariants` al Asset principal y use `square`, `landscape` y `portrait` para apuntar a identificadores de Asset del mismo complemento. Cada uno de los tres formatos es opcional. La aplicación elige según el área disponible y prefiere el cuadrado si las dimensiones son similares. Si falta la variante adecuada, usa el Asset principal. `catalog.library` enumera las URL de las variantes en el campo `variants` del Asset principal. `background_url` siempre conserva la URL principal y las variantes referenciadas se empaquetan con el complemento.

```json
{
  "assets": [
    {
      "id": "harbor",
      "type": "file",
      "path": "harbor-square.webp",
      "mimeType": "image/webp",
      "backgroundVariants": {
        "square": "harbor",
        "landscape": "harbor-wide",
        "portrait": "harbor-tall"
      }
    },
    {"id": "harbor-wide", "type": "file", "path": "harbor-wide.webp", "mimeType": "image/webp"},
    {"id": "harbor-tall", "type": "file", "path": "harbor-tall.webp", "mimeType": "image/webp"}
  ]
}
```

<a id="topic-8"></a>

## Consultar y convertir recursos

- `api.Assets.describe(url)` devuelve el tipo MIME, el origen, el nombre y el tamaño conocido de un recurso autorizado.
- `await api.Text.encode(text, {encoding?})` devuelve `Uint8Array` y `await api.Text.decode(bytes, {encoding?})` devuelve una cadena. Espere a que se resuelva la Promise antes de usar métodos de cadena como `.trim()`. Se admiten UTF-8, UTF-16LE y UTF-16BE; hasta 64 KiB por lectura y error ante secuencias inválidas. `await api.Text.read(url, {encoding?, offset?, length?})` lee el texto por páginas y prioriza el extraído por el manejador del adjunto. Para archivos puede elegir la codificación según la marca de orden de bytes.
- `api.FFmpeg.run(command)` · `api.FFprobe.run(command)` · `api.Curl.run(command)` — Ejecuta FFmpeg y ffprobe en el host sin un espacio de trabajo Linux. Usa las URL de Assets autorizadas en los argumentos y declara las entradas y salidas.
- `{args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?}` → `{exitCode, stderr?, assetUrl?, writtenAssets, bytes, output?, timedOut?}`
- `api.Pdf.metadata(url)` consulta los datos del documento, incluido el número de páginas. `api.Pdf.renderPage(url, {page?})` renderiza una página como PNG; la numeración empieza en 1. `api.Pdf.createPage(imageUrl)` genera un PDF de una página a partir de una imagen.

El anfitrión transfiere hasta 64 KiB de bytes sin procesar por cruce entre lenguajes y respeta el rango de la vista TypedArray. La generación dinámica admite hasta 128 MiB; `options` serializado, 8 KiB; cada llamada, 16 flujos abiertos; y los Asset, 8 niveles de anidación. Los identificadores abiertos caducan a los 5 minutos y liberan su plaza, incluso si no se han leído. Al actualizar o desinstalar el complemento propietario, el anfitrión revoca los identificadores antiguos abiertos por la aplicación.
<a id="topic-9"></a>

## HTTP, selectores y adjuntos

| API | Permiso | Parámetros y resultado |
| --- | --- | --- |
| `api.Curl.run` | `http` | Un origen HTTP(S) declarado por solicitud. Sin redirecciones automáticas, proxies ni rutas locales. Usa Secrets para las credenciales. |
| `api.Picker.media` | `picker` | `{type?}`, de tipo `image`, `video` o `both`. Android usa el selector de fotos del sistema. |
| `api.Picker.file` | `picker` | `{mimeTypes?}`, con tipo MIME concreto o comodín. Android usa el selector de documentos del sistema y el escritorio interactivo, el selector de archivos. |
| `api.Attachments.open` | Permiso de archivo de la llamada actual | `{id}` → misma estructura de flujo que `api.Assets.openRead`. Solo se pueden abrir archivos autorizados por la selección del usuario o por el evento de adjunto. El tipo MIME del flujo procede del selector o del evento. |

El selector devuelve `{files:[{id,name,mime}]}`. Si el usuario cancela, `files` queda vacío. Un identificador de archivo es una referencia del anfitrión y solo se puede abrir en la llamada que cuenta con la autorización correspondiente.

El tipo de adjunto declara `{id,name,mimeTypes,handler,thumbnail?}`. El manejador obtiene el archivo de `event.attachment` y devuelve `{text}` al modelo, hasta 64 000 caracteres. Un adjunto convertido se representa como texto en la solicitud al modelo; el original se guarda con la conversación. `thumbnail` es un identificador de Asset de imagen privado con MIME PNG, JPEG o WebP. El anfitrión vincula la referencia del adjunto al recurso dinámico; la interfaz lo carga por Asset URL cuando lo necesita y lo muestra por separado.

## Bibliotecas de conocimiento

Los plugins firmados pueden declarar Libraries y entradas públicas. `access.read` y `access.write` autorizan roles de Agent; `"*"` incluye todos y una lista vacía excluye todos. Sin lista de lectura se permite leer; sin lista de escritura es de solo lectura. Para escribir, el plugin debe estar activo en el preset y el Asset debe declarar `"writable": true`. Busca entradas autorizadas con `api.Storage.getLibrary("catalog")`.

El catálogo público de conocimiento de `getLibrary("catalog")` usa objetos AssetURL como claves del almacén `entries`. Cada registro contiene `assetUrl: AssetURL`, `library: AssetURL`, `title`, `description` y `writable`. Pasa directamente el objeto `assetUrl` de la entrada para leer, buscar o editar contenido autorizado. El campo `library` identifica el Asset de índice de la Library que contiene la entrada.

`searchCache` conserva el ámbito de Room o preset de la búsqueda y es de solo lectura para Agents y plugins. Ábrelo con `await api.Library.read(await api.Storage.getLibrary("searchCache"))`; `queries` guarda registros completos de resultados por texto de búsqueda y `pages` guarda registros completos de páginas por WebURL. El `assetUrl` de cada registro identifica su Asset de investigación. La antigua dirección `research` sigue disponible como alias de solo lectura. El anfitrión escribe los nuevos resultados con transacciones estándar de Library.

Envía instrucciones posteriores con `api.Communications.sendMessage` e indica el ID del subagente en `to`. Publica en el chat con la operación `chatSend` autorizada actualmente. El parámetro opcional `attachments` de `chatSend` y `sendMessage` es una lista `AssetURL[]` autorizada, por ejemplo `[assetUrl]`, donde cada elemento es un objeto `{type:"asset",href:...}` y concede lectura al destinatario. El cuerpo `text` sigue siendo textual. Usa `assetUrl.href` para un enlace Markdown en el cuerpo.

La migración convierte las cadenas `asset_urls` de los archivos Room antiguos. Las API públicas de mensajes usan objetos AssetURL para los adjuntos.
