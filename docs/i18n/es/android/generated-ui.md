<a id="topic-1"></a>

# Respuestas interactivas en Android

<!-- doc-languages -->
[简体中文](../../../android/generated-ui.md) · [繁體中文](../../zh-TW/android/generated-ui.md) · [English](../../en/android/generated-ui.md) · [日本語](../../ja/android/generated-ui.md) · [한국어](../../ko/android/generated-ui.md) · **Español** · [Français](../../fr/android/generated-ui.md) · [Deutsch](../../de/android/generated-ui.md)
<!-- /doc-languages -->

En Android, ChatAgent puede activar la habilidad `interactive-ui` cuando la necesita. La descripción se genera a partir de la biblioteca de componentes OpenUI en uso. El agente puede dar formato a su respuesta con OpenUI e insertar varias interfaces independientes entre párrafos. Por defecto aparecen dentro del texto y ya admiten interacción. Si el agente indica `openui-lang collapsed` al abrir el bloque, la interfaz se muestra como vista previa. Al tocarla, el panel ocupa toda la altura disponible y permite desplazar su contenido. La aplicación actualiza el mensaje conforme llega la respuesta, con el modelo y el protocolo de transmisión configurados.

Cuando PresetAgent guarda el escenario nuevo, muestra una tarjeta «Volver al inicio». Su botón abre el inicio del escenario para empezar una conversación. Si el agente del escenario o el de complementos sigue trabajando, mantiene abierta la conversación y pide al usuario que espere.

OpenUI ofrece componentes de diseño, gráficos, tablas, texto enriquecido, formularios, controles deslizantes, selectores, dibujo y cálculos locales. Los mapas usan MapLibre y se pueden vincular a un selector de lugares. Una línea opcional indica el orden de los lugares. El modelo usa coordenadas y URL de imágenes facilitadas por el usuario o verificadas mediante una búsqueda.

Tanto en las tablas Markdown del chat como en las tarjetas OpenUI, los encabezados y las celdas largos se distribuyen en varias líneas. Si hay muchas columnas, deslice la tabla horizontalmente.

`$变量` conserva el estado de la interfaz. `@Set` y `@Reset` la actualizan. Las fórmulas y los filtros se evalúan localmente. Cuando el usuario activa `@ToAssistant`, el anfitrión envía el texto legible como mensaje del usuario, junto con los campos del formulario y el contexto explícito. Los formularios vinculados mediante `$变量` deben incluir en el contexto los valores que enviarán, por ejemplo `@ToAssistant("比较我的方案", {plan: $plan})`. El programa de la interfaz se guarda en la conversación y las ramas conservan las interfaces anteriores. Los campos sin enviar y el estado local permanecen en caché mientras se ejecuta la aplicación.

La implementación está en `apps/android/genui`. Gradle usa el archivo de bloqueo de npm de ese directorio para generar los recursos estáticos del APK. Compose gestiona el chat, la carga y el panel expandido. Una WebView independiente carga una página local fija, muestra OpenUI y recibe eventos de interfaz por un canal restringido al origen autorizado. La página solo ejecuta código incluido en el APK. El usuario puede abrir enlaces HTTPS y el mapa necesita conexión para descargar el plano de calles.

Antes de publicar, PluginAgent puede mostrar sus tarjetas en borrador sin conexión en la misma WebView, consultar el diagnóstico, el texto y los controles, y reproducir las interacciones. La vista previa registra las acciones sobre formularios y enlaces. Los modelos con entrada de imágenes también pueden ver directamente el PNG renderizado. Consulte la [guía de integración de complementos](../plugins/automation.md#topic-4) para ejecutar las pruebas.

Para probarlo, puede pedir lo siguiente:

- «Crea una calculadora de presupuesto de viaje. Al cambiar el número de personas o de días, el total debe actualizarse al instante».
- «Compara tres opciones. Permíteme alternar entre gráfico y tabla y elegir una al final».
- «Busca tres lugares de interés a los que pueda ir andando, sitúalos en un mapa y muestra los detalles al seleccionarlos».

[Open Intelligent UI](https://github.com/thesysdev/open-intelligent-ui) · [OpenUI Lang](https://github.com/thesysdev/openui) · [MapLibre GL JS](https://maplibre.org/maplibre-gl-js/docs/)
