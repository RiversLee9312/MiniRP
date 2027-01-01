# Plugins y Skills

Cada capacidad pública usa el modelo estándar de Skill. Los nombres de Skill usan PascalCase. Actions, Hooks y sus parámetros usan camelCase. Ante cualquier duda, consulta `api.Skills.list()` y después `inspect(url)` tras la activación. Abre un Skill invocable con `open(url)`. Los agentes pasan la SkillURL de la lista a la herramienta del modelo `activateSkill`. Los plugins consultan directamente los Skills autorizados. Assets está activo de forma predeterminada para agentes autorizados.

## Nombres públicos

- El nombre de paquete de un plugin contiene de 1 a 150 letras ASCII minúsculas, dígitos o puntos. Empieza y termina con una letra o un dígito. Son válidos `example.reports2`, `7tools` y `example..reports`. El host reserva `base`, `minirp`, `minichat` y los espacios de nombres bajo los dos últimos con un punto.
- Los Skills, los tipos declarados e importados y sus alias locales usan PascalCase (`[A-Z][A-Za-z0-9]*`), como `RoomReports` y `SavedLine2`. Las Actions, los Hooks, los métodos, los parámetros y los campos usan camelCase (`[a-z][A-Za-z0-9]*`), como `readReport`, `onReport` y `roomId`. Tras la primera letra solo se admiten letras ASCII y dígitos. `room_reports`, `Saved_Line` y `room-id` son inválidos.
- En `api.Library`, `Library` es el nombre de un Skill. `Selector` denomina a un tipo y su constructor. `constructor`, `[Symbol.asyncIterator]` y las firmas de índice de TypeScript son elementos del lenguaje.
- El host todavía puede identificar paquetes firmados con un nombre anterior. Para publicar un paquete cuyo nombre anterior contiene un guion bajo, usa un nombre nuevo que cumpla las reglas. El nombre del paquete forma parte de la identidad firmada, por lo que también debes actualizar las URL y las declaraciones de dependencias.

## Ripgrep: búsqueda y edición

El patrón de búsqueda y `find` deben tener entre 1 y 1.048.576 unidades: unidades UTF-16 para texto o bytes para datos binarios.

Usa `await api.Ripgrep.search(options)` y `await api.Ripgrep.replace(options)` con exactamente uno de `string`, `blob`, `asset` o `path`. Los desplazamientos de texto usan unidades UTF-16 y los binarios, bytes. Los Blob conservan su MIME y el anfitrión comprueba el acceso a Asset y PathURL.

Para archivos grandes, busca un literal y pasa los valores `start`, `end` y `version` al reemplazo. ContainerFS procesa por flujo las ediciones por rango y verifica la versión antes de publicar. La búsqueda con expresiones regulares y el reemplazo con `find` cargan archivos normales de hasta 128 MiB en memoria. Usa claves de registro y JSON Pointer para `.library`. Las bibliotecas dañadas no se pueden editar como texto.

La búsqueda acepta `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset` y `mode`. Las coincidencias incluyen `start`, `end` y capturas; `mode: "files"` devuelve `files` paginado y `fileCount`.

Cada edición usa la entrada original: `{start,end,replace?,expect?}` reemplaza un intervalo semiabierto; posiciones iguales insertan y omitir el reemplazo elimina. `{find,replace?,all?}` exige por defecto una única coincidencia. Las ediciones regex usan `{find,regex:true,replace,all?}` y admiten `$1`, `$<name>`, `$&` y `$$`. Las ediciones inválidas o en conflicto fallan en la validación; `dryRun` no publica. En directorios se validan primero todos los destinos y después se confirma cada archivo de forma atómica. Una modificación concurrente o interrupción puede dejar archivos anteriores confirmados; el error identifica el PathURL fallido.

## Empezar con una llamada

Los plugins se desarrollan en TypeScript y se compilan a JavaScript al publicarlos. En Code Mode, los agentes usan PsychoScript para llamar a los Skills que han activado. Ambos tipos de cliente usan el mismo contrato de Skill.

Toda función pública se exporta mediante un Skill. Un plugin también puede registrar controladores internos y fuentes de eventos. Otro plugin solo puede invocar o suscribirse tras superar la comprobación de acceso del Skill que exporta la función. Conocer la URL no concede permisos.

