<a id="topic-1"></a>

# Escenarios

<!-- doc-languages -->
[简体中文](../../../presets/README.md) · [繁體中文](../../zh-TW/presets/README.md) · [English](../../en/presets/README.md) · [日本語](../../ja/presets/README.md) · [한국어](../../ko/presets/README.md) · **Español** · [Français](../../fr/presets/README.md) · [Deutsch](../../de/presets/README.md)
<!-- /doc-languages -->

Al elegir «Crear escenario», PresetAgent pregunta a qué le gustaría jugar. Puede proponer una idea, una escena inicial o algunas reglas ya definidas. El agente confirma con usted el modo de conversación y las preferencias de búsqueda y guarda el nombre, el mundo, los personajes, los chats iniciales y las instrucciones de los agentes en el escenario.

- [Modos de conversación y salas](modes.md) compara el personaje único, el elenco y el juego de mesa.
- [Búsqueda web](search.md) explica el interruptor de búsqueda del escenario, la consulta unificada y la perspectiva del personaje.
- [Mundo y complementos](workflows.md) combina conversaciones, eventos, reglas y tarjetas de estado para crear una experiencia completa.

- [Crea un escenario con el jugador](preset-creation.md)

- [Escribe diálogos naturales para el juego de rol](roleplay-dialogue.md)

## Importación y actualización

Al importar una tarjeta de personaje, comprueba primero su apertura y su voz. Asigna la narración, las decisiones del GM y el mundo oculto a EnvAgent. Si importas un elenco con Copilot, divide las escenas y los ámbitos de comunicación en varios Chat dentro de una misma Room para que cada personaje conserve su memoria en todos ellos.

Los formatos de guardado antiguos se migran automáticamente al iniciar. Si el escenario necesita revisión, elige «Actualizar escenario» para abrir el editor. El campo vacío se rellena con una indicación editable y los borradores existentes se conservan. Cuando envías el mensaje, PresetAgent comprueba las plantillas y las dependencias y abre los borradores afectados. Los repara conservando la identidad del paquete, el firmante, el ámbito y el registro de despliegue originales. Los antiguos procesos de `PluginAgent` se conservan como historial de solo lectura. Inicia conversaciones nuevas solo después de que pase la validación. Si faltan recursos o material de firma, conserva el proyecto y las partidas antiguas, aporta los archivos fuente que falten y no pegues secretos en el chat.
