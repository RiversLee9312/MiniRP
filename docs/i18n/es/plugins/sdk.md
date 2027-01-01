# SDK de plugins incluido en MiniRP

Toda operación que lleve tiempo debe ofrecer una Promise para el resultado final. Por defecto, resuélvela al terminar y recházala si falla o se cancela. Si una tarea en segundo plano devuelve un acuse de inicio, ofrece también un método de espera por ID de tarea. Documenta la cancelación, las esperas repetidas y las tareas ya terminadas. Usa los Hooks de progreso para mostrar avances sin exigir consultas periódicas al agente.

Queued operations return `request`. Use `api.Sessions.watchCommand({request})` to observe progress, `waitCommand({request})` for the terminal result, and `cancelCommand({request})` to request cancellation. Workspace command callbacks cannot wait on their own queue. The command can continue after collection or waiting ends.

Escribe TypeScript en `index.ts` o en un módulo `index.mts`. Las herramientas de desarrollo compilan el borrador a JavaScript para depurarlo y firmarlo. Usa `.js` o `.mjs` en las importaciones relativas. La comprobación de tipos se realiza por separado.

Consulta `await api.Skills.inspect("CodeMode")` para los tipos comunes del SDK o pasa el nombre de otra Skill autorizada. Busca la entrada de `exportedTypes` o `importedTypes` por su clave completa `package.Skill.Type`.
- [Utilidades JavaScript](minirp://assets/minirp.library/sdk-runtime)
- [Esquema JSON del manifiesto](minirp://assets/minirp.library/schema)
- [Metadatos del paquete local del SDK](minirp://assets/minirp.library/sdk-package)

Si el plugin usa las utilidades, abre el Asset `sdk-runtime` y copia sus bytes a `lib/minirp-sdk.mjs` con las API autorizadas de ContainerFS y Assets. Desde una entrada `.mjs`, importa las utilidades de `./lib/minirp-sdk.mjs`. El módulo incluido funciona sin dependencias externas.

Si quieres comprobar los tipos en local, usa `api.Assets.openWrite` en el contenedor obtenido con `api.Storage.getContainerAssetURL('workspace', {})`. Guarda `index.js`, `manifest.schema.json` y `package.json` en un mismo directorio del SDK dentro del proyecto, fuera del borrador del plugin.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · **Español** · [Français](../../fr/plugins/sdk.md) · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->
