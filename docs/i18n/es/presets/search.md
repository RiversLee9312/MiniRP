<a id="topic-1"></a>

# Búsqueda web

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · **Español** · [Français](../../fr/presets/search.md) · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Cómo funciona la búsqueda web

El booleano `search_enabled` es el único interruptor de búsqueda web de todo el escenario y está activado por defecto. Cuando está activado, los personajes del chat, EnvAgent y PresetAgent pueden usar la Skill unificada `Search` para consultar páginas web reales. Comparten la misma configuración y caché de búsqueda y recuperación en lugar de delegar en un agente de búsqueda aparte. Al desactivarlo, la Skill `Search`, `search` y `openUrl` dejan de estar disponibles; las cachés existentes siguen siendo legibles para la Room o el escenario y se reutilizan al volver a activarlo.

La búsqueda solo consulta la API configurada (DeepSeek, Tavily, Exa o Brave Search) y, si no está configurada o falla, prueba la API sin clave de Mwmbl. El host no reescribe la consulta ni utiliza el navegador local para manejar buscadores. `search({query, limit?})` devuelve registros completos; `limit` es el número máximo de resultados (1–50, 8 por defecto) y puede devolver menos: Tavily y Brave Search devuelven como máximo 20 resultados por solicitud. Los resultados y el cuerpo de las páginas se escriben en la Library `searchCache` de solo lectura y en Assets gestionados; los Agents y plugins no pueden escribir la caché directamente.

`openUrl({url, backend?})` lee el Markdown de una página. El valor predeterminado `auto` reutiliza primero la caché y después sigue la política del host llamando a la API de recuperación configurada (DeepSeek, Tavily o Exa); solo cuando la API falla, devuelve texto vacío o informa explícitamente de un truncamiento recurre al navegador local sin modelo. `backend` permite elegir explícitamente `api`, `local` o `api_then_local`. El navegador local ejecuta el JavaScript de la página y captura el contenido completo; ningún modelo hace clic, desplaza, maneja un buscador ni inventa texto. La captura local espera un tiempo acotado a que el DOM del cuerpo y los marcos incrustados del mismo origen se estabilicen; los marcos ilegibles se marcan como `partial` y los tiempos de espera agotados como `unknown`, nunca `complete`. La aplicación de escritorio usa perfiles de navegador aislados para la recuperación local de páginas; Android no ofrece actualmente ningún perfil de navegador aislado, así que la recuperación automática usa solo la API y rechaza `local` explícito. La captura local de escritorio usa Defuddle 0.19.13 para eliminar el ruido de plantilla y conservar tablas GFM, enlaces absolutos y artículos largos completos; el cuerpo de los marcos incrustados del mismo origen se añade al final del resultado.

Al crear un escenario, PresetAgent pregunta si se permite la búsqueda web y guarda la elección en el campo booleano `search_enabled` de `preset.library`. Si ya hay una elección o autorización explícita, la aplica; si no, pregunta. Los escenarios antiguos con `agentic_search` permitían buscar tanto con true como con false, por lo que al leerlos se migran a `search_enabled = true` conservando una copia de seguridad del archivo original.

<a id="topic-3"></a>

### Alcance y configuración

- `templates/chat.library → template → root → instructions` define el comportamiento, la voz, las decisiones y los límites del personaje o del director de juego frente al jugador.
- Los resultados y las páginas son pruebas externas. Registra el mundo en `world.summary`, `world.rules`, `canon` y las políticas de fase. Escribe las instrucciones del chat desde la perspectiva del personaje y deja el material entre bastidores en la configuración del mundo y del escenario.
- `search_enabled` es el único interruptor de búsqueda web y afecta a todo el escenario, no a roles o modos de juego por separado. Al desactivarlo, las cachés existentes siguen legibles; al activarlo, la búsqueda vuelve.
