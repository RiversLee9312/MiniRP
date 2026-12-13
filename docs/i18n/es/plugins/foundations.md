# Plugins y Skills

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
    "name": "reports",
    "description": "Guarda y actualiza informes.",
    "important": "Mantén las credenciales fuera de los informes.",
    "documentation": "minirp://assets/example.reports/guide",
    "access": { "plugins": ["same-signer"] },
    "service": "minirp://actions/example.reports/reports"
  }]
}
```

Cada servicio público pertenece a un único Skill. Si solo emite eventos, basta con declarar campos de evento de solo lectura en su interfaz. El campo `access` del Skill fija las reglas de acceso al servicio. La Library de documentación es pública. Mantén fuera de ella la información privada.

## Migrar desde una versión anterior

La publicación rechaza los campos antiguos `skills[].exports`, `skills[].tools`, `agents` e `instructions`. Convierte las operaciones en métodos de servicio TypeScript, coloca los roles en `access.agents` y documenta los pasos y parámetros en la Library correspondiente. Llama a cada método por su nombre, como en `skills["room-status-status"].report({line:"Relevo completado"})`. Los nombres se resuelven dentro del Skill actual.

Al actualizar un paquete firmado e instalado, conserva su ID corto, nombre de paquete y certificado de firma. Los paquetes antiguos permanecen deshabilitados hasta que se actualizan. Tras actualizar, el primer acceso con `storage.plugin(scope)` a un ámbito que usaba la API `db` anterior migra los datos de ese ámbito. Abre `data.library` con `containerFS` y lee o actualiza el almacén `entries` con `library` y las claves originales. Los registros migrados incluyen `content`, `revision` y `updatedAt`. El anfitrión verifica la migración antes de aplicar el cambio y conserva la base anterior para poder revertirlo. El contexto de la llamada determina `session`, `chat`, `room` y `preset`. Puedes seguir abriendo el `state.library` existente por separado.

Para devolver recursos autorizados, enumera en `assetResults` los métodos que devuelven un AssetURL o un arreglo de AssetURL. El anfitrión comprueba los recursos devueltos y solo habilita los recursos de entrada durante la llamada actual. Para devolver un archivo del almacén del plugin que siga abierto, su identificador de acceso debe tener los permisos `read` y `ownership`. Antes de que termine la llamada, el anfitrión copia el contenido a una instantánea de solo lectura que el agente actual puede leer durante siete días. Los resultados temporales de Media o Network se pueden devolver del mismo modo. Los archivos del contenedor de trabajo o gestionados por el anfitrión no se pueden delegar así.

Para mostrar tarjetas, usa nombres de métodos como claves de `display` y configura títulos traducidos y referencias `presentation` a tarjetas de solo lectura. `assetResults` y `display` deben apuntar a métodos del contrato de servicio. `stateEntries` y `cards` siguen limitando las proyecciones de estado y las tarjetas disponibles.

## Elegir quién puede acceder

- `access.plugins` admite `"same-signer"`, un par `{packageName, signer}` específico y el valor explícito `"*"`. La huella de firma es un valor SHA-256 de 64 dígitos hexadecimales.
- `access.agents` enumera los roles de agente. Si se omite, los agentes no ven el Skill. Para usarlo, un agente debe tener un rol de la lista y activar el Skill.
- Puedes combinar ambos grupos. El entorno de ejecución también comprueba la firma, el estado de instalación y el ámbito del preajuste. Para pasar un AssetURL, aún se deben cumplir las reglas de acceso del Asset.

## Encontrar y usar un Skill desde un plugin

El servicio declara las Actions como métodos que devuelven Promises y los flujos como campos de solo lectura. Importa `AsyncIterable` explícitamente desde el SDK. Solo tiene `current()` y `next()`. Los adaptadores Flow del SDK implementan el protocolo estándar de iteración asíncrona.

```ts
import type { AsyncIterable } from "@minirp/plugin-sdk"

