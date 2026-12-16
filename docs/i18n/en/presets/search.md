<a id="topic-1"></a>

# Agent search

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · **English** · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · [Français](../../fr/presets/search.md) · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## How agent search works

When enabled, a character delegates research to a dedicated agent. It can search real web pages and use the preset to organize confirmed material and information available in the fictional world, then report back to the character. In a fictional port, for instance, the character investigating a ferry suspension receives the notices it could discover. The user need not follow every step. In an ensemble, each character has its own search session. For ensemble presets, also read the `rooms` topic on character lifecycles, Chat relationships and plugin state.

When disabled, the character decides how to search, read pages and verify information. It handles research itself and keeps the results consistent with the setting. Both settings support web searches. The switch determines who researches and organizes the results. Actual web access also depends on connectivity and the configured search or retrieval services.

Enable this option to preserve a character’s perspective, uncover world information gradually or support complex research. Leave it off if one game master should handle rules questions directly or if the conversation rarely requires research. PresetAgent should ask your preference before saving the configuration.

<a id="topic-3"></a>

### Dividing responsibilities

- `templates/chat.library → template → root → instructions` defines the character’s or game master’s behavior, voice, decisions and boundaries with the player.
- `templates/search.library → template → root → instructions` defines the scope, reliability and presentation of evidence. For a single character, focus on sources it can reach. For ensembles, account for perspective and chat boundaries. For tabletop play, distinguish rules, variants and scenario material.
- `world.summary`, `world.rules`, `canon` and stage policies record the world setting. With delegated search enabled, write custom chat instructions from the character’s perspective and keep behind-the-scenes material in the world and search configuration.
- First agree on the experience, then choose the initial characters, chats and opening. PresetAgent can briefly recap and wait for confirmation before creating the preset.
