<a id="topic-1"></a>

# Presets

<!-- doc-languages -->
[简体中文](../../../presets/README.md) · [繁體中文](../../zh-TW/presets/README.md) · **English** · [日本語](../../ja/presets/README.md) · [한국어](../../ko/presets/README.md) · [Español](../../es/presets/README.md) · [Français](../../fr/presets/README.md) · [Deutsch](../../de/presets/README.md)
<!-- /doc-languages -->

Choose “Create preset” and PresetAgent asks what you want to experience. Start with an idea, an opening or a few rules you have already decided on. The agent confirms the conversation mode and search preferences with you, then saves the name, world setting, characters, initial chats and agent instructions in the preset.

- [Conversation modes and rooms](modes.md) compares single-character, ensemble and tabletop play.
- [Web search](search.md) explains the preset search switch, unified lookup and character perspective.
- [World and plugin integration](workflows.md) combines dialogue, events, rules and state cards into a playable experience.

- [Create a preset with the user](preset-creation.md)

- [Write natural dialogue for roleplay](roleplay-dialogue.md)

## Import and upgrade

When importing a character card, check its opening and voice first. Assign narration, GM rulings and hidden world duties to EnvAgent. For an imported ensemble with Copilot, split scenes and communication scopes into multiple Chats in one Room so each character carries its memory across them.

Old save formats migrate automatically at startup. If a preset still needs review, choose “Upgrade preset”. The editor offers an editable prompt and keeps any existing draft. After you send it, PresetAgent checks templates and dependencies and opens the affected drafts. It repairs them while keeping the original package identity, signer, scope, and deployment record. Legacy `PluginAgent` workers remain read-only history. Start new chats after validation passes. If assets or signing material are missing, keep the old project and saves, provide the missing source files, and keep secrets out of chat.
