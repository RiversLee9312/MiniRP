# Plugins y Skills

Cada capacidad pública usa el modelo estándar de Skill. Los nombres de Skill usan PascalCase. Actions, Hooks y sus parámetros usan camelCase. Ante cualquier duda, consulta `api.Skills.list()` y después `inspect(url)` tras la activación. Abre un servicio invocable con `open(url)`. Los agentes pasan la SkillURL de la lista a la herramienta del modelo `activateSkill`. Los plugins consultan directamente los Skills autorizados. Assets está activo de forma predeterminada para agentes autorizados.

## Ripgrep: búsqueda y edición

El patrón de búsqueda y `find` deben tener entre 1 y 1.048.576 unidades: unidades UTF-16 para texto o bytes para datos binarios.

Usa `await api.Ripgrep.search(options)` y `await api.Ripgrep.replace(options)` con exactamente uno de `string`, `blob`, `asset` o `path`. Los desplazamientos de texto usan unidades UTF-16 y los binarios, bytes. Los Blob conservan su MIME y el anfitrión comprueba el acceso a Asset y PathURL.

Para archivos grandes, busca un literal y pasa los valores `start`, `end` y `version` al reemplazo. ContainerFS procesa por flujo las ediciones por rango y verifica la versión antes de publicar. La búsqueda con expresiones regulares y el reemplazo con `find` cargan archivos normales de hasta 128 MiB en memoria. Usa claves de registro y JSON Pointer para `.library`. Las bibliotecas dañadas no se pueden editar como texto.

La búsqueda acepta `pattern`, `regex`, `caseSensitive`, `before`, `after`, `limit`, `offset` y `mode`. Las coincidencias incluyen `start`, `end` y capturas; `mode: "files"` devuelve `files` paginado y `fileCount`.

Cada edición usa la entrada original: `{start,end,replace?,expect?}` reemplaza un intervalo semiabierto; posiciones iguales insertan y omitir el reemplazo elimina. `{find,replace?,all?}` exige por defecto una única coincidencia. Las ediciones regex usan `{find,regex:true,replace,all?}` y admiten `$1`, `$<name>`, `$&` y `$$`. Las ediciones inválidas o en conflicto fallan en la validación; `dryRun` no publica. En directorios se validan primero todos los destinos y después se confirma cada archivo de forma atómica. Una modificación concurrente o interrupción puede dejar archivos anteriores confirmados; el error identifica el PathURL fallido.

## Empezar con una llamada

Los plugins se desarrollan en TypeScript y se compilan a JavaScript al publicarlos. En Code Mode, los agentes usan PsychoScript para llamar a los Skills que han activado. Ambos tipos de cliente usan el mismo contrato de servicio.

Toda función pública se exporta mediante un Skill. Un plugin también puede registrar controladores internos y fuentes de eventos. Otro plugin solo puede invocar o suscribirse tras superar la comprobación de acceso del Skill que exporta la función. Conocer la URL no concede permisos.

## Declarar un Skill para otros plugins

Edita el registro `root` del almacén `manifest` en `manifest.library`. Este fragmento omite la identidad y el punto de entrada del plugin. El paquete de ejemplo se llama `example.reports`.

```json
{
  "actions": {
    "services": { "reports": { "source": "index.ts", "interface": "Reports" } }
  },
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{
    "name": "Reports",
    "description": "Guarda y actualiza informes.",
    "important": "Mantén las credenciales fuera de los informes.",
    "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" },
    "access": { "plugins": ["protected"] },
    "service": { "type": "action", "href": "minirp://actions/example.reports/reports" }
  }]
}
```

Cada servicio público pertenece a un único Skill. Si solo emite eventos, basta con declarar campos de evento de solo lectura en su interfaz. El campo `access` del Skill fija las reglas de acceso al servicio. La Library de documentación es pública. Mantén fuera de ella la información privada.

## Migrar desde una versión anterior

La publicación rechaza los campos antiguos `skills[].exports`, `skills[].tools`, `agents` e `instructions`. Convierte las operaciones en métodos de servicio TypeScript, coloca los roles en `access.agents` y documenta los pasos y parámetros en la Library correspondiente. Llama a cada método por su nombre, como en `(await api.Skills.open({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })).report({line:"Relevo completado"})`. Los nombres se resuelven dentro del Skill actual.

