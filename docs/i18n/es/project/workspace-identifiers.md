<a id="topic-1"></a>

# Identificadores y migración del espacio de trabajo

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · [English](../../en/project/workspace-identifiers.md) · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · **Español** · [Français](../../fr/project/workspace-identifiers.md) · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

El núcleo asigna UUID en minúsculas a cada Preset, Room y Chat. En una conversación normal, Room y Chat comparten UUID. En modo coral, la Room y cada Chat reciben UUID distintos al crearse. Los complementos obtienen los ID de la [API Harness](../plugins/harness.md) o de Environment. Los nombres y etiquetas de rol sirven para mostrar y buscar.

Al abrir por primera vez un espacio antiguo, el anfitrión lo migra antes de abrir catálogo, sesiones o complementos. Guarda el plan en `identity-migration.json` y marca su finalización. Mueve las sesiones y archivos de recuperación SQLite, actualiza referencias conocidas en ramas, sesiones del preajuste, mundos, ámbitos, tarjetas y suscripciones y reconstruye los índices de listas. Conserva los JSON originales en `identity-backup/`. Al reiniciar continúa el plan pendiente.

El anfitrión migra ubicaciones y campos bajo su control. Si tus datos de complemento contienen ID antiguos, consulta la API de listas o el contexto del evento actual y actualiza las entradas con sus UUID. Si hay nombres de base de datos duplicados o la pertenencia es incierta, se conservan los originales para que el autor los reconcilie.

## Límites de aislamiento en actualizaciones incompatibles

La migración se realiza por preajuste, proyecto de complemento y formato de almacenamiento. Primero se comprueban la versión, la propiedad y la legibilidad; después se escribe una copia temporal. El cambio se aplica solo tras volver a leer y verificar la copia, y se conserva el origen anterior para poder revertirlo. Los daños en un preajuste o proceso de trabajo no deben impedir abrir otros preajustes ni las herramientas de reparación. Durante la actualización se pausa el chat normal de ese preajuste, pero se permite abrir su editor, configurar modelos, cambiar de preajuste y reanudar una reparación iniciada.

La comprobación de compatibilidad debe abarcar el punto de entrada, las plantillas de roles y los recursos de complementos a los que hacen referencia. El programa de actualización solo debe depender de las capacidades integradas del anfitrión actual; no puede exigir que se cargue primero el complemento que debe actualizarse. Al añadir un formato incompatible, se actualizan también los criterios de detección, las rutas de migración y reversión, los metadatos de exportación y las pruebas de reapertura. Las pruebas simulan dependencias ausentes, entradas malformadas, cortes de energía, acceso concurrente y ejecuciones repetidas para comprobar que no se publique dos veces ni se modifiquen otros preajustes por error.

## Salas activas y archivos portátiles

Las salas activas se guardan en `conversations/<preset>/<room>.library`. `RoomLibrary` actualiza `head`, `blocks`, `messages` y `ruler` en una sola transacción de SQLite. Cada página de `blocks` y `messages` admite hasta 80 registros. Al guardar se omiten las páginas cuyo hash coincide. Al abrir una sala se leen primero la cabecera y los resúmenes de página. Las lecturas posteriores comprueban la revisión antes de obtener los registros necesarios. Escribir o exportar el documento completo puede requerir leer todo el historial.

Al seleccionar por primera vez una sala JSON antigua, `Workspace.Select` escribe una base de datos temporal, vuelve a leer el documento y lo comprueba antes de activar la base. Conserva la fecha de modificación y mueve el original a `migration/room-v1.json` dentro del directorio de la sala. Para el formato antiguo de Python también guarda `migration/python-v1.json` antes de convertirlo. Si una interrupción deja ambos archivos, la base tiene prioridad. Si está dañada, conserva ambos archivos para la recuperación. Restaurar la copia antigua podría borrar cambios recientes.

Al exportar una sala o una partida completa, el documento principal de la sala sigue en `conversations/<preset>/<room>.json`. La importación reconstruye la base en un directorio temporal. Los documentos antiguos de Python se convierten al seleccionarlos por primera vez. Si coinciden los ID de sala, se compara el contenido de los documentos para detectar conflictos. La disposición de los bytes de SQLite puede variar aunque el contenido sea idéntico.

## Almacenamiento de ramas y reversión

Las versiones históricas de salas y preajustes comparten almacenamiento direccionado por contenido. El manifiesto de cada archivo referencia en orden bloques de 32 KiB y registra la longitud original y la suma de verificación. Los bloques idénticos se reutilizan entre versiones, y restaurar una rama no depende de que siga existiendo su rama de origen. Al procesar por primera vez un archivo original o una instantánea gzip, se verifica byte por byte la reconstrucción antes de publicar el manifiesto y se conserva el archivo original.

El registro de ejecución comparte los límites de versión de las instantáneas. Una rama normal hereda las llamadas y confirmaciones históricas; las llamadas que seguían activas al bifurcar se marcan como interrumpidas. Al añadir un mensaje después de una pausa, la instantánea previa al envío también conserva los cambios preparados, el turno pendiente de reanudación y el estado de consumo de notificaciones. No debe heredar el marcador de ejecución activa, las suscripciones ni las sesiones de proveedores externos de la rama de origen. La biblioteca temporal de compactación mantiene aislado el registro de ejecución.

Las exportaciones con ramas usan el formato v2 y empaquetan cada bloque de contenido una sola vez. La importación verifica el ámbito de los archivos, los manifiestos, los hashes y el tamaño descomprimido. Los clientes antiguos no pueden leer v2: conserva el archivo original antes de actualizar. La versión actual sigue pudiendo importar v1. Durante la reparación de una actualización, los trabajadores `PluginAgent` antiguos y sus registros solo quedan como historial de lectura; la biblioteca de trabajo original se conserva para su comprobación y las llamadas antiguas no se reproducen automáticamente. El anfitrión registra copias de los borradores antiguos que reconoce como proyectos del escenario actual. PresetAgent usa `PluginDev` para abrir y reparar cada borrador afectado, conservando el firmante y el ámbito originales.
