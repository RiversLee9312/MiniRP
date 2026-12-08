<a id="topic-1"></a>

# Actions, Assets y E/S de la plataforma

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · [繁體中文](../../zh-TW/plugins/actions-assets.md) · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · **Español** · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

Un complemento expone puntos de llamada mediante Action URL y recursos mediante Asset URL. Las herramientas que una Skill ofrece al modelo pueden referenciar una Action URL declarada. Cuando el complemento invoca la URL directamente, se aplica la autorización normal de Actions.

<a id="topic-2"></a>

## Actions

- URL de un Hook: `minirp://hooks/<packageName>/<id>`.
- URL de un origen de eventos: `minirp://hooks/<packageName>/<id>`. Solo puede publicar el paquete que lo declara.

MiniRP genera URL `minirp://`. Las direcciones `minichat://` de paquetes firmados antiguos siguen siendo válidas; Actions reconoce el mismo origen con ambas formas. La identidad de un paquete de terceros sigue siendo su `packageName` y su certificado.
- El suscriptor y el destinatario usan sus propios permisos. El anfitrión rellena `event.sender` con el nombre del paquete que inicia la llamada. `event.url` es la URL del Hook o del origen invocado y `event.name` vale `actions.invoke` o `actions.publish`, respectivamente.
- Los recursos binarios se transmiten como referencias URL con nombre en `event.assets`. Al abrir la URL se verifican los permisos del receptor. Los argumentos JSON normales de los Hook usan la estructura de eventos del anfitrión correspondiente.

| API | Parámetros y resultado |
| --- | --- |
| `actions.invoke({url, assets?})` | Activa un Hook declarado por este u otro complemento. Devuelve `{accepted:true}` al entrar en la cola. Se rechaza si el destino no está disponible, la URL es inválida, faltan permisos sobre recursos o la cola está llena. |
| `actions.publish({url, assets?})` | Publica un evento declarado por el propio paquete. Devuelve `{accepted:true, subscribers}` con el número de suscriptores que entraron en la cola. |
| `actions.publishOutput({text, name?, mime?})` | Publica un resultado de texto en la Action de una herramienta de Skill. Hasta 8192 puntos de código Unicode devuelve `{output}`; para resultados mayores, `{asset_url, size, instruction}`. El nombre de archivo predeterminado es `tool-output.txt` y el tipo es `text/plain`. |
| Parámetro `assets` | Tiene la forma `{report:"minirp://assets/com.example.notes/report"}` y admite hasta 16 URL con nombre por llamada. |
| Action de plataforma | Los ajustes integrados pueden abrir `minirp://hooks/minirp.app/language`, `providers`, `models` y `plugins`; el cliente gestiona las rutas. |

Las Actions se entregan de forma asíncrona. Si hace falta respuesta, acuerde en el protocolo un segundo Hook u origen de eventos. Publique primero el Asset de datos y pase su URL al receptor. El reenvío anidado admite hasta 8 niveles.

<a id="topic-3"></a>

### Salidas extensas de herramientas

Entregue páginas web, registros de comandos e informes generados a `api.actions.publishOutput`. El resultado se puede combinar con el código de salida, título o URL de origen. El Asset temporal conserva el texto UTF-8 completo hasta 128 MiB, solo es legible en la sesión actual y el anfitrión lo elimina a los siete días. El agente puede buscar contenido con `assets` o incluir un enlace de descarga en su respuesta. Un enlace ya compartido conserva la versión publicada del archivo.

```js
return {
  source: page.url,
  ...await api.actions.publishOutput({
    text: page.markdown,
    name: "webpage.md",
    mime: "text/markdown",
  }),
};
```

Una operación en segundo plano puede devolver primero la Asset URL autorizada de salida y un `db_key`. Exprese el estado mediante `running`, `failed` y `success`, y actualícelo después de escribir la salida. El agente puede suscribirse a la clave con `db_watch` y leer el estado actual con `db_read`. Para exponer su progreso al agente, el complemento declara un elemento de progreso en `stateEntries` de la Skill, con lo que obtiene una proyección observable en la base de datos de la sesión.

<a id="topic-4"></a>

## Assets

La Asset URL tiene la forma `minirp://assets/<packageName>/<id>`. Cada entrada del manifiesto indica `id`, `type`, `mimeType` y, opcionalmente, `accessibility`.

