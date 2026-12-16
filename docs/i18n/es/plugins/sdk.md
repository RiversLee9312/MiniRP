# SDK de plugins incluido en MiniRP

Escribe TypeScript en `index.ts` o en un módulo `index.mts`. Las herramientas de desarrollo compilan el borrador a JavaScript para depurarlo y firmarlo. Usa `.js` o `.mjs` en las importaciones relativas. La comprobación de tipos se realiza por separado.

Obtén estos archivos desde la aplicación cuando necesites tipos, una plantilla de manifiesto o utilidades del SDK.

- [Declaraciones TypeScript](minirp://assets/minirp.library/sdk-types)
- [Utilidades JavaScript](minirp://assets/minirp.library/sdk-runtime)
- [Esquema JSON del manifiesto](minirp://assets/minirp.library/schema)
- [Metadatos del paquete local del SDK](minirp://assets/minirp.library/sdk-package)

Si el plugin usa las utilidades, abre el Asset `sdk-runtime` y copia sus bytes a `lib/minirp-sdk.mjs` con las API autorizadas de ContainerFS y Assets. Desde una entrada `.mjs`, importa las utilidades de `./lib/minirp-sdk.mjs`. El módulo incluido funciona sin dependencias externas.

Si quieres comprobar los tipos en local, usa `api.Assets.write` en el contenedor obtenido con `api.Storage.getContainer('workspace')`. Guarda `index.d.ts`, `index.js`, `manifest.schema.json` y `package.json` en un mismo directorio del SDK dentro del proyecto, fuera del borrador del plugin.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · **Español** · [Français](../../fr/plugins/sdk.md) · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->
