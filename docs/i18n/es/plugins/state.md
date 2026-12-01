<a id="topic-1"></a>

# Base de datos y estado estructurado

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · **Español** · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## DB

La persistencia usa SQLite. Un complemento solo puede abrir sus particiones `session`, `room`, `chat` o `preset`; `session` es la predeterminada. Todos los métodos requieren `db`. Las claves son cadenas de 1 a 500 caracteres. Las escrituras y sustituciones se limitan a 256 Ki unidades UTF-16. Use `revision` para evitar sobrescribir cambios confirmados por otra llamada.

| API | Parámetros y resultado |
| --- | --- |
| `db.get` | `{scope?,key,start?,length?}` → `{missing:true}` si no existe; en caso contrario, `{key,revision,content,total_chars,start,next_offset}`. `length` vale 12 000 por defecto, máximo 64 000; `next_offset:null` marca el final. |
| `db.put` | `{scope?,key,content,expected_revision?}` → `{key,revision,total_chars}`. Una clave existente exige la revisión actual. Al crear se puede pasar `0`. |
| `db.patch` | `{scope?,key,old_string,new_string,replace_all?,expected_revision?}` → `{key,revision,total_chars}`. Por defecto, `old_string` debe ser único; se rechaza si no se encuentra o hay concurrencia. |
| `db.delete` | `{scope?,key,expected_revision}` → `{deleted:true,key}`。 |
| `db.list` | `{scope?,prefix?,after?,limit?,notes_only?}` → `{entries,next_after}`. `entries` contiene `key,revision,chars,snippet`; pase el `next_after` de la página anterior como `after` de la siguiente. |
| `db.search` | `{scope?,query,match?,prefix?,offset?,limit?,newest_first?,notes_only?}` → `{matches,next_offset,algorithm}`. `match` admite `all`, `keys` o `content` mediante SQLite FTS5 trigram o búsqueda literal. |

En `db.list` y `db.search`, `limit` vale 30 por defecto, de 1 a 200. `notes_only` permite excluir registros que empiecen por guion bajo.
<a id="topic-3"></a>

## Estado estructurado y tarjetas

`api.environment` puede indicar `session`, `chat`, `room`, `preset`, `agent` y, en un elenco, `participant`. Si falta el objeto correspondiente, el campo puede faltar o valer `null`. La API de base de datos y el estado estructurado admiten `session`, `room`, `chat` y `preset`. En una conversación ordinaria, `room` y `chat` identifican el mismo ámbito. En un elenco, el ámbito Room abarca todos sus Chat y el anfitrión aísla cada ámbito Chat por Room y luego por Chat.

| API | Parámetros y resultado |
| --- | --- |
| `state.get` | `{key}` → `{key,scope,value,revision}`. Solo lee entradas declaradas por el complemento para las que exista el contexto actual. |
| `state.set` | `{key,value,expected_revision}` → mismo resultado. La revisión debe coincidir; `value` es un objeto JSON de hasta 32 768 caracteres. |
| `stateEntries[].onChange` | Tras guardar el valor, envía `{name:"state.changed",key,scope,value,previous,revision}` al Hook del paquete. Un valor idéntico conserva la revisión. |
| `skills[].stateEntries` | Autoriza a los roles indicados a leer las entradas declaradas del paquete. La herramienta de lectura generada devuelve `db_key` para `db_read` y `db_watch`. Las herramientas de negocio del complemento gestionan los cambios. |
| `skills[].cards` | Autoriza a los roles indicados a referenciar tarjetas declaradas del paquete. El estado vinculado se lee en el ámbito actual. |

Una entrada que declara `onChange` reserva un lugar para la notificación antes de escribir en SQLite. Si la cola está llena, `state.set` devuelve un error y se conservan el valor y la revisión. El llamante puede reintentar después con la revisión actual.

Para los campos completos, ejemplos de programas, suscripciones y deduplicación de eventos, véase la [guía de integración de complementos](automation.md).

<a id="topic-4"></a>

### Localización de tarjetas

Declare en `cards[].labels` los textos traducibles. Cada tarjeta admite de 1 a 48 claves. Cada clave empieza por una letra inglesa y admite hasta 48 letras inglesas, números o guiones bajos. Cada texto se limita a 240 caracteres.

```json
{
  "cards": [{
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
  }],
  "i18n": {
    "locales": {
      "zh-Hans": {
        "/cards/0/title": "值班状态",
        "/cards/0/labels/current": "最新上报"
      },
      "zh-Hant": {
        "/cards/0/title": "值班狀態",
        "/cards/0/labels/current": "最新回報"
      }
    }
  }
}
```

Una tarjeta que declara `labels` recibe automáticamente `$labels`, `$title` y `$locale`. Evite estas tres claves en el estado vinculado. Al abrir o cambiar el idioma, el anfitrión resuelve de nuevo los textos según las [reglas de localización del manifiesto](runtime.md#topic-6), conservando el estado guardado y el mismo programa firmado. Entradas de usuario, informes y demás campos de datos mantienen el texto original. Las [tarjetas de traza](skills-settings.md#topic-3) también pueden usar esta declaración.

Para generar contenido dependiente del idioma en un manejador, use `defineI18n` del SDK. Por ejemplo, una herramienta puede añadir una traducción al resultado y la tarjeta consultarla mediante `$data`. Calcule el texto según el idioma de cada callback. Coloque en `cards[].labels` las etiquetas independientes que deban actualizarse de inmediato al cambiar el idioma de la interfaz.
