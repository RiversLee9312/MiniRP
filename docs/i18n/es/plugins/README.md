<a id="topic-1"></a>

# Desarrollo de complementos

<!-- doc-languages -->
[简体中文](../../../plugins/README.md) · [繁體中文](../../zh-TW/plugins/README.md) · [English](../../en/plugins/README.md) · [日本語](../../ja/plugins/README.md) · [한국어](../../ko/plugins/README.md) · **Español** · [Français](../../fr/plugins/README.md) · [Deutsch](../../de/plugins/README.md)
<!-- /doc-languages -->

Consulta [Plugins y Skills](foundations.md) para declarar y descubrir Skills y configurar el acceso. [Libraries y archivos de contenedor](library.md) cubre el almacenamiento, los permisos, las transacciones y los índices.

Cada Action, Hook o evento público se exporta mediante un Skill, incluso si solo lo usan otros plugins. Los controladores locales siguen siendo privados. El host verifica los permisos del Skill al descubrirlo, invocarlo y entregar eventos.

En la conversación del escenario, indica a PresetAgent qué complemento quieres crear o modificar. PresetAgent gestiona el borrador con `PluginDev`. Empieza por [desarrollar en un proyecto de complemento del escenario](getting-started.md#topic-2), con un ejemplo de estado de guardia para consultar la documentación, editar archivos y probar una Action. Para trabajar en tu editor, empieza por el [entorno local y los ejemplos](getting-started.md#topic-5).

Para conectar agentes, estados y tarjetas, consulte el [ejemplo completo de integración](automation.md). Si ya tiene el código, véase [empaquetado, instalación y depuración](packaging.md). Tras publicar, [verifique el complemento desde una entrada real](packaging.md#topic-6).

## Skills integrados

El [índice de Skills integrados](host-skills.md) enumera la finalidad, los permisos y la Library de cada API. En la aplicación, abre el tema `skills` de `api.Storage.getLibraryAssetURL("manual", {})`.

<a id="topic-2"></a>

## Referencia de la API

- [Ejecución, manifiesto y eventos](runtime.md) explica el orden de ejecución, los permisos y los eventos del anfitrión.
- [Localización](runtime.md#topic-6) cubre traducciones del manifiesto, idioma de la llamada y textos en ejecución.
- [Actions, Assets y E/S](actions-assets.md) cubre eventos entre complementos, recursos por bloques, red y selección de archivos.
- [API Harness](harness.md) cubre escenarios, chats, salas, sesiones de personajes y solicitudes al modelo.
- [Base de datos y estado estructurado](state.md) cubre ámbitos, revisiones, proyecciones de solo lectura y tarjetas OpenUI.
- [Habilidades y ajustes](skills-settings.md) cubre las herramientas de agentes, resultados Asset y declaraciones de ajustes.

[Tipos del SDK](../../../../sdk/javascript/index.d.ts) · [Esquema del manifiesto](../../../../sdk/javascript/manifest.schema.json) · [Diseño de escenarios](../presets/README.md)

- [Guía de ejecución de Code Mode](codemode.md)

- [SDK de plugins incluido en MiniRP](sdk.md)