- Para `type: "file"`, indique `path` dentro del ZIP. El anfitrión lee la entrada cuya firma se ha verificado. La URL no se interpreta como ruta de archivo. Las rutas solo admiten letras ASCII, números, puntos, guiones, guiones bajos y el separador `/`; ningún segmento puede estar vacío.
- Para `type: "dynamic"`, indique la URL `handler` de Actions del paquete. El manejador recibe `asset.requested`, con los campos `url`, `request` (parámetros de lectura), `sender` (nombre del paquete que llama o `null` del anfitrión) y `attachment` para vistas previas de adjuntos. Devuelve `Uint8Array`, `ReadableStream<Uint8Array>` o la Promise correspondiente.
- `private` es el valor predeterminado: solo acceden el complemento propietario y el anfitrión. `protected` permite también paquetes firmados con el mismo certificado X.509. `public` permite la lectura por otros complementos. Compartir nombre de paquete, sujeto del certificado o clave pública no sustituye la comprobación de la huella del certificado.

<a id="topic-5"></a>

### Observar cambios de un Asset

En la declaración del Asset, establezca `listenable: true` y haga que `changeEvent` apunte a una Event URL declarada en `actions.events` del mismo paquete. Cada Asset tiene su propio origen de cambios. El suscriptor vincula la Event URL a su propia Hook URL en `actions.subscriptions`. El propietario puede suscribirse del mismo modo.

```json
{
  "actions": {
    "events": ["notes-changed"],
    "handlers": { "refresh": "refresh" },
    "subscriptions": {
      "minirp://hooks/com.example.notes/notes-changed": "minirp://hooks/com.example.notes/refresh"
    }
  },
  "assets": [{
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": "minirp://hooks/com.example.notes/notes-changed"
  }]
}
```

El anfitrión entrega `asset.changed` tras confirmar una versión nueva de un Asset escribible. El propietario de un Asset dinámico puede llamar a `await api.assets.notifyChanged(api.assets.url("summary"))` después de actualizar los datos. Solo los Assets dinámicos declarados admiten avisos manuales. El anfitrión genera los eventos de este origen.

El Hook recibe `url`, `source`, `sender`, `assets.asset` y `reason`. Una escritura tiene por motivo `write` e incluye el `size` del contenido nuevo. Una notificación dinámica tiene por motivo `invalidate`. El evento incluye la URL; al leerla se obtiene el contenido actual del escenario correspondiente. El anfitrión usa el escenario y el idioma vigentes en el momento del cambio. Solo reciben el evento los suscriptores autorizados a leer el Asset en ese escenario. La cola es limitada: se omite al suscriptor si su cola está llena. `notifyChanged` devuelve el número de suscriptores encolados.

<a id="topic-6"></a>

### Publicar y leer texto dinámico

Sustituya `com.example.notes` en el ejemplo por el `packageName` del manifiesto. En `actions.handlers` declare `"summary": "summary"` y añada esta declaración `assets`.

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/com.example.notes/summary"}
```

Registre el manejador en el punto de entrada. El anfitrión le pasa `api` como segundo argumento. Los módulos auxiliares pueden recibir `api` como parámetro.

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.text.encode("Ready");
    },
};
```

Tras publicar, el PluginAgent responsable activa `assets`, usa `grep` para abrir `minirp://assets/com.example.notes/summary` y busca `Ready`. La lectura ejecuta el manejador instalado en el escenario actual. El punto de autoverificación solo expone los recursos públicos instalados de este proyecto.

| API | Parámetros y resultado |
| --- | --- |
| `assets.url(id)` | Genera de forma síncrona la URL de un recurso del paquete. Lanza un error si el identificador tiene sintaxis inválida. |
| `assets.open(url, options?)` | Devuelve `{mimeType, length, body}`. Una longitud desconocida vale `null`. `body` es un flujo de bytes legible WHATWG que admite lector predeterminado, lector BYOB, iteración asíncrona y cancelación. El llamante debe consumirlo, liberarlo o cancelarlo. |
| `assets.read(url, options?)` | Devuelve `{mimeType, bytes:Uint8Array}`. Para recursos pequeños, lee hasta 8 MiB. Para recursos mayores, use `open`. |

Un agente puede pasar Asset URL autorizadas a herramientas de una Skill. En esa llamada, `assets.open` y `assets.read` pueden abrir recursos pasados como argumentos, incluidos adjuntos del espacio de trabajo y recursos de otras herramientas. Al abrirlos se vuelve a comprobar la autorización original. Véase la [documentación de habilidades](skills-settings.md).

