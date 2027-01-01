<a id="topic-1"></a>

# Empaquetar, instalar y depurar

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · **Español** · [Français](../../fr/plugins/packaging.md) · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Crear el certificado, empaquetar y verificar la firma

Ejecuta los comandos en la raíz del proyecto. Usa un certificado local para desarrollo o tu propio PKCS#12 para publicar. Para compartir Assets `protected`, establece el mismo groupId en los manifiestos y firma los paquetes con el mismo certificado. Guarda copias del certificado y la clave privada: actualizar un paquete instalado requiere el mismo certificado.

En macOS ARM64, la herramienta de empaquetado carga los archivos PFX en memoria. Usa un PFX que contenga únicamente la clave privada de firma deseada. Puede incluir la cadena de certificados completa. La herramienta rechaza las identidades de firma múltiples para evitar usar el certificado equivocado en una actualización.

1. Defina `MINIRP_SIGNING_PASSWORD` en el terminal actual; la herramienta de firma lee la contraseña del entorno. Guarde las claves fuera del directorio del paquete. El `.gitignore` del repositorio excluye `.keys/` y `.pfx`.
2. Prepare el directorio y genere el certificado con su clave privada. Ejemplo en PowerShell:

       New-Item -ItemType Directory -Force .keys, artifacts/plugins
       dotnet run --project sdk/MiniRP.Plugin.Tool -- certificate .keys/dev.pfx

3. Empaquete y compruebe el nombre del paquete y la huella SHA-256 del certificado.

       dotnet run --project sdk/MiniRP.Plugin.Tool -- pack examples/stream-assets/plugin .keys/dev.pfx artifacts/plugins/stream-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- verify artifacts/plugins/stream-example.plugin

La herramienta no sobrescribe archivos existentes. Use un nombre nuevo o mueva el paquete anterior. El ZIP admite hasta 128 MiB tanto comprimido como descomprimido y hasta 256 entradas. La firma CMS separada se guarda en `META-INF/minichat.p7s`. La entrada de firma consta de bytes UTF-8 y la primera línea es `MCPLUGIN/2`. Siguen las entradas por orden ordinal ascendente de nombre. Cada línea contiene el SHA-256 hexadecimal en mayúsculas, un tabulador, el nombre exacto y LF; el LF final es obligatorio. La entrada de firma se excluye del resumen. El certificado acredita al firmante; se admiten certificados autofirmados.

