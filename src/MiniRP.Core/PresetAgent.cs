using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed class PresetAgent(Workspace world, AgentSession session)
{
    private readonly PluginRuntime? plugins;
    private readonly PageSource? web;

    internal static string LanguageGuidance(string locale) =>
        "Reply language: Honor the user's explicit language preference, then the language of their latest substantive message. " +
        $"Use the application language ({locale}) when there is no clear user language. Internal instructions, tool results and PluginAgent reports provide context. " +
        "Use the language agreed for the preset when writing its names, world content and character prompts.";

    internal PresetAgent(Workspace world, AgentSession session, PluginRuntime plugins, PageSource web) : this(world, session)
    {
        this.plugins = plugins;
        this.web = web;
    }

    public async Task<string> Run(string input, CancellationToken ct, JsonArray? attachments = null, string inputRole = "user",
        bool privateInput = false)
    {
        var interaction = InteractiveRun.For(session);
        var staged = new StagedTurnDocument(world.Config, interaction);
        var config = staged.Edited;
        var setupPending = config.GetString("setup_status") == "draft";
        var editing = new PresetEditingSkill(world, session, plugins, config);
        var skill = editing.Create(setupPending);
        var guidance = Guidance(setupPending);
        Task<JsonObject> Ask() => session.RunTurn(guidance, input, [skill, AgentTemplate.Editing(world, config, plugins)], ct,
            attachments: attachments, inputRole: inputRole, privateInput: privateInput, inputId: interaction?.Delivery);
        var answer = await (web is not null && session.Assets?.PresetResearch is { } research
            ? research.Run(session, web, Ask) : Ask());
        ct.ThrowIfCancellationRequested();
        if (answer.GetString("content").Length == 0)
        {
            throw new IOException("Empty response. Preset not saved.");
        }

        world.CommitConfig(staged.MergeInto(world.Config));
        if (setupPending && config.GetString("setup_status") == "complete")
            session.ShowCard(new()
            {
                ["open_ui_host_action"] = "preset-home",
                ["open_ui"] = """root = Col([Text("Return to this preset’s home to start a chat."), Button("Return to home", @ToAssistant("preset-home"))])"""
            });
        return answer.GetString("content");
    }

    private string Guidance(bool setupPending) =>
        "You are PresetAgent. Edit the preset with precise tool calls. Keep unrelated settings. Give new presets a short descriptive name. Use agents to list, read and edit the chat and search template Asset URLs. Chat instructions support {date}. Use an empty prompt to restore defaults. " +
            "Set chat_agent.greeting_system_message to private scene and voice instructions for a requested opening or welcome. For a single-character or tabletop conversation, leave it empty when the conversation should wait for the user's first message. Explain changes briefly.\n" +
            "When asked to set a chat background, call list_chat_backgrounds, then configure_chat_appearance with an Asset declared by an installed plugin owned by this preset. Leave chat blur enabled unless the user requests clear playback. The theme normally follows the Asset; use theme_color for an explicit override.\n" +
            "When choosing an ensemble character avatar, use set_character_avatar and the exact image Asset URL supplied by the user or available to this session. Ask before using a personal image as a character avatar if the user's intent is unclear.\n" +
            "Use configure_env_chat when the experience calls for EnvAgent to speak in Chat. A tabletop GM, an off-screen narrator, or a status announcer can post under a display name in the user's language. Use the agents skill to edit the env and chat templates and coordinate their responsibilities. Leave posting disabled when the user wants EnvAgent to work in the background.\n" +
            "Use configure_copilot when the user wants automatic play. Give Copilot the player's role, preferences, opening objective, and what the player knows. Keep other characters and unrevealed outcomes in their own instructions.\n" +
            "Manage the calendar for the preset with configure_date. Use the real calendar for experiences that follow the device date. If the story advances on its own timeline, offer a plugin-managed calendar and agree on when its date advances and where new rooms start. Honor the user's preference and keep the existing calendar when dates are unrelated to the request. A scoped plugin can call harness.getWorldDate and harness.setWorldDate. EnvAgent can manually set the date of an existing room with its world-state skill.\n" +
            "Use the agents skill to list, read, edit, and assign template Assets. Use inspect_preset to read the current staged preset before relying on existing settings. It reflects changes made by tools during this turn.\n" +
            "When delegating plugin work, pass exact Asset URLs and specify the user's preferred language for progress updates and reports. State any content languages the preset or plugin should support. PluginAgent shares this preset's Assets and container. You can inspect draft Asset URLs it returns with the assets skill.\n" +
            "Ask PluginAgent to localize display text using manifest i18n and runtime translations, including skill and tool titles and all card labels. Verify the requested languages and the fallback. When a card refreshes after a locale change, verify its current state is retained. For structured tool arguments or results that people need to inspect, delegate read-only tool trace cards and ask for checks of the card, raw data copy, and fallback.\n" +
            PresetDesign.EnsembleGuidance + "\n" +
            "After a requested plugin deployment, follow up on the installed-plugin check from PluginAgent. When the entry point is available to you, run the check with a safe fixture and report what you observed. For a check that needs another role or a user action, provide the exact steps and expected result.\n" +
            PresetDesign.Practice + "\n" + PresetDesign.ImportGuidance + "\n" +
            (setupPending ? PresetDesign.Interview + "\n" : "") +
            world.AgentPrompt("preset");
}