## Declarar un Skill para otros plugins

Edita el registro `root` del almacén `manifest` en `manifest.library`. Este fragmento omite la identidad y el punto de entrada del plugin. El paquete de ejemplo se llama `example.reports`.

```json
{
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{"type": "asset", "href": "minirp://assets/example.reports/guide"}]
}
```

Cada Skill tiene una Library pública de solo lectura en su paquete. `manifest.skills` solo contiene sus AssetURL. La Library tiene seis tablas.

Define el nombre y el acceso en `metadata/root`. Guarda los contratos en `actions` y `hooks`, los tipos propios y externos en `exportedTypes` e `importedTypes` y las tarjetas en `cards`. El campo `guide` puede apuntar a otra Library mediante `{library,table}`.

Declara y referencia los tipos como `package.Skill.Type`. La clave de ambas tablas es el campo `id`, por ejemplo `example.reports.Reports.ShiftReport`. Los alias son locales al código TypeScript.

Para tipos del SDK o del mismo paquete usa `{id}`. Para otros paquetes, `dotnet run --project sdk/MiniRP.Plugin.Tool -- type identify <provider.plugin> <package.Skill.Type>` genera `{id, signer, version, digest}`. Guarda el archivo firmado original en `type-dependencies/<package>.plugin`. El empaquetador y el runtime verifican la firma, `metadata.version` y el resumen de las dependencias de tipos firmadas antes de generar la validación RPC para argumentos y resultados de Action y valores de Hook. `dependencies` vincula los paquetes que también se necesitan en tiempo de ejecución.

`metadata/root`

```json
{
  "name": "Reports", "version": 1, "title": "Reports", "summary": "Save and refresh reports.",
  "important": "Keep credentials out of reports.",
  "access": { "plugins": ["protected"] }
}
```

## Migrar desde una versión anterior

Registra el código en `globalThis.skills.Reports` y los manejadores locales en `globalThis.handlers`. El propietario publica Hooks con `api.Hooks.source(skillUrl)`.

Al actualizar un paquete firmado e instalado, conserva su ID corto, nombre de paquete y certificado de firma. Los paquetes antiguos permanecen deshabilitados hasta que se actualizan. Tras actualizar, el primer acceso con `api.Storage.getContainerAssetURL("plugin", {scope:scope})` a un ámbito que usaba la API `db` anterior migra los datos de ese ámbito. Abre `data.library` con `api.ContainerFS` y lee o actualiza el almacén `entries` con `api.Library` y las claves originales. Los registros migrados incluyen `content`, `revision` y `updatedAt`. El anfitrión verifica la migración antes de aplicar el cambio y conserva la base anterior para poder revertirlo. El contexto de la llamada determina `session`, `chat`, `room` y `preset`. Puedes seguir abriendo el `state.library` existente por separado.

`actions/<name>.assetResult` → `true` · `AssetURL` / `AssetURL[]`

En `actions/report`, usa `"presentation":{"arguments":"report-input","result":"report-output"}` para referenciar tarjetas de solo lectura en `cards` de la misma Library. Basta con uno de los dos campos.

## Elegir quién puede acceder

- `access.plugins` admite `private`, `protected`, `public` y un `{packageName, signer}` concreto. signer es la huella SHA-256 hexadecimal de 64 dígitos del certificado. El antiguo `*` significa público. `same-signer` usa la comparación anterior solo si ninguna parte indica grupo; de lo contrario también exige el mismo grupo.
- `access.visibility` añade otra restricción: `private` solo permite al propietario; `protected` exige el mismo grupo de confianza; `public` sigue exigiendo autorización de rol o plugin, ámbito de preset y permisos del recurso.
- El `groupId` del plugin usa formato de dominio inverso y por defecto es el nombre del paquete. El anfitrión verifica las huellas y rechaza un mismo grupo con otra firma. Un preset puede declarar un grupo del mismo formato, confiable solo dentro de ese preset; por defecto se aísla por UUID. Copiar un preset o coincidir en nombre no concede derechos del grupo. `base` está reservado.
- Los métodos reciben `(input, api)`. `api.Harness.selfUUID` y `callerUUID` identifican al sujeto actual y al llamador directo; `execution` y `callerExecution`, sus ejecuciones. Usa `await api.Harness.getCaller()` o `await api.Harness.getExecution(id)` para consultar la ejecución actual o la inmediatamente anterior. Las llamadas anidadas no heredan permisos de llamadores más lejanos. Los UUID no son credenciales.
- `access.agents` enumera los roles de agente. Si se omite, los agentes no ven el Skill. Para usarlo, un agente debe tener un rol de la lista y activar el Skill.
- Puedes combinar ambos grupos. El entorno de ejecución también comprueba la firma, el estado de instalación y el ámbito del preajuste. Para pasar un AssetURL, aún se deben cumplir las reglas de acceso del Asset.