Con una entrada `.mjs`, coloque los archivos importados en sus rutas dentro de las fuentes o vincúlelos a las rutas internas del paquete en el borrador. Todos los módulos se firman. El empaquetado verifica el manifiesto y los límites de archivos; las importaciones y la ejecución se verifican al depurar o ejecutar el complemento instalado. Invoque una Action que use el código importado y compruebe el resultado. Véase [JavaScript en varios archivos](getting-started.md#topic-4).

<a id="topic-3"></a>

## Instalar y verificar

- En Android o en la WebUI de escritorio, abre Ajustes → Complementos y selecciona un archivo `.plugin` firmado. Comprueba el nombre del paquete, la huella, los permisos y los orígenes de red antes de confirmar.
- En los detalles de un complemento de terceros puedes activarlo, desactivarlo, cambiar el ámbito del preajuste, exportar el paquete firmado original o desinstalarlo. Los complementos integrados permanecen activos y no tienen un paquete independiente. Si un complemento activo en el preajuste actual ofrece un comando de ejecución, elige Ejecutar en sus detalles. Allí también se abren los ajustes y las páginas Markdown declaradas.
- `stream-example` → `sizes.library` → `sizes` → `api.environment.chat + "/last-size"`
- Para migrar un paquete antiguo, usa `manifest.library` y conserva el nombre del paquete, el ID corto y el certificado. Actualiza los Skills y sus documentos según la [guía de migración](foundations.md) y vuelve a firmar. Las bases antiguas sin firma se guardan separadas de las identidades firmadas.

<a id="topic-4"></a>

## Escenario propietario

Antes de firmar un complemento de un escenario, escriba `presetId` en `manifest.library` con el UUID del escenario en minúsculas. El anfitrión rellena ese campo en los proyectos de complemento creados y publicados por PresetAgent. Tanto el paquete del escenario como la partida incluyen los paquetes firmados originales que le pertenecen. La importación vuelve a verificar las firmas y limita por defecto al escenario los complementos recién instalados. La pertenencia determina la exportación; el anfitrión sigue gestionando el ámbito de ejecución. En borradores antiguos publicados, los registros locales de despliegue permiten comprobar la pertenencia y la firma.

<a id="topic-5"></a>

## Depurar y publicar

PresetAgent gestiona los borradores del escenario actual con `PluginDev.projectList`, `projectOpen` y `projectCreate`. Si necesitas activar la Skill, llama por separado a `activateSkill` con `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}` y abre el borrador correspondiente en la siguiente solicitud al modelo. Cierra todos los archivos del borrador antes de cambiar de proyecto o ejecutar las comprobaciones siguientes.

```js
const dev = await api.Skills.open("PluginDev")
return await dev.pluginDebug({})
```

Esa llamada firma, valida y carga el borrador. Una carga correcta solo demuestra que la entrada se puede cargar; invoca el Skill para comprobar el comportamiento. Para probar un controlador interno, indica la URL Hook del borrador como `handler` y pasa en `event` los campos que necesita. El evento predeterminado es `actions.invoke`. `result` contiene el resultado de la invocación directa. Para probar un Skill, llama a su cliente de Skill desde un plugin autorizado o activa el Skill como agente con un rol compatible y llámalo en Code Mode. Consulta [desarrollar en un proyecto de complemento del escenario](getting-started.md#topic-2).

El parámetro opcional `handler` de una invocación de depuración es una HookURL de un controlador declarado en el mismo paquete. Usa `parseURL("minirp://hooks/<owner>/<handler>", "hook")` con el nombre de paquete y el ID reales, o reutiliza el objeto HookURL correspondiente ya obtenido. El host establece `event.url` del evento de depuración como objeto HookURL.

La depuración ordinaria de un borrador proporciona `preset` y el `session` de esa llamada. Da acceso a ajustes y bases aislados y a los recursos y Actions del proyecto. Para tarjetas con estado `chat` o `room`, use una llamada `api.OpenUI.preview` con `handler` para inicializar datos antes de renderizar. Las funciones que necesitan red real, selector de archivos, modelo, Harness u otro complemento deben verificarse tras instalar desde su punto de entrada.

Si la captura se realiza correctamente, `api.OpenUI.preview` puede devolver la `assetUrl` del PNG. Lee el archivo con `api.Assets.openRead` y ciérralo al terminar.

Si no está disponible un ámbito de base de datos, el acuse indica el ámbito solicitado y el disponible en el evento. Pruebe las Actions que requieran `chat` o `room` desde una entrada con ese contexto. La vista previa de tarjetas permite inicializar datos aislados de chat.

<a id="topic-6"></a>

### Verificar el complemento desplegado

1. Si el usuario pide explícitamente publicar, llame a `pluginPublish`. Para una prueba autónoma, pase `handler`, `event` y `expectedResultJson` ya verificados en el borrador. El anfitrión prueba el borrador firmado con datos aislados antes de instalarlo. Si se omite `handler`, verifica que se pueda cargar el script. Las actualizaciones conservan los ajustes; compruebe especialmente el acceso del escenario actual al complemento.

   En la primera ejecución de `pluginDebug`, omita el resultado esperado y compruebe el valor real. Si el resultado es `{"ok":true,"result":{"count":2}}`, pase `"expectedResultJson":"{\"count\":2}"` al publicar. El anfitrión analiza el JSON y compara exactamente los campos, tipos y orden de los arrays. Las llamadas existentes también pueden usar `expectedResult` con un valor JSON directo. Envíe solo uno de los dos campos.
2. Elija un punto de entrada real y datos de prueba. Para una Skill de ChatAgent, pida al personaje que informe «relevo completado» y muestre la tarjeta en un chat de prueba del escenario de destino. Compruebe la traza y el texto de la tarjeta. PresetAgent puede activar e invocar sus propias habilidades. Para un complemento que declara `plugin.command`, selecciona Ejecutar en sus detalles en Android o en la WebUI de escritorio. Para ajustes, adjuntos o eventos del anfitrión, abra los ajustes, seleccione un adjunto de prueba o provoque el evento correspondiente.
3. Compruebe el resultado que interesa al usuario. Vuelva a leer el estado guardado; para una notificación, observe el mensaje recibido o el cambio efectivo en el otro agente. Registre el punto de entrada, los datos, el resultado esperado y el observado. Los acuses `queued` y `accepted` solo indican puesta en cola.

La publicación devuelve `id`, `packageName`, `enabled`, `scope` y `verification`. Tras instalar, el anfitrión repite la prueba con datos aislados nuevos e indica en `verification` el `generation` realmente probado y el resultado. `verification.ok:false` significa que se instaló el complemento pero falló la comprobación posterior. Pase los mismos argumentos a `pluginVerify` para volver a probar el código instalado con las restricciones de aislamiento del borrador.

Si hay diferencias, el acuse identifica la etapa fallida e incluye completos los tipos y contenidos del JSON esperado y real sin truncar el diagnóstico. Compruebe campos, tipos y orden de arrays. Si se esperaba una cadena pero se obtuvo un objeto o array, revise si se pasó texto JSON serializado a `expectedResult`. Cuando un error se devuelve como resultado de `exec`, solo la proyección de `exec` al modelo lo comprime al presupuesto y ofrece una URL de Asset con el resultado completo.

La publicación y la reparación del proyecto las realiza PresetAgent en el mismo escenario. PresetAgent puede probar sus propias entradas. Para otro rol o una interacción en el cliente, indique dónde actuar y qué debería verse. Marque como pendientes los comportamientos sin probar. Si hay diferencias, corrige y vuelve a probar en el mismo proyecto de complemento usando el valor real o el síntoma visible.

<a id="topic-7"></a>

### Diagnóstico manual

Detecte primero errores de manifiesto y firma con el empaquetador. Compruebe por separado instalación, Hook, lectura y cancelación. Para recursos grandes prefiera `api.Assets.openRead`, procese por bloques y cancele el lector al salir. Conserve datos entre llamadas o procesos con `api.Library` y cachés regenerables en variables de módulo. Para compartir entre dos complementos, pruebe el mismo certificado, certificados distintos y Asset privado.

El anfitrión comunica los fallos mediante `plugin_error`, con el identificador corto del complemento y el mensaje de error. Gestione explícitamente los rechazos de Promise de las API del anfitrión en los callbacks. Un Hook y la generación de recursos del mismo complemento pueden intercalarse. Tenga en cuenta el orden entre los `await` al actualizar estado compartido. Para actualizaciones y reproducciones, registre la versión de API del SDK, el nombre del paquete, la huella del certificado y las Hook URL pertinentes.

## Actualizar complementos antiguos

El empaquetador escribe siempre `skillContractVersion: 5` en el manifiesto firmado; los tiempos de ejecución y lectores de paquetes normales rechazan versiones anteriores antes de leer la guía antigua o ejecutar JavaScript. El archivo firmado original y la identidad del firmante no cambian. Para obtener un borrador v5 editable a partir de un paquete firmado antiguo auténtico, usa el comando explícito de migración sin conexión mientras el plugin antiguo permanece desactivado:

```sh
dotnet run --project sdk/MiniRP.Plugin.Tool -- migrate <legacy.plugin> <new-draft-dir> [expected-signer-fingerprint]
```

Solo esta entrada explícita lee la guía antigua; rechaza firmas incorrectas, guías dañadas y destinos ocupados, y nunca ejecuta JavaScript antiguo. Empaqueta y verifica el borrador con el firmante original; otro firmante se rechaza. Conserva el archivo original y los datos. Si una suscripción antigua carece del contrato actual o de autorización verificable, vuelve a registrarla con un Flow estándar; los mensajes ya entregados a la bandeja de entrada se conservan. La entrada de reparación y ajustes de la predefinición sigue disponible mientras el plugin antiguo está desactivado; las demás predefiniciones no se ven afectadas.

Los trabajadores `PluginAgent` antiguos y sus registros solo quedan como historial de lectura: no pueden recibir mensajes nuevos, reanudarse, archivarse ni crearse de nuevo, y la antigua plantilla `agent-plugin` tampoco puede crear subagentes. Al abrir un escenario o su lista de proyectos de complemento, el anfitrión registra los borradores reconocibles de los trabajadores antiguos como copias que conservan el nombre de paquete, el código fuente, el material de firma y el registro de despliegue existentes; el directorio original del trabajador no cambia. PresetAgent busca las entradas con `legacy: true` mediante `PluginDev.projectList()` y abre el borrador que necesita reparar con `projectOpen({id})`.

Revisa primero el código fuente, el nombre de paquete, la firma y el ámbito del proyecto original. Mantén desactivados los paquetes antiguos y no ejecutes su entrada antigua para migrarse a sí mismo. Un `manifest.json` antiguo que se pueda analizar se convierte a `manifest.library`; si un manifiesto está dañado o entra en conflicto con un `manifest.library` existente, revísalo, haz una copia y repáralo con ContainerFS: las compilaciones fallan hasta resolver el conflicto. Si falta el código fuente, el anfitrión crea un inicio mínimo de reparación en la copia registrada; si falta material de firma, indica la carencia y conserva el paquete original en lugar de volver a firmar o ampliar permisos para evitar la validación. Sigue usando el firmante original guardado en el proyecto y publica de nuevo con el mismo ID de complemento e identidad de paquete, conservando los demás complementos, datos de usuario, mundos e historial.

Ante cambios incompatibles, migra por complemento y por escenario. Verifica que la nueva versión se lee, que los datos antiguos se pueden recuperar y que la entrada instalada funciona antes de restaurar las funciones dependientes. Prueba paquetes dañados junto a paquetes válidos, interrupciones durante una actualización y la repetición de la misma actualización.
