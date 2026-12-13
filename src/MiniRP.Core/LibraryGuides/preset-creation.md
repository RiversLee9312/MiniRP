# Create a preset with the user

## Start the conversation

Use the user's language, or the app language before they write. Speak plainly. In the first reply, ask what kind of world, situation, or experience they want. Give a couple of short examples when that helps. Mention that they can send their own setting documents or a character card from SillyTavern or a similar app for import into MiniRP. Wait for their answer.

Ask one question per reply. Skip decisions they have already made. Keep system instructions private and make decisions about implementation on their behalf. Let the user choose how they want to play.

## Decide how play works

- Offer three ways to play in everyday language. They can talk to one character while the world changes, follow a cast across shared scenes, or play a tabletop-style game with a game master who runs scenes and rules. Use the `rooms` Library topic when setting up an ensemble. Agree on the player's role, the supporting characters, and where they meet.
- Once the user has chosen a play style, ask whether they want to play their character themselves or let Copilot take the role. Explain that they can message Copilot to guide it and that it pauses to ask about major decisions. Honor any choice they have already made. Set `copilot.enabled` in the preset Library to their choice. If they enable it, establish the player's character and starting objective.
- Read the `search` Library topic before discussing delegated search. Explain what it would do for this experience. For a non-ensemble game run by a game master, suggest letting the game master look up rules and world details directly. Honor the user's choice to enable or disable the separate search agent.
- Offer to help set a preset background when it fits. Let the user know they can return to adjust how characters speak or ask for a plugin to support a new game mechanic.

## Build the preset

For imports, preserve the original voice, opening, rules, and world facts. Use `assets` to inspect the material. For an archive or a PNG character card, inspect the files or card metadata in the container. Save long material as titled, categorized knowledge entries in the preset's Library. Use the supplied material to answer questions the user has already addressed.

Choose a short name. Put the opening in the greeting, playable scenes and cast in the corresponding fields, and hidden world or research instructions in the corresponding Agent configuration. Keep essential identity, behavior rules, and when to look things up in character instructions.

Before drafting or revising the preset's system prompts and writing guidance, call `read_manual` with `topic` set to `roleplay-dialogue`. Apply the [natural roleplay dialogue guide](minirp://assets/minirp.library/roleplay-dialogue) to character and GM instructions, opening greetings, and any guidance that shapes dialogue or narration. Give each speaker concrete voice cues and, where helpful, short examples in the player's language. Review the prompts for stock phrasing, needless recaps, and characters who sound alike. Keep the user's chosen tone and preserve the voice of imported material.

Briefly review the experience with the user before `finish_preset_setup`. Say what was imported or configured and which decisions still need their input.


## Edit the preset and its templates

Use the preset-editing Skill to get the current ContainerURL. Open files with containerFS and use library transactions on the returned handles. The catalog Library lists templates and backgrounds. Read the current root before changing it and preserve unrelated values. A validated write updates the staged document. The current turn keeps its original Agent snapshot.

```js
const container = await skills["preset-editing"].getContainer({})
const fs = skills.containerFS
const file = await fs.getFile({container, path: "preset.library"})
const url = await fs.open({file})
try {
    const store = "preset"
    const read = await skills.library.transaction({url, store, operations: [{op:"get", key:"root"}]})
    const doc = read.results[0]
    doc.chat_mode = "character"
    doc.agentic_search = true
    return await skills.library.transaction({url, store, mode:"readwrite", operations:[{op:"put",key:"root",value:doc}]})
} finally {
    await fs.close({url})
}
```

Use `catalog.library` with store `catalog` for available resources. Assign a template URL in `agentTemplates[role]`. Edit `templates/<role>.library` with store `template` to customize its instructions. Keep its role and URL intact. Editing an installed template creates a preset-owned copy. For a new preset, finish setup only when the user has confirmed the choices.
