<a id="topic-1"></a>

# Empaquetar, instalar y depurar

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · [繁體中文](../../zh-TW/plugins/packaging.md) · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · **Español** · [Français](../../fr/plugins/packaging.md) · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Crear el certificado, empaquetar y verificar la firma

Ejecute estos comandos desde la raíz del proyecto. Para desarrollo, firme con un certificado local. Para publicar, puede usar su certificado PKCS#12. Si varios complementos comparten Assets `protected`, firme sus paquetes con el mismo certificado. Guarde copias del certificado y de la clave privada: actualizar un paquete instalado requiere el mismo certificado.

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

- En Android, seleccione el `.plugin` firmado en «Ajustes → Complementos». Compruebe el nombre del paquete, la huella del certificado, los permisos y los orígenes de red antes de instalar. Tras la instalación, ejecute el ejemplo o abra su página Markdown desde los ajustes.
- En Android, toque un complemento en «Ajustes → Complementos» para ver sus detalles. Los de terceros pueden activarse, desactivarse, limitarse a escenarios, exportarse o desinstalarse. «Exportar» guarda el paquete `.plugin` firmado original mediante el selector del sistema. En escritorio use `/plugin-export stream-example stream-example.plugin`. Los complementos integrados permanecen activos y no tienen un paquete independiente.
- En escritorio, introduzca `/plugin-install path/to/stream-example.plugin`, consulte con `/plugins`, ejecute con `/plugin-run stream-example` y desinstale con `/plugin-remove stream-example`. La selección interactiva de archivos requiere una sesión gráfica.
- Abra un chat antes de probar el ejemplo. Genera 1 000 003 bytes, los consume por bloques y registra el tamaño en `stream-example/last-size` de su base de datos chat. Compruébelo desde otro Hook de depuración con `api.db.get({scope:"chat",key:"stream-example/last-size"})`.
- Para migrar un paquete antiguo, añada `packageName`, establezca `apiVersion:2`, registre los callbacks en `actions.handlers`, convierta todas las declaraciones de eventos y callbacks a Hook URL y vuelva a firmar. La API de instalación acepta paquetes v2 firmados. Los paquetes instalados por una versión anterior tienen una vía de lectura compatible; sus bases antiguas sin firma se guardan aparte de la nueva identidad firmada.

<a id="topic-4"></a>

## Escenario propietario

Antes de firmar un complemento de un escenario, escriba `presetId` en `manifest.json` con el UUID del escenario en minúsculas. El anfitrión rellena ese campo en los complementos creados por delegación. Tanto el paquete del escenario como la partida incluyen los paquetes firmados originales que le pertenecen. La importación vuelve a verificar las firmas y limita por defecto al escenario los complementos recién instalados. La pertenencia determina la exportación; el anfitrión sigue gestionando el ámbito de ejecución. En borradores antiguos publicados, los registros locales de despliegue permiten comprobar la pertenencia y la firma.

<a id="topic-5"></a>

## Depurar y publicar