Al actualizar un paquete firmado e instalado, conserva su ID corto, nombre de paquete y certificado de firma. Los paquetes antiguos permanecen deshabilitados hasta que se actualizan. Tras actualizar, el primer acceso con `api.Storage.getContainer("plugin", scope)` a un ámbito que usaba la API `db` anterior migra los datos de ese ámbito. Abre `data.library` con `api.ContainerFS` y lee o actualiza el almacén `entries` con `api.Library` y las claves originales. Los registros migrados incluyen `content`, `revision` y `updatedAt`. El anfitrión verifica la migración antes de aplicar el cambio y conserva la base anterior para poder revertirlo. El contexto de la llamada determina `session`, `chat`, `room` y `preset`. Puedes seguir abriendo el `state.library` existente por separado.

Para devolver recursos autorizados, enumera en `assetResults` los métodos que devuelven un AssetURL o un arreglo de AssetURL. El anfitrión comprueba los recursos devueltos y solo habilita los recursos de entrada durante la llamada actual. Para devolver un archivo del almacén del plugin que siga abierto, su identificador de acceso debe tener los permisos `read` y `ownership`. Antes de que termine la llamada, el anfitrión copia el contenido a una instantánea de solo lectura que el agente actual puede leer durante siete días. Los resultados temporales de Media o Network se pueden devolver del mismo modo. Los archivos del contenedor de trabajo o gestionados por el anfitrión no se pueden delegar así.

Para mostrar tarjetas, usa nombres de métodos como claves de `display` y configura títulos traducidos y referencias `presentation` a tarjetas de solo lectura. `assetResults` y `display` deben apuntar a métodos del contrato de servicio. `stateEntries` y `cards` siguen limitando las proyecciones de estado y las tarjetas disponibles.

## Elegir quién puede acceder

- `access.plugins` admite `private`, `protected`, `public` y un `{packageName, signer}` concreto. signer es la huella SHA-256 hexadecimal de 64 dígitos del certificado. El antiguo `*` significa público. `same-signer` usa la comparación anterior solo si ninguna parte indica grupo; de lo contrario también exige el mismo grupo.
- `access.visibility` añade otra restricción: `private` solo permite al propietario; `protected` exige el mismo grupo de confianza; `public` sigue exigiendo autorización de rol o plugin, ámbito de preset y permisos del recurso.
- El `groupId` del plugin usa formato de dominio inverso y por defecto es el nombre del paquete. El anfitrión verifica las huellas y rechaza un mismo grupo con otra firma. Un preset puede declarar un grupo del mismo formato, confiable solo dentro de ese preset; por defecto se aísla por UUID. Copiar un preset o coincidir en nombre no concede derechos del grupo. `base` está reservado.
- Los métodos reciben `(input, api)`. `api.Harness.selfUUID` y `callerUUID` identifican al sujeto actual y al llamador directo; `execution` y `callerExecution`, sus ejecuciones. Usa `await api.Harness.getCaller()` o `await api.Harness.getExecution(id)` para consultar la ejecución actual o la inmediatamente anterior. Las llamadas anidadas no heredan permisos de llamadores más lejanos. Los UUID no son credenciales.
- `access.agents` enumera los roles de agente. Si se omite, los agentes no ven el Skill. Para usarlo, un agente debe tener un rol de la lista y activar el Skill.
- Puedes combinar ambos grupos. El entorno de ejecución también comprueba la firma, el estado de instalación y el ámbito del preajuste. Para pasar un AssetURL, aún se deben cumplir las reglas de acceso del Asset.

## Encontrar y usar un Skill desde un plugin

El servicio declara las Actions como métodos que devuelven Promises y los flujos como campos de solo lectura. Importa `HookField` explícitamente desde el SDK. Solo tiene `current()` y `next()`. Los adaptadores Flow del SDK implementan el protocolo estándar de iteración asíncrona.

El anfitrión busca literales de texto en streaming con opciones de mayúsculas, contexto y paginación; las líneas de contexto muy largas requieren memoria. Las búsquedas con expresiones regulares y los reemplazos conservan el límite de tamaño por recurso. La sintaxis es similar a JavaScript, aunque algunos casos límite pueden diferir entre el anfitrión y el entorno local.