## Encontrar y usar un Skill desde un plugin

Abre la Skill con `await api.Skills.open(nameOrURL)`. Si hay nombres repetidos, usa la SkillURL completa. Los Hooks son campos de solo lectura del cliente.

El anfitrión busca literales de texto en streaming con opciones de mayúsculas, contexto y paginación; las líneas de contexto muy largas requieren memoria. Las búsquedas con expresiones regulares y los reemplazos conservan el límite de tamaño por recurso. La sintaxis es similar a JavaScript, aunque algunos casos límite pueden diferir entre el anfitrión y el entorno local.

Harness y los plugins integrados siguen el mismo contrato. Registra las Actions públicas de C# y los campos de solo lectura `SkillHook<T>` en su Skill propietario. El descubrimiento, la vinculación, la ejecución, la lectura y las suscripciones comprueban los permisos vigentes en ese contrato. Los accesos directos usan el mismo cliente de Skill autorizado. Las direcciones internas y los permisos especiales no pueden saltarse el registro ni la autorización.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** Guarda el informe y devuelve el valor guardado. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Emite el último informe después de guardarlo. */
    readonly ready: HookField<{ line: string }>
}
```

Registra el código en `globalThis.skills.Reports` y los manejadores locales en `globalThis.handlers`. El propietario publica Hooks con `api.Hooks.source(skillUrl)`.

```ts
const skillUrl = {type:"skill",href:"minirp://skills/example.reports/Reports"} as const
const output = api.Hooks.source<Reports>(skillUrl)
await output.ready.emit({ line: "Relevo completado" })
```

Abre la Skill con `await api.Skills.open(nameOrURL)`. Si hay nombres repetidos, usa la SkillURL completa. Los Hooks son campos de solo lectura del cliente.

```ts
const reports = await api.Skills.open<Reports>(skillUrl)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "Relevo completado" })
const after = await update
```

`current()` lee el valor actual y devuelve `undefined` antes de la primera emisión. `next()` espera un valor nuevo emitido después de la llamada. El estado se guarda solo en memoria y se aísla por preajuste, instancia de instalación y campo. Recargar o reiniciar borra el estado. Para conservarlo, escríbelo en una Library.

## Elegir cómo consumir el flujo

```ts
for await (const report of api.Hooks.stateFlow(reports.ready)) {
    if (report.line === "Relevo completado") break
}
```

- `stateFlow(field)` ofrece `current()`. En la primera iteración lee el estado existente. Después agrupa los valores iguales y un consumidor lento solo ve el estado más reciente.
- `sharedFlow(field)` empieza a recibir nuevos valores en la primera solicitud del siguiente elemento. Conserva duplicados y no vuelve a emitir el estado actual. Cada iterador tiene su propio búfer de 64 valores y conserva el orden y prefijo originales; si llegan nuevos valores cuando el búfer está lleno, tras consumir el prefijo almacenado lanza `FlowGapError` (`code: "flow_gap"`, `needsResync: true`, `skipped` es la cantidad omitida) y cierra ese iterador, sin yield del hueco como valor de negocio. `stateFlow` sigue agrupando solo el estado más reciente.
- Termina el consumo con `break` o con `return()` del iterador. El anfitrión libera los lectores restantes al finalizar una llamada del plugin o una ejecución de `exec`. Un flujo activo no termina por sí solo.

`current()` lee el último estado, o `undefined` antes de la primera emisión. `next()` espera un valor nuevo. `api.Hooks.stateFlow(field)` entrega el estado actual y agrupa los cambios. `api.Hooks.sharedFlow(field)` entrega eventos nuevos, incluidos duplicados. Para recibir avisos entre turnos, pasa un Flow compatible del host a `api.Communications.subscribeFlow({flow})` y conserva su `id` para `unsubscribeFlow({id})`. Al reabrir la misma sesión se recupera la suscripción. Un aviso nuevo solicita la activación del agente si lo permiten la pausa y los permisos.

```ts
const reports = await api.Skills.open({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const flow = api.Hooks.sharedFlow(reports.ready)
const {id} = await api.Communications.subscribeFlow({flow})
return id
```

Cuando una suscripción Shared de `Library.watch` de una Room o Preset Library encuentra un historial de observación fuera de la ventana de retención, un reinicio de epoch o una discontinuidad del historial, la bandeja de entrada recibe un aviso de hueco solo con información de ubicación: `kind: "gap"`, `needsResync: true` y `reason` igual a `"retention"`, `"epoch"` o `"discontinuity"`. No lleva carga de negocio y la Library `flows` no tiene un valor falso para ese hueco. Tras emitir el aviso, el anfitrión avanza el cursor de la suscripción a la revisión actual; quien llama vuelve a leer la Library actual y después consume los eventos posteriores. Que el `seq` global del Hook journal salte entre distintas fuentes es normal y no se informa un hueco solo por números no contiguos.

## Distinguir las variantes de los argumentos y resultados

Declara de 2 a 32 variantes de objeto en una misma firma de método. Asigna a cada variante un campo obligatorio exclusivo o usa un campo obligatorio común con un valor literal distinto en cada variante.

```ts
type Source = { string: string } | { blob: Blob } | { asset: AssetURL } | { path: PathURL }
type Result = { kind: "ok", size: number } | { kind: "error", message: string }
interface Inspector {
  inspect(input: Source): Promise<Result>
}
```

Los complementos y Code Mode usan el mismo contrato. Se rechazan los campos obligatorios ausentes, las mezclas de variantes y los campos adicionales. Las URL indican el tipo de recurso sin conceder permisos. Envía los datos binarios directamente como Blob, Uint8Array o ArrayBuffer.

## Suscripciones estáticas

`actions.subscriptions` · `source: HookURL` → `target: {skill: SkillURL, method: string}`

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"skill":{"type":"skill","href":"minirp://skills/example.reader/Archive"},"method":"receive"}
}]
```

El entorno de ejecución controla en cada plugin su cola de entrega, los plazos y las excepciones. Antes de publicar una notificación Hook estática, reserva espacio en la cola para cada suscriptor pendiente; si alguna cola está llena, la publicación falla antes de producir efectos para que quien llama pueda reintentar, y ya no se acepta una notificación omitiendo una suscripción estática. Una suscripción no concede permisos de RPC al emisor ni añade permisos sobre Assets.

Los eventos del ciclo de vida del anfitrión también se asignan mediante `actions.subscriptions` a una Action del paquete que devuelva `Promise<void>`. Por ejemplo, asigna `minirp://hooks/minirp.app/chat-loaded` a `observe(input: {name: string})`. El anfitrión determina los campos accesibles según el ámbito del preajuste y los permisos, y entrega los que indique el parámetro del método. Las asociaciones antiguas de `hooks` del manifiesto se mantienen para llamadas locales. Si hay dos asociaciones para el mismo evento, prevalece la suscripción tipada.

## Leer la documentación cuando haga falta

Consulta `await api.Skills.inspect("CodeMode")` para los tipos comunes del SDK o pasa el nombre de otra Skill autorizada. Busca la entrada de `exportedTypes` o `importedTypes` por su clave completa `package.Skill.Type`.

```ts
await using doc = await api.Library.read(skill.documentation)
return (await Selector.where(Selector.key().eq("report")).select(doc.tables.actions).result())[0]
```

Usa `await using` para cerrar un ámbito de Library. Llama a `api.Library.read(url)` para leer o a `api.Library.modify(url)` para editar. Al salir del ámbito, `await using` llama automáticamente a `finish()` y confirma las modificaciones correctas. Una operación fallida de Library revierte la transacción. Obtén la URL con `api.Storage.getLibraryAssetURL(kind, scope)` o desde una referencia de documentación. El host vuelve a comprobar el acceso al usarla.

Consulta el [índice de Skills integrados](host-skills.md), [archivos y Libraries](library.md) y [empaquetado y verificación de firmas](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · **Español** · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