El agente puede enlazar un Asset autorizado en Markdown; al pulsar se abre el diálogo del sistema para guardar. `Link` y `@OpenUrl` en OpenUI admiten la misma descarga; `Image` puede cargar imágenes ráster PNG, JPEG, GIF, WebP, AVIF y otros formatos. La lectura se limita a la respuesta o tarjeta correspondiente. Los archivos creados en la sesión y sus versiones compartidas se exportan con el Room o la partida.

`search` y `search-full` proporcionan Asset URL privadas para páginas recuperadas y resultados de búsqueda. El cuerpo de la página es Markdown y las entradas son JSON; `assets` permite leerlos y editarlos. La sesión obtiene autorización mediante los resultados de herramientas y las ramas resuelven la versión de su instantánea. Los candidatos provisionales solo existen durante la ronda de investigación; los recursos en caché se exportan con el Room o la partida del escenario. El anfitrión guarda el cuerpo por hash de contenido y lo verifica al importar.

<a id="topic-7"></a>

## Fondo de chat del escenario

Declare una imagen, GIF o vídeo corto como Asset en el complemento firmado del escenario. El `presetId` del manifiesto debe coincidir con el UUID del escenario y su ámbito debe cubrirlo. El agente del escenario usa `preset-editing` y su `list_chat_backgrounds` para buscar el recurso y después `configure_chat_appearance` para configurar el fondo. Son habituales PNG, JPEG, WebP, GIF, MP4 y WebM. Los vídeos se reproducen en bucle sin sonido.

El escenario almacena los ajustes en `appearance`. `background_url` es la Asset URL declarada y `background_blur` se activa por defecto. `theme_color` acepta `#RRGGBB` para sustituir el color del tema extraído del fondo. En imágenes animadas y vídeos se usa un fotograma de vista previa para mantener estable el color durante la reproducción. Una cadena vacía en `background_url` o `theme_color` borra el ajuste correspondiente. El desenfoque requiere Android 12 o posterior. El chat también ajusta el brillo al modo claro u oscuro. El recurso se exporta con su complemento.

Añada `backgroundVariants` al Asset principal y use `square`, `landscape` y `portrait` para apuntar a identificadores de Asset del mismo complemento. Cada uno de los tres formatos es opcional. La aplicación elige según el área disponible y prefiere el cuadrado si las dimensiones son similares. Si falta la variante adecuada, usa el Asset principal. `list_chat_backgrounds` enumera las URL de las variantes en el campo `variants` del Asset principal. `background_url` siempre conserva la URL principal y las variantes referenciadas se empaquetan con el complemento.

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

- `api.assets.describe(url)` devuelve el tipo MIME, el origen, el nombre y el tamaño conocido de un recurso autorizado.
- `await api.text.encode(text, {encoding?})` devuelve `Uint8Array` y `await api.text.decode(bytes, {encoding?})` devuelve una cadena. Espere a que se resuelva la Promise antes de usar métodos de cadena como `.trim()`. Se admiten UTF-8, UTF-16LE y UTF-16BE; hasta 64 KiB por lectura y error ante secuencias inválidas. `await api.text.read(url, {encoding?, offset?, length?})` lee el texto por páginas y prioriza el extraído por el manejador del adjunto. Para archivos puede elegir la codificación según la marca de orden de bytes.
- `api.image.metadata(url)` consulta las dimensiones y la información de formato disponible. `api.image.decode(url)` devuelve `AssetBody` e incluye `width`, `height` y `pixel_format:"rgba8"`. El flujo contiene bytes RGBA por filas. `api.image.encode(url, {format?, quality?})` codifica la imagen como PNG, JPEG o WebP. La decodificación y recodificación limitan el lado mayor a 2048 píxeles.
- `api.media.videoMetadata(url)` consulta propiedades de vídeo. `api.media.decodeFrame(url, {start_ms?})` produce PNG. `api.media.decodeAudio(url, {start_ms?, duration_ms?})` extrae un segmento en PCM WAV de una pista de audio o vídeo. `api.media.encodeAudio` también permite exportar el mismo segmento como PCM WAV. `api.media.encodeVideo` produce MP4 H.264/AAC con los mismos parámetros temporales. Cada segmento dura 10 segundos por defecto, hasta un máximo de 30.
- `api.pdf.metadata(url)` consulta los datos del documento, incluido el número de páginas. `api.pdf.renderPage(url, {page?})` renderiza una página como PNG; la numeración empieza en 1. `api.pdf.createPage(imageUrl)` genera un PDF de una página a partir de una imagen.