interface Reports {
    /** Guarda el informe y devuelve el valor guardado. */
    report(input: { line: string }): Promise<{ line: string }>
    /** Emite el último informe después de guardarlo. */
    readonly ready: AsyncIterable<{ line: string }>
}
```

El plugin emisor implementa `report` en `globalThis.services.reports`. El productor abre un `StateSource<T>` de solo escritura mediante la URL de su servicio. Cada campo solo admite `emit`. La Promise se resuelve cuando el anfitrión acepta el estado, sin esperar a los consumidores.

```ts
const service = "minirp://actions/example.reports/reports"
const output = api.hooks.source<Reports>(service)
await output.ready.emit({ line: "Relevo completado" })
```

El plugin consumidor obtiene el mismo Stub con `api.actions.stub<Reports>(service)` o `await api.skills.open<Reports>(skill.url)`. Usa `async` y `await` para gestionar los resultados y errores de las Actions.

```ts
const reports = api.actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "Relevo completado" })
const after = await update
```

`current()` lee el valor actual y devuelve `undefined` antes de la primera emisión. `next()` espera un valor nuevo emitido después de la llamada. El estado se guarda solo en memoria y se aísla por preajuste, instancia de instalación y campo. Recargar o reiniciar borra el estado. Para conservarlo, escríbelo en una Library.

## Elegir cómo consumir el flujo

```ts
for await (const report of api.hooks.stateFlow(reports.ready)) {
    if (report.line === "Relevo completado") break
}
```

- `stateFlow(field)` ofrece `current()`. En la primera iteración lee el estado existente. Después agrupa los valores iguales y un consumidor lento solo ve el estado más reciente.
- `sharedFlow(field)` empieza a recibir nuevos valores en la primera solicitud del siguiente elemento. Conserva duplicados y no vuelve a emitir el estado actual. Cada iterador tiene su propio búfer de 64 valores y descarta el más antiguo si se llena.
- Termina el consumo con `break` o con `return()` del iterador. El anfitrión libera los lectores restantes al finalizar una llamada del plugin o una ejecución de `exec`. Un flujo activo no termina por sí solo.

Tras activar el Skill, los agentes usan el mismo Stub y los mismos campos. En Code Mode, usa `hooks.stateFlow` y `hooks.sharedFlow`. Para recibir avisos entre turnos, suscríbete explícitamente con el Skill communications y cancela la suscripción con él. Los avisos y el estado actual se gestionan por separado.

```ts
const info = await inspect_skill("example-reports")
const reports = actions.stub(info.service)
await hooks.watch(reports.ready)
// Para cancelar la suscripción, llama a await hooks.unwatch(reports.ready)
```

## Suscripciones estáticas

En `actions.subscriptions` del receptor, asigna la URL del campo a una Action declarada en el paquete receptor. Busca el nombre del servicio y la URL del campo en el almacén `methods` de la Library de documentación. La clave del campo de ejemplo es `event:ready`. El método `receive(input: {line: string}): Promise<void>` pertenece al servicio receptor `archive`, que requiere su propio Skill, reglas de acceso y documentación. Los valores primitivos y los arreglos se pasan a la Action como `{value: T}`.

```json
{
  "minirp://hooks/example.reports/ready": {
    "service": "minirp://actions/example.reader/archive",
    "method": "receive"
  }
}
```

El entorno de ejecución controla en cada plugin su cola de entrega, los plazos y las excepciones. Si la cola está llena, omite esa entrega estática. Una suscripción no concede permisos de RPC al emisor ni añade permisos sobre Assets.

Los eventos del ciclo de vida del anfitrión también se asignan mediante `actions.subscriptions` a una Action del paquete que devuelva `Promise<void>`. Por ejemplo, asigna `minirp://hooks/minirp.app/chat-loaded` a `observe(input: {name: string})`. El anfitrión determina los campos accesibles según el ámbito del preajuste y los permisos, y entrega los que indique el parámetro del método. Las asociaciones antiguas de `hooks` del manifiesto se mantienen para llamadas locales. Si hay dos asociaciones para el mismo evento, prevalece la suscripción tipada.

## Leer la documentación cuando haga falta

La Library de documentación debe incluir una descripción de texto no vacía en el registro `root` del almacén `documentation`, por ejemplo, `{"body":"El evento ready avisa a los suscriptores tras actualizar el informe."}`. Añade allí el uso, las restricciones y los ejemplos. Al publicar, el anfitrión copia la interfaz TypeScript, JSDoc y las referencias a Hooks al almacén `methods` de la copia firmada y conserva los demás almacenes del autor. Reserva `methods` para el compilador. Las entradas de RPC se buscan por nombre de método y los Hooks por claves como `event:ready`.

```ts
const doc = await api.library.open(skill.documentation)
try {
    return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("report"))
} finally {
    await doc.close()
}
```

El agente llama primero a `activate_skill` y usa `await inspect_skill(id)` en su siguiente `exec` para obtener la URL de documentación. Lee los registros necesarios con `skills.library.transaction`. Solo los meta-Skills skill-management y codemode proporcionan herramientas al modelo.

Consulta el [índice de Skills integrados](host-skills.md), [archivos y Libraries](library.md) y [empaquetado y verificación de firmas](packaging.md).

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · [繁體中文](../../zh-TW/plugins/foundations.md) · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · **Español** · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
