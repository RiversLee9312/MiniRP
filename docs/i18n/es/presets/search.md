<a id="topic-1"></a>

# Búsqueda delegada

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · **Español** · [Français](../../fr/presets/search.md) · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Cómo funciona

Cuando se activa esta opción, el personaje encarga sus consultas a un agente especializado. Este puede consultar páginas web reales y reunir, según el escenario, los datos confirmados y la información accesible dentro del mundo. Devuelve los resultados al personaje. Por ejemplo, para consultar la suspensión del servicio en un puerto ficticio, el personaje recibe el aviso que ha podido encontrar, sin que el usuario tenga que seguir cada paso. En un elenco, cada personaje tiene su sesión de búsqueda. Al configurar el escenario, consulte también el ciclo de vida de los personajes, las relaciones con los Chat y las convenciones del estado de complementos en el tema `rooms`.

Con la opción desactivada, el personaje decide cómo buscar, leer las páginas y contrastar las fuentes. También se encarga de mantener la coherencia entre la investigación y el escenario. Ambos modos permiten búsquedas web; la opción elige quién busca y organiza los resultados. El acceso efectivo depende de la red y de los servicios de búsqueda o recuperación configurados.

Active la opción para preservar el punto de vista del personaje, revelar gradualmente el mundo o abordar una investigación compleja. Desactívela si el director debe consultar las reglas directamente o si la conversación apenas requiere búsquedas. PresetAgent debe preguntar su preferencia antes de guardar la configuración.

<a id="topic-3"></a>

### Repartir las instrucciones

- `templates/chat.library → template → root → instructions` describe el comportamiento del personaje o del director, su forma de hablar, qué decisiones le corresponden y sus límites frente al jugador.
- `templates/search.library → template → root → instructions` define el alcance de las pruebas, su fiabilidad y su presentación. En personaje único, precise las fuentes accesibles; en elenco, los puntos de vista y límites de cada Chat; en juego de mesa, la diferencia entre reglas, variantes y documentos de escena.
- `world.summary`, `world.rules`, `canon` y las estrategias de fase registran la ambientación. Con la búsqueda delegada, redacte las instrucciones personalizadas del personaje desde su perspectiva. Guarde la información entre bastidores en los ajustes del mundo y de la búsqueda.
- Defina primero la experiencia y luego los personajes iniciales, los chats y la apertura. PresetAgent puede ofrecer un resumen final y esperar su confirmación antes de terminar la creación.
