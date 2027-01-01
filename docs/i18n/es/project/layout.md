<a id="topic-1"></a>

# Estructura del repositorio

<!-- doc-languages -->
[简体中文](../../../project/layout.md) · [繁體中文](../../zh-TW/project/layout.md) · [English](../../en/project/layout.md) · [日本語](../../ja/project/layout.md) · [한국어](../../ko/project/layout.md) · **Español** · [Français](../../fr/project/layout.md) · [Deutsch](../../de/project/layout.md)
<!-- /doc-languages -->

| Directorio | Contenido |
| --- | --- |
| `src/MiniRP.Core` | HarnessCore en C# NativeAOT. Agentes, protocolos de modelos, sesiones versionadas, memoria SQLite, validación del manifiesto, Actions, Assets y colas de eventos. |
| `src/MiniRP.Protocol` | Protocolo y representaciones JSON compartidos. |
| `src/MiniRP.Desktop` | Anfitrión de escritorio para la WebUI integrada en ASP.NET Core y adaptadores de plataforma. ClearScript aporta V8. La plataforma gestiona HTTP, navegador, archivos y procesos de herramientas. |
| `apps/desktop-web` | Interfaz React de escritorio. Comparte comandos y eventos en flujo. Lee los idiomas e iconos de Android al compilar. |
| `apps/android` | Proyecto Android Studio. Kotlin, Compose, Paging 3, JNI, Javet V8, OkHttp, selectores del sistema y WebView. |
| `tests/MiniRP.Core.Tests` | Pruebas de HarnessCore, protocolos y complementos de extremo a extremo. |
| `apps/android/app/src/androidTest` | Pruebas de integración de Compose UI, Paging y JNI. |
| `sdk/javascript` | Declaraciones TypeScript, utilidades de URL y esquema de manifiesto para complementos. |
| `sdk/MiniRP.Plugin.Tool` | Generación de certificados, empaquetado, firma y verificación. |
| `examples/stream-assets` | Ejemplo de complemento que se puede firmar y ejecutar. |
| `eng` | Comandos de compilación de NativeAOT, escritorio y Android. |
| `assets/branding` | Imágenes de marca y procedencia de los iconos. |

Mantén las declaraciones de tipos en `sdk/javascript/declarations/` y asigna cada tipo a una Skill en `skill-types.mjs`. Tras modificar un contrato integrado, ejecuta `npm run generate --prefix sdk/javascript` en la raíz del repositorio para actualizar `index.d.ts`, los registros por Skill de `skill-types.json` y las proyecciones de C#. Verifica los contratos con `npm run check --prefix sdk/javascript` y las pruebas de regresión de Core.

Los agentes comparten el motor de sesiones y herramientas de HarnessCore. La UI intercambia comandos y eventos JSON por la ABI de C. Los recursos grandes usan un canal binario aparte. El núcleo interpreta las declaraciones de complementos. Android y escritorio aportan V8 y la E/S de plataforma.

En Android, ViewModel conserva el estado y Compose lo observa según el ciclo de vida. Claves estables de mensajes y bloques Markdown sitúan la lista. Paging 3 carga el panel por lotes desde SQLite. Navigation Compose usa rutas tipadas. AndroidX y Material 3 gestionan los gestos de retroceso.

[.gitignore](../../../../.gitignore) excluye datos locales, adjuntos, paquetes de complementos, certificados y compilaciones. Se versionan el SDK y ejemplos, los bloqueos de dependencias y la configuración de compilación.

Consulta la [migración del espacio de trabajo](workspace-identifiers.md) para conocer los archivos de sala, la conversión de JSON antiguo y las copias de seguridad. Las [rutas de ejecución](runtime.md) explican cómo Android y WebUI cargan automáticamente los mensajes anteriores.