Harness y los plugins integrados siguen el mismo contrato. Registra las Actions públicas de C# y los campos de solo lectura `SkillHook<T>` en su Skill propietario. El descubrimiento, la vinculación, la ejecución, la lectura y las suscripciones comprueban los permisos vigentes en ese contrato. Los accesos directos usan el mismo Stub autorizado. Las direcciones internas y los permisos especiales no pueden saltarse el registro ni la autorización.

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** Guarda el informe y devuelve el valor guardado. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Emite el último informe después de guardarlo. */
    readonly ready: HookField<{ line: string }>
}
```

El plugin emisor implementa `report` en `globalThis.services.reports`. El productor abre un `StateSource<T>` de solo escritura mediante la URL de su servicio. Cada campo solo admite `emit`. La Promise se resuelve cuando el anfitrión acepta el estado, sin esperar a los consumidores.

```ts
const service = {type:"action", href:"minirp://actions/example.reports/reports"} as const
const output = api.Hooks.source<Reports>(service)
await output.ready.emit({ line: "Relevo completado" })
```

El plugin consumidor obtiene el mismo Stub con `api.Actions.stub<Reports>(service)` o `await api.Skills.open<Reports>(skill.url)`. Usa `async` y `await` para gestionar los resultados y errores de las Actions.

```ts
const reports = api.Actions.stub<Reports>(service)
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

En `actions.subscriptions` del receptor, asigna la URL del campo a una Action declarada en el paquete receptor. La URL del campo y su contrato se encuentran en `hooks/<fieldName>` de la Library de documentación. El campo del ejemplo usa la clave `hooks/ready`. El método `receive(input: {line: string}): Promise<void>` pertenece al servicio receptor `archive`, que requiere su propio Skill, reglas de acceso y documentación. Los valores primitivos y los arreglos se pasan a la Action como `{value: T}`.

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"service":{ "type": "action", "href": "minirp://actions/example.reader/archive" },"method":"receive"}
}]
```

El entorno de ejecución controla en cada plugin su cola de entrega, los plazos y las excepciones. Antes de publicar una notificación Hook estática, reserva espacio en la cola para cada suscriptor pendiente; si alguna cola está llena, la publicación falla antes de producir efectos para que quien llama pueda reintentar, y ya no se acepta una notificación omitiendo una suscripción estática. Una suscripción no concede permisos de RPC al emisor ni añade permisos sobre Assets.

Los eventos del ciclo de vida del anfitrión también se asignan mediante `actions.subscriptions` a una Action del paquete que devuelva `Promise<void>`. Por ejemplo, asigna `minirp://hooks/minirp.app/chat-loaded` a `observe(input: {name: string})`. El anfitrión determina los campos accesibles según el ámbito del preajuste y los permisos, y entrega los que indique el parámetro del método. Las asociaciones antiguas de `hooks` del manifiesto se mantienen para llamadas locales. Si hay dos asociaciones para el mismo evento, prevalece la suscripción tipada.

## Leer la documentación cuando haga falta

La Library de documentación usa cuatro almacenes: `documentation/root` contiene una guía no vacía, `actions/<actionName>` los contratos de Action, `hooks/<fieldName>` los contratos de Hook sin prefijo `event:` y `properties/<propertyName>` las propiedades locales. El autor aporta `description`, `usage` opcional y la lista de cadenas `examples`; al publicar, el empaquetador rellena los campos de contrato desde el servicio TypeScript compilado y rechaza registros ausentes, extra, renombrados o que no coincidan. La versión 3 nunca lee el almacén antiguo `methods`.

```ts
await using doc = await api.Library.read(skill.documentation)
return await doc.get("actions", "report")
```

Usa `await using` para cerrar un ámbito de Library. Llama a `api.Library.read(url)` para leer o a `api.Library.transform(url)` para editar. Al salir del ámbito, `await using` llama automáticamente a `finish()` y confirma las modificaciones correctas. Una operación fallida de Library revierte la transacción. Obtén la URL con `api.Storage.getLibrary(kind, scope)` o desde una referencia de documentación. El host vuelve a comprobar el acceso al usarla.

Consulta el [índice de Skills integrados](host-skills.md), [archivos y Libraries](library.md) y [empaquetado y verificación de firmas](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · **Español** · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
