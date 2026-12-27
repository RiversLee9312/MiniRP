<a id="topic-1"></a>

# Ejecución, manifiesto y eventos

Resuelve las promesas dentro de una misma Execution en Actions de plugins y en Code Mode. El host controla `AbortController` y entrega `AbortSignal` mediante `api.Harness.signal` de solo lectura. C# recibe `CancellationToken`. Una Action regular devuelve `Promise<Result>`. Para informar del progreso, implementa `async *` y declara `AsyncIterable<Progress>` en el servicio. El host obtiene y valida cada elemento a petición. Los Hooks del ciclo de vida son campos `onXxx` de solo lectura. Los callbacks locales usan `{handler}`.

Las URL estructuradas de manifiestos y API usan `{type, href}`. Reutiliza los objetos de la API. En el SDK, `parseURL(text, type)` valida una URL textual. El chat, los enlaces Markdown y el texto de comandos siguen siendo texto. El host comprueba los permisos del recurso. El manifiesto firmado incluye `skillContractVersion: 3`.

<!-- doc-languages -->
[简体中文](../../../plugins/runtime.md) · [繁體中文](../../zh-TW/plugins/runtime.md) · [English](../../en/plugins/runtime.md) · [日本語](../../ja/plugins/runtime.md) · [한국어](../../ko/plugins/runtime.md) · **Español** · [Français](../../fr/plugins/runtime.md) · [Deutsch](../../de/plugins/runtime.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Ciclo de vida y ejecución

El complemento integrado `base` se distribuye con MiniRP. Proporciona los ajustes de la aplicación, la guía para crear escenarios y la página de licencias de código abierto.

- Al iniciar, el anfitrión carga los paquetes instalados, verifica las firmas y entrega `app.ready` a los complementos activos. Los integrados se distribuyen con la aplicación y tienen identidad reservada. Un complemento activo recibe `plugin.enabled` tras una instalación manual, actualización, publicación por PresetAgent mediante `PluginDev` o reactivación. El evento usa el escenario actual si está permitido u otro escenario permitido si el complemento tiene ámbito restringido. Con ámbito vacío, el evento de activación puede ejecutarse sin acceso al espacio de trabajo. Desactivar, actualizar o desinstalar cancela llamadas de la instancia anterior, cierra sus identificadores Asset y rechaza sus escrituras Harness aún en cola. Los datos confirmados se conservan por nombre de paquete y huella de certificado. El anfitrión conserva el estado desactivado; el paquete firmado sigue siendo exportable. No existe un Hook de desinstalación.
- Cada complemento cargado crea un isolate V8 bajo demanda. La entrada se ejecuta una vez en cada inicialización y define `globalThis.handlers`. Las cachés globales y el estado en memoria se reutilizan dentro del mismo isolate. Se pierden al actualizar, desinstalar, cerrar la aplicación o reconstruir el isolate tras un error.
- Cada complemento tiene una cola limitada e independiente. Los Hook ordinarios y las Actions se ejecutan por orden de entrada. Los llamantes esperan directamente las herramientas de habilidades, el procesamiento de adjuntos y los recursos dinámicos, que pueden intercalarse con los Hook en el mismo isolate. Cada llamada tiene sus argumentos, entorno y Promise pendientes. Cada ejecución de V8 sigue siendo monohilo; dos llamadas pueden intercalarse en los puntos `await`.
- Los pasos de V8 y la E/S del anfitrión se ejecutan en segundo plano. Mientras un complemento espera un modelo, el selector o la red, los demás siguen recibiendo eventos. Un recurso dinámico se ejecuta en la primera lectura. Los identificadores Asset caducan a los 5 minutos. Cada paso V8 y cada limpieza JS disponen de 2 segundos. Tras cancelar la E/S, el anfitrión limpia la llamada. Si V8 se interrumpe, excede el plazo o no termina la limpieza, cierra ese isolate y recarga la entrada en la siguiente llamada; los demás continúan. La cola admite 128 elementos. Las suscripciones Hook estáticas reservan espacio en la cola antes de publicar y, si está llena, la publicación falla en lugar de omitirla en silencio; los eventos de transmisión del anfitrión aún pueden perderse al llenarse la cola, y las Actions tienen un acuse explícito.
- La base de JavaScript es ECMAScript 2022 con WHATWG Streams del anfitrión. Se admiten `Uint8Array`, `ArrayBuffer` y `DataView` nativos, además de Promise. El entorno es V8 integrado con las capacidades aquí descritas. Use las API del anfitrión para HTTP, selección de archivos, modelos y persistencia.

<a id="topic-3"></a>

### Web Crypto

Los complementos tienen acceso al `crypto` global, incluso durante la inicialización síncrona de la entrada. El acceso a números aleatorios y operaciones criptográficas no requiere permisos adicionales.

- `crypto.getRandomValues(view)` rellena de forma síncrona un TypedArray de enteros con la fuente aleatoria segura de la plataforma y devuelve la misma vista. Máximo de 65 536 bytes por llamada.
- `crypto.randomUUID()` devuelve de forma síncrona un UUID v4 aleatorio.
- `crypto.subtle` permite resúmenes asíncronos, generación, importación y exportación de claves, cifrado, descifrado, firma, verificación, derivación, envoltura y desenvoltura de claves. El escritorio usa el proveedor Node.js incluido y Android, Web Crypto nativo de la WebView del sistema. Los algoritmos y extensiones experimentales dependen del proveedor de la plataforma. Véanse la [especificación Web Crypto](https://www.w3.org/TR/webcrypto/) y la [tabla de algoritmos de Node.js](https://nodejs.org/dist/latest-v24.x/docs/api/webcrypto.html).

Un `CryptoKey` se puede reutilizar en llamadas posteriores del mismo isolate. Solo las claves exportables pueden exportarse mediante `exportKey` y persistirse. Al desinstalar, desactivar o reconstruir, las claves en memoria se liberan con el isolate. En TypeScript, la biblioteca de tipos `DOM` proporciona los tipos estándar `Crypto` y `CryptoKey`.

```js
const bytes = Uint8Array.of(97, 98, 99);
const digest = await crypto.subtle.digest("SHA-256", bytes);
const nonce = crypto.getRandomValues(new Uint8Array(12));
```

<a id="topic-4"></a>

## Manifiesto

`manifest.library` está en la raíz del ZIP, codificado en UTF-8, es de solo lectura y está cubierto por la firma. Véase el [ejemplo completo](../../../../examples/stream-assets/plugin/manifest.jsonl).

| Campo | Tipo y significado |
| --- | --- |
| `id` | Identificador corto para la interfaz, comandos del complemento y prefijo de herramientas de habilidad. Empieza por letra minúscula y admite minúsculas, números, guiones y guiones bajos. Hasta 48 caracteres. |
| `packageName` | Dominio inverso para URL e identidad firmada, por ejemplo `com.example.notes`. Cada segmento empieza por letra minúscula y admite minúsculas, números y guiones bajos. Hasta 150 caracteres en total. `minirp.*` y el prefijo antiguo `minichat.*` están reservados. |
| `name` | Nombre mostrado al instalar, de 1 a 120 caracteres. |
| `apiVersion` | Versión del contrato del anfitrión, actualmente `2`. |
| `entry` | Ruta de entrada UTF-8 dentro del ZIP. `.js` es un script único de hasta 2 MiB. `.mjs` es una entrada de módulo ES; los archivos `.js` y `.mjs` del paquete no pueden superar conjuntamente 2 MiB. |
| `permissions` | `harness.read`, `harness.write`, `http`, `model`, `picker`, `secrets`, `workspace.execute` |
| `network` | Para HTTP enumere los orígenes HTTP(S) exactos, por ejemplo `{type:"web", href:"https://example.com/"}`. Las rutas, comodines y redirecciones automáticas no conceden autorización. |
| `actions` | `services` registra los servicios tipados que exportan los Skills. `subscriptions` asocia las URL de suscripción de los Hooks con una Action local `{service, method}`. Los manifiestos antiguos usan `handlers` para vincular manejadores y `events` para declarar orígenes de eventos. |
| `hooks` | Vínculos antiguos de manejadores de eventos del anfitrión. Lee los Hooks de un Skill en los campos del Stub del servicio propietario. |
| `roomLoading` | Opcional. Declara el máximo de progreso de preparación de los personajes de un elenco. |
| `assets` | Array de declaraciones de recursos. Véase Assets. |
| `skills` | Array de habilidades de agentes. Véase Skills. |
| `stateEntries` | Estados estructurados del complemento, proyectables como entradas de solo lectura en la base de sesión según las habilidades del personaje. |
| `cards` | Tarjetas OpenUI que pueden referenciar los agentes. |
| `attachments` | Array de tipos de adjuntos. |
| `settings` | Array de nodos de ajustes. |
| `i18n` | Opcional. Sustituye por idioma los textos traducibles ya declarados. |

El anfitrión invoca los callbacks locales con `handlers[exportName](event, api)`. Pueden devolver una Promise. Los registros locales incluyen el procesamiento de adjuntos y Assets dinámicos. Las suscripciones estáticas invocan una Action tipada exportada por un Skill del paquete receptor.

En el formato antiguo, `actions.handlers` asocia un ID como `show-count` con su nombre JavaScript en `globalThis.handlers`, por ejemplo `showCount`. El nombre admite hasta 64 caracteres ASCII entre letras, dígitos, `_` y `$`. El manejador recibe `api` como segundo argumento. Consulta [Plugins y Skills](foundations.md) para los servicios tipados y los campos Hook.

Los módulos se cargan por ruta interna del paquete en cada isolate. Cada archivo se evalúa una sola vez por isolate. La entrada registra los callbacks en `globalThis.handlers`. Use las formas estáticas `import` y `export` y rutas `./` o `../` a archivos `.js` o `.mjs` del mismo paquete firmado, con extensión y mayúsculas exactas. Puede integrar dependencias externas al empaquetar localmente. La inicialización de nivel superior es síncrona; invoque las API asíncronas del anfitrión desde los callbacks. Véase [JavaScript en varios archivos](getting-started.md#topic-4).

`api.environment` es una instantánea de solo lectura tomada al llamar. Puede contener `locale`, `session`, `room`, `chat`, `preset`, `agent` y el personaje `participant`. Sin contexto, los campos pueden valer `null` o faltar; por ejemplo, `app.ready` no tiene sesión. Una conversación ordinaria comparte UUID entre Chat y Room. En un elenco, la sesión Env pertenece al Room, al igual que las sesiones Chat y Search de cada personaje. El `chat` del evento identifica el Chat de la interacción actual. La sesión Preset se comparte por escenario; Fetch y los agentes temporales tienen sesiones por tarea. Véase [base de datos y estado](state.md).

En la gestión de complementos se puede definir el ámbito por escenario. Los de terceros se ejecutan por defecto en todos; se pueden incluir o excluir los elegidos. Al incluir únicamente los elegidos, se omiten los eventos sin escenario; al excluirlos, esos eventos siguen llegando. Los integrados son siempre globales. El anfitrión guarda la configuración; el paquete firmado y su `manifest.library` siguen siendo de solo lectura.

El ámbito se aplica a eventos, habilidades, adjuntos, ajustes y Hook y Asset invocados por URL. Si el complemento indica un escenario mediante la API Harness, el anfitrión también comprueba el destino. `api.Storage.getLibrary("sessions", {view: "presets"})` pagina según el ámbito. Eliminar un escenario no amplía automáticamente el ámbito.

<a id="topic-5"></a>

### Progreso de preparación del elenco

Escriba esta configuración en el manifiesto firmado. La clave es el identificador del personaje en el escenario y el valor es el máximo entero de su progreso, que empieza en 0.

```json
{
  "roomLoading": {
    "progress": { "ada": 7, "bryn": 10 }
  }
}
```

Al abrir la sala, el anfitrión lee los manifiestos activos y aplicables al escenario. Solo cuentan los personajes presentes en el Room. Se suman los máximos declarados por varios complementos para un mismo personaje. Cada personaje informa de su propio progreso del turno con `api.RoomLoading.roomProgress({progress})`; puede mantener o aumentar el valor. Informar del máximo completa la preparación. Los personajes sin límite declarado usan `api.RoomLoading.roomProgress({percent})` con un máximo de 100. Cada personaje decide cuándo informar de su progreso. Si el escenario pide una apertura, la completa antes de informar del máximo. El progreso del Room es la suma de los valores informados dividida por la suma de los máximos. En el ejemplo, si Ada indica 3 y Bryn 5, el progreso de la sala es `(3 + 5) / 17`.

Aunque haya declaraciones válidas, los personajes sin máximo declarado siguen confirmando que están listos. El Room se abre cuando todos están listos y termina la apertura. Sin declaraciones coincidentes, cada personaje y cada apertura tienen el mismo peso en el cálculo.

<a id="topic-6"></a>

## Localización

Conserve los textos de origen en el manifiesto y coloque las traducciones en `i18n.locales`. Use JSON Pointer RFC 6901 sensibles a mayúsculas, con índices de array desde 0. En un segmento del puntero, `~1` representa la barra y `~0` la virgulilla. Fragmento del [ejemplo de estado de guardia de sala](../../../../examples/room-status/plugin/manifest.jsonl).

```json
{
  "i18n": {
    "defaultLocale": "en",
    "locales": {
      "zh-Hans": {
        "/name": "房间值班状态",
        "/settings/0/title": "房间值班状态",
        "/settings/0/items/0/markdown": "记录每个房间最近一次核实的值班状态。",
        "/cards/0/title": "值班状态"
      }
    }
  }
}
```

El anfitrión solo admite punteros a campos de cadena existentes. `i18n.locales` debe tener al menos un diccionario no vacío. Cada traducción debe contener algún carácter distinto de espacio en blanco y cumplir el límite de longitud del campo. Campos admitidos:

- `name` y `description` de nivel superior.
- `name` y `description` de tipos de adjuntos; `title` y los textos de `labels` de las tarjetas; `description` de entradas de estado.
- `title`, `description` y `markdown` en línea de nodos de ajustes a cualquier nivel, así como `title` de las opciones.
- `title`, `description` y `instructions` de habilidades; `title` y `description` de herramientas; `title`, `description` y `markdownDescription` de todos los subesquemas del JSON Schema de parámetros, a cualquier profundidad. Por ejemplo, `/skills/0/display/report/title` traduce el nombre visible de la primera herramienta.

Identificadores, permisos, URL, valores de opciones, restricciones de esquema, programas y contenido de Assets independientes mantienen los valores originales. En las [tarjetas OpenUI](state.md#topic-4), referencie `$title` y `$labels` o añada traducciones a los datos de tarjeta en ejecución.

Las etiquetas BCP 47, de hasta 128 caracteres, se comparan sin distinguir mayúsculas. Por campo se prueba la etiqueta completa solicitada y sus padres, los alias de idioma de MiniRP, `defaultLocale` y sus padres y, finalmente, el texto de origen. Así, `zh-TW`, `zh-HK` y `zh-MO` pueden recurrir a `zh-Hant`; `zh-CN` y `zh` a `zh-Hans`; `pt-PT` y `pt` a `pt-BR`. En chino tiene prioridad la escritura simplificada o tradicional explícita. Con una extensión, `en-US-u-ca-gregory` prueba `en-US-u-ca`, `en-US` y `en`. Un idioma vacío o inválido empieza por el predeterminado. Para el mapa antiguo `titles`, el anfitrión prioriza el título encontrado en el diccionario nuevo y después prueba `titles` y el título original como antes. Al cambiar el idioma de la interfaz, se resuelven otra vez los textos sin modificar el manifiesto firmado.

<a id="topic-7"></a>

### Traducir texto en un manejador

Lea el idioma de `api.environment.locale` en cada callback. Ajustes y Actions usan el idioma de la interfaz. En llamadas de agentes se prioriza el idioma del turno, después el último de sesión guardado o de la interfaz y finalmente el inglés. En el inicio o en anfitriones antiguos puede faltar el idioma o estar vacío. Reutilice los diccionarios en el isolate, pero traduzca cada vez que necesite el texto.

`defineI18n` del SDK JavaScript sirve para notificaciones, errores y textos de tarjeta generados en ejecución. Empaquete el SDK con su código. `getLocale(api, fallback?)` lee el idioma del callback actual; si falta o es inválido usa el idioma indicado, o inglés si se omite. Al generar el manifiesto, `localePointer("cards", 0, "labels", "status")` construye rutas de traducción y escapa los caracteres.

```js
import { defineI18n, getLocale } from "@minirp/plugin-sdk";

const t = defineI18n({
    defaultLocale: "en",
    locales: {
        en: { progress: "{1} of {2} rooms checked" },
        "zh-Hans": { progress: "共 {2} 个房间，已检查 {1} 个" },
    },
});

globalThis.handlers = {
    async report(event, api) {
        return { message: t(getLocale(api), "progress", 2, 5) };
    },
};
```

En ejecución se sigue el mismo orden por clave. Si falta la traducción o está en blanco, continúa la búsqueda hasta el texto original del diccionario `source` opcional o la propia clave. Una clave vacía o en blanco devuelve una cadena vacía. Los marcadores numerados empiezan en `{1}` y se pueden repetir y reordenar. Un argumento ausente, `null` o `undefined` deja intacto el marcador. Números y booleanos se insertan como cadenas. El texto insertado se conserva literalmente; aplique el escape adecuado al incluirlo en HTML, Markdown o código OpenUI.

<a id="topic-8"></a>

## Eventos del anfitrión

Todos los eventos del anfitrión contienen `name`. La carga detallada de eventos de chat, herramientas y otros requiere `harness.read`. Sin ese permiso se sigue recibiendo el nombre y el entorno. Las extensiones integradas utilizan los permisos y eventos reservados a la aplicación.

| Nombre | Cuándo se activa y datos principales |
| --- | --- |
| `onAppReady` | Complemento cargado. Sin contexto de chat. |
| `onPluginEnabled` | Instalación o actualización correcta de un paquete activo, o reactivación por el usuario. |
| `onPluginCommand` | El usuario selecciona Ejecutar en los detalles del complemento, en Android o en la WebUI de escritorio. |
| `onChatLoaded` | Se abre un chat ordinario o un Chat de un Room de elenco. Para un elenco incluye `room`, `chat` y `preset`. |
| `onRoomLoaded` | Room de elenco listo y escenas accesibles. Incluye `room`, `preset`, `chats` y `config`. |
| `onChatChanged` | Apertura del inicio o cambio de escenario: `preset`, `config`. |
| `onChatTitle` | Título generado o actualizado: `id`, `name`. |
| `onRoomTitle` | Título de un Room de elenco generado o actualizado: `id`, `preset`, `name`. |
| `onLibraryChanged` | Cambio del directorio de sesiones o escenarios. Puede incluir `preset`. |
| `onPresetChanged` | Cambia la configuración del escenario actual: `config`. |
| `onPresetCreated` | Tras crear el escenario. El entorno incluye el identificador nuevo. Con `harness.read` también se pueden leer `preset` y `title`. |
| `onMessageUser` | Mensaje de usuario guardado: `agent`, `block`, `text` y opcionalmente punto de control o adjuntos. |
| `onMessageSystem` | Mensaje del sistema guardado: `agent`, `block`, `text`. |
| `onMessageCompleted` | Respuesta del agente terminada: `agent`, `text`. |
| `onTurnStarted` | Inicio de solicitud al modelo: `agent`, `block`. |
| `onTurnDelta` | Incremento de texto en transmisión: `block`, `text`. |
| `onTurnFinished` | Fin de solicitud al modelo: `agent`, `block`, `interrupted`. |
| `onTurnCancelled` | Operación del espacio de trabajo cancelada; puede incluir `request`. |
| `onToolStarted` | Inicio de ejecución de herramienta: `agent`, `block`, `name` (el nombre del evento sustituye al campo original), `arguments`. |
| `onToolFinished` | Fin de ejecución de herramienta: `agent`, `block`, `text`. |
| `onContextCompacted` | Compresión del historial del agente terminada. |
| `onWorldChanged` | Estado del mundo del Room guardado; `calendar` vale `{mode,date}`. Si se originó al escribir la fecha con Harness, `request` corresponde al resultado de la puesta en cola. |
| `onSkillActivated` | El modelo activa explícitamente un Skill por primera vez con `activateSkill`. Con `harness.read`, la carga incluye `agent` y `skill` de tipo SkillURL. |
| `onSettingsChanged` | Ajuste de este complemento guardado: `key`, `value`. |

Los ciclos de vida del turno del modelo y de las herramientas, así como la activación de Skills, se publican por los `Hooks` estándar. La activación predeterminada y la restaurada desde una sesión no vuelven a emitir `onSkillActivated`. Si OpenUI ya está activo por defecto para tarjetas, su primera activación explícita del modo de transmisión también dispara este Hook.

El procesamiento de adjuntos y los recursos dinámicos se entregan mediante las declaraciones de controladores locales del paquete. Los eventos se llaman `attachment.process` y `asset.requested`.

El `asset.changed` de un Asset observable se entrega mediante la ruta de suscripción de Actions. Véase [observar cambios de un Asset](actions-assets.md#topic-5).