La conversión devuelve un `AssetBody` que puede consumirse dentro de la llamada. Un manejador de Asset dinámico puede devolver `body` y la herramienta de Skill devolver la URL correspondiente mediante `returnType: "asset-url"`. Android usa las API del sistema para imágenes, audio y PDF y Media3 Transformer para MP4. El escritorio usa FFmpeg y Poppler en PATH y `img2pdf` para crear PDF. Se mantienen los límites de acceso a Asset, tamaño, duración y llamadas del complemento.

`image.preview`, `media.decodeFrame` y `pdf.renderPage` aceptan `viewport` opcional y devuelven las dimensiones originales y las de salida real. Android decodifica por regiones y renderiza partes del PDF. En escritorio, FFmpeg recorta y Poppler renderiza. [Decodificación por regiones en Android](https://developer.android.com/reference/android/graphics/BitmapRegionDecoder) · [Renderizado parcial de PDF en Android](https://developer.android.com/reference/android/graphics/pdf/PdfRenderer.Page) · [Filtro crop de FFmpeg](https://ffmpeg.org/ffmpeg-filters.html#crop)

El anfitrión transfiere hasta 64 KiB de bytes sin procesar por cruce entre lenguajes y respeta el rango de la vista TypedArray. La generación dinámica admite hasta 128 MiB; `options` serializado, 8 KiB; cada llamada, 16 flujos abiertos; y los Asset, 8 niveles de anidación. Los identificadores abiertos caducan a los 5 minutos y liberan su plaza, incluso si no se han leído. Al actualizar o desinstalar el complemento propietario, el anfitrión revoca los identificadores antiguos abiertos por la aplicación.
<a id="topic-9"></a>

## HTTP, selectores y adjuntos

| API | Permiso | Parámetros y resultado |
| --- | --- | --- |
| `http.request` | `http` | `{url,method?,headers?,body?,timeout_ms?}` → `{status,headers,body}`. Admite GET, HEAD, POST, PUT, PATCH y DELETE; GET por defecto. El cuerpo de la solicitud admite 256 Ki caracteres y la respuesta UTF-8, 1 MiB. Tiempo de espera de 1 a 30 segundos, 15 por defecto. Las respuestas 3xx se devuelven normalmente. |
| `picker.media` | `picker` | `{type?}`, de tipo `image`, `video` o `both`. Android usa el selector de fotos del sistema. |
| `picker.file` | `picker` | `{mimeTypes?}`, con tipo MIME concreto o comodín. Android usa el selector de documentos del sistema y el escritorio interactivo, el selector de archivos. |
| `attachments.open` | Permiso de archivo de la llamada actual | `{id}` → misma estructura de flujo que `assets.open`. Solo se pueden abrir archivos autorizados por la selección del usuario o por el evento de adjunto. El tipo MIME del flujo procede del selector o del evento. |

El selector devuelve `{files:[{id,name,mime}]}`. Si el usuario cancela, `files` queda vacío. El modo CLI stdio no ofrece selector interactivo. Un identificador de archivo es una referencia del anfitrión y solo se puede abrir en la llamada que cuenta con la autorización correspondiente.

El tipo de adjunto declara `{id,name,mimeTypes,handler,thumbnail?}`. El manejador obtiene el archivo de `event.attachment` y devuelve `{text}` al modelo, hasta 64 000 caracteres. Un adjunto convertido se representa como texto en la solicitud al modelo; el original se guarda con la conversación. `thumbnail` es un identificador de Asset de imagen privado con MIME PNG, JPEG o WebP. El anfitrión vincula la referencia del adjunto al recurso dinámico; la interfaz lo carga por Asset URL cuando lo necesita y lo muestra por separado.

## Bibliotecas de conocimiento

Los plugins firmados declaran sus bibliotecas en `libraries`. `asset` y `entries` apuntan a Assets públicos. Indica los roles de Agent en `access.read` y `access.write`. `"*"` incluye todos los roles y una lista vacía no concede acceso. Si no se declara lectura, todos pueden leer. Si no se declara escritura, la biblioteca es de solo lectura. Para editar hacen falta permiso de lectura, un plugin habilitado en el ámbito y `"writable": true`. `search_library` indica qué se puede editar. Lee con `read_library_entry` y modifica con `write_library_entry`. Para textos largos, usa `grep` en `assets`. `cache_library_research` guarda páginas y resultados en su ámbito actual. Los hechos del mundo pertenecen a su Room o rama. EnvAgent puede modificarlos y editar el conocimiento del preset.

Use `send_message` con el ID del agente en `to` para enviar instrucciones y `chat_send` para publicar en el chat. Ambas herramientas aceptan una lista de URL de Assets autorizados en `attachments` y conceden acceso de lectura.
