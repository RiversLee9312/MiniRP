<a id="topic-1"></a>

# Identificadores y migración del espacio de trabajo

<!-- doc-languages -->
[简体中文](../../../project/workspace-identifiers.md) · [繁體中文](../../zh-TW/project/workspace-identifiers.md) · [English](../../en/project/workspace-identifiers.md) · [日本語](../../ja/project/workspace-identifiers.md) · [한국어](../../ko/project/workspace-identifiers.md) · **Español** · [Français](../../fr/project/workspace-identifiers.md) · [Deutsch](../../de/project/workspace-identifiers.md)
<!-- /doc-languages -->

El núcleo asigna UUID en minúsculas a cada Preset, Room y Chat. En una conversación normal, Room y Chat comparten UUID. En modo coral, la Room y cada Chat reciben UUID distintos al crearse. Los complementos obtienen los ID de la [API Harness](../plugins/harness.md) o de Environment. Los nombres y etiquetas de rol sirven para mostrar y buscar.

Al abrir por primera vez un espacio antiguo, el anfitrión lo migra antes de abrir catálogo, sesiones o complementos. Guarda el plan en `identity-migration.json` y marca su finalización. Mueve las sesiones y archivos de recuperación SQLite, actualiza referencias conocidas en ramas, sesiones del preajuste, mundos, ámbitos, tarjetas y suscripciones y reconstruye los índices de listas. Conserva los JSON originales en `identity-backup/`. Al reiniciar continúa el plan pendiente.

El anfitrión migra ubicaciones y campos bajo su control. Si tus datos de complemento contienen ID antiguos, consulta la API de listas o el contexto del evento actual y actualiza las entradas con sus UUID. Si hay nombres de base de datos duplicados o la pertenencia es incierta, se conservan los originales para que el autor los reconcilie.