Tras activar `plugin-dev`, PluginAgent usa `plugin_debug({})` para firmar, verificar y cargar el borrador. Para probar un comportamiento, pase la Action URL declarada como `handler` e incluya en `event` los campos que lee el manejador. El nombre de evento predeterminado es `actions.invoke`. El `result` devuelto es el resultado de la llamada directa. El anfitrión crea los eventos `skill.tool` cuando un agente invoca realmente la herramienta y comprueba entonces el rol, la activación de la Skill y los permisos sobre recursos. Véase [primer borrador](getting-started.md#topic-2) para argumentos y resultados esperados.

La depuración ordinaria de un borrador proporciona `preset` y el `session` de esa llamada. Da acceso a ajustes y bases aislados y a los recursos y Actions del proyecto. Para tarjetas con estado `chat` o `room`, use una llamada `plugin_card_preview` con `handler` para inicializar datos antes de renderizar. Las funciones que necesitan red real, selector de archivos, modelo, Harness u otro complemento deben verificarse tras instalar desde su punto de entrada.

Si no está disponible un ámbito de base de datos, el acuse indica el ámbito solicitado y el disponible en el evento. Pruebe las Actions que requieran `chat` o `room` desde una entrada con ese contexto. La vista previa de tarjetas permite inicializar datos aislados de chat.

<a id="topic-6"></a>

### Verificar el complemento desplegado

1. Si el encargo incluye despliegue, llame a `plugin_publish`. Para una prueba autónoma, pase `handler`, `event` y `expected_result_json` ya verificados en el borrador. El anfitrión prueba el borrador firmado con datos aislados antes de instalarlo. Si se omite `handler`, verifica que se pueda cargar el script. Las actualizaciones conservan los ajustes; compruebe especialmente el acceso del escenario actual al complemento.

   En la primera ejecución de `plugin_debug`, omita el resultado esperado y compruebe el valor real. Si el resultado es `{"ok":true,"result":{"count":2}}`, pase `"expected_result_json":"{\"count\":2}"` al publicar. El anfitrión analiza el JSON y compara exactamente los campos, tipos y orden de los arrays. Las llamadas existentes también pueden usar `expected_result` con un valor JSON directo. Envíe solo uno de los dos campos.
2. Elija un punto de entrada real y datos de prueba. Para una Skill de ChatAgent, pida al personaje que informe «relevo completado» y muestre la tarjeta en un chat de prueba del escenario de destino. Compruebe la traza y el texto de la tarjeta. PresetAgent puede activar e invocar sus propias habilidades. Un complemento con `plugin.command` se ejecuta desde sus detalles en Android o con `/plugin-run <插件短 ID>` en escritorio. Para ajustes, adjuntos o eventos del anfitrión, abra los ajustes, seleccione un adjunto de prueba o provoque el evento correspondiente.
3. Compruebe el resultado que interesa al usuario. Vuelva a leer el estado guardado; para una notificación, observe el mensaje recibido o el cambio efectivo en el otro agente. Registre el punto de entrada, los datos, el resultado esperado y el observado. Los acuses `queued` y `accepted` solo indican puesta en cola.

La publicación devuelve `id`, `packageName`, `enabled`, `scope` y `verification`. Tras instalar, el anfitrión repite la prueba con datos aislados nuevos e indica en `verification` el `generation` realmente probado y el resultado. `verification.ok:false` significa que se instaló el complemento pero falló la comprobación posterior. Pase los mismos argumentos a `plugin_verify` para volver a probar el código instalado con las restricciones de aislamiento del borrador.

Si hay diferencias, el acuse identifica la etapa fallida, los tipos JSON y un resumen del contenido esperado y real. Compruebe campos, tipos y orden de arrays. Si se esperaba una cadena pero se obtuvo un objeto o array, revise si se pasó texto JSON serializado a `expected_result`. Para ver un resultado muy largo, llame a `plugin_debug` o `plugin_verify` con los mismos argumentos sin los campos de resultado esperado.

La sesión de PluginAgent proporciona las habilidades de complementos integradas. Comunique a PresetAgent el resultado del despliegue y los pasos para verificar la entrada real. PresetAgent puede probar sus propias entradas. Para otro rol o una interacción en el cliente, indique dónde actuar y qué debería verse. Marque como pendientes los comportamientos sin probar. Si hay diferencias, devuelva el valor real o el síntoma visible al PluginAgent original para que corrija y vuelva a probar el mismo proyecto.

<a id="topic-7"></a>

### Diagnóstico manual

Detecte primero errores de manifiesto y firma con el empaquetador. Compruebe por separado instalación, Hook, lectura y cancelación. Para recursos grandes prefiera `assets.open`, procese por bloques y cancele el lector al salir. Conserve datos entre llamadas o procesos con `api.db` y cachés regenerables en variables de módulo. Para compartir entre dos complementos, pruebe el mismo certificado, certificados distintos y Asset privado.

El anfitrión comunica los fallos mediante `plugin_error`, con el identificador corto del complemento y el mensaje de error. Gestione explícitamente los rechazos de Promise de las API del anfitrión en los callbacks. Un Hook y la generación de recursos del mismo complemento pueden intercalarse. Tenga en cuenta el orden entre los `await` al actualizar estado compartido. Para actualizaciones y reproducciones, registre la versión de API del SDK, el nombre del paquete, la huella del certificado y las Hook URL pertinentes.
