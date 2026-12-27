<a id="topic-1"></a>

# Mundo y complementos

<!-- doc-languages -->
[简体中文](../../../presets/workflows.md) · [繁體中文](../../zh-TW/presets/workflows.md) · [English](../../en/presets/workflows.md) · [日本語](../../ja/presets/workflows.md) · [한국어](../../ko/presets/workflows.md) · **Español** · [Français](../../fr/presets/workflows.md) · [Deutsch](../../de/presets/workflows.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Elegir la apertura de una conversación nueva

En la página del escenario, describa la apertura a PresetAgent. Por ejemplo: «Al iniciar una conversación, saluda al jugador recién llegado con la voz del posadero y dale una pista para actuar». PresetAgent guarda las instrucciones en `chat_agent.greeting_system_message`. Una cadena vacía las desactiva. El campo admite hasta 16 000 caracteres.

En Android, al configurar una apertura aparece «Nueva conversación» en el inicio. Al crearla, ChatAgent recibe las instrucciones en un mensaje del sistema oculto y genera el saludo visible. En un elenco, cada personaje realiza una apertura por Room. Puede hablar en varios grupos de los que es miembro o guardar silencio. Al reabrir el Room se reanudan las aperturas pendientes.

<a id="topic-3"></a>

Para dar a las conversaciones nuevas un mismo nombre inicial, diga a PresetAgent, por ejemplo: «Cada sala nueva debe empezar con el título Puerto». Lo guarda en `default_room_name`. Si se deja vacío, se conserva el nombre automático. EnvAgent puede cambiar después el título de la Room actual.

## Elegir el origen de la fecha

En la conversación del escenario, indique a PresetAgent cómo debe avanzar la fecha. Por ejemplo: «Sigue la fecha real» o «Empieza el 29 de febrero de 2032 y haz que el complemento avance un día al terminar cada escena». PresetAgent usa `date_mode` para guardar el origen de la fecha y la fecha inicial de los Room nuevos.

- **Fecha real.** Sigue el calendario local del dispositivo. Es la opción predeterminada para escenarios nuevos.
- **Fecha gestionada por un complemento.** Cada Room conserva su propia fecha, que el complemento lee y escribe mediante la vista `worldDate` de la Library `sessions`. Cerrar y reabrir el Room, crear ramas, exportar e importar de nuevo la partida conserva la cronología correspondiente. Los escenarios antiguos mantienen su fecha simulada.

Para cambiar la fecha manualmente, indíquesela a EnvAgent. Este ajusta el Room actual mediante el campo `sim_date` de la Library `world`, con el formato `YYYY-MM-DD`. En modo de fecha real, el ajuste dura hasta el siguiente cambio de fecha local. EnvAgent conoce la fecha del mundo y `{date}` de ChatAgent sigue indicando la fecha real. Una Skill de un complemento o EnvAgent puede comunicar al personaje la fecha del mundo cuando sea necesario.

<a id="topic-4"></a>

## Hacer que el mundo reaccione a las acciones

Un personaje puede activar la habilidad de un complemento. Este puede modificar un estado, emitir un evento o pedir a EnvAgent que actualice el mundo. EnvAgent determina los efectos según las reglas y avisa a los personajes afectados mediante un mensaje del sistema. Así se pueden organizar relevos, investigaciones en equipo, asignación de recursos, acertijos, repasos de competiciones o listas de tareas compartidas.

Conviene separar reglas, estado, eventos e interfaz. Encargue las reglas a EnvAgent o a la lógica explícita del complemento. Guarde el estado en el almacenamiento persistente del complemento y haga que la tarjeta de estado lea esa única fuente. Un agente que deba seguir el estado puede suscribirse a su proyección en la base de datos. Véase el ejemplo completo en la [guía de integración de complementos](../plugins/automation.md).

## Ayudar al jugador a entender los cambios

Por ejemplo, cuando avanza una investigación, haz que EnvAgent publique en el chat una tarjeta OpenUI con la nueva pista y las acciones siguientes disponibles. El complemento lee el estado que el jugador actual puede ver, calcula las diferencias y reutiliza el diseño. Envía solo los campos que cambian en vez de regenerar todo el panel en cada turno. No muestres notas del GM, pistas privadas de otros grupos ni desenlaces sin revelar.

Haz que PresetAgent revise primero la tarjeta con la vista previa del borrador y después en una sala de prueba pequeña con la tarjeta instalada. Céntrate en pantallas estrechas, texto grande, diseños de derecha a izquierda, texto accesible y conservar el estado tras cambiar de idioma. Al enviar una acción, vuelve a comprobar los permisos y la versión actual, y haz que pulsar varias veces solo surta efecto una vez. Si la nueva versión del complemento no está disponible, pide a PresetAgent que abra el borrador del mismo proyecto y repare los problemas uno a uno. Conserva el proyecto original, la firma y el ámbito sin incluir otros escenarios.
