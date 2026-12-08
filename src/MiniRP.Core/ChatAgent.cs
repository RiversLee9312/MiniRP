using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed class ChatAgent(Workspace workspace, AgentSession session, SearchAgent search,
    string identity = "", bool playsPlayer = false)
{
    internal async Task Prepare(string context, string greeting, long maximum, bool declaredProgress,
        Action<long> reportProgress, CancellationToken token)
    {
        long progress = 0;
        var field = declaredProgress ? "progress" : "percent";
        var range = Tools.Integer();
        range["minimum"] = 0;
        range["maximum"] = maximum;
        var skill = new AgentSkill("room-loading", "Report your preparation progress.",
            new(Tools.Define("room_progress", $"Report your own progress from 0 to {maximum}. Report {maximum} after finishing all loading work.",
                new() { [field] = range }, field)),
            (_, arguments, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (arguments[field] is not JsonValue value || !value.TryGetValue<long>(out var points) ||
                    points < progress || points > maximum)
                    throw new ArgumentException($"Report a whole number from 0 to {maximum} that does not go backwards.");
                if (points > progress && points < maximum) reportProgress(points);
                progress = points;
                return Task.FromResult<JsonNode?>(new JsonObject { [field] = progress });
            }, Required: true);
        var system = "Prepare for the user to enter this ensemble room. Review your identity and chat memberships. " +
            $"Decide how to report your progress with room_progress. Report {field} = {maximum} only after all assigned work is complete.";
        bool Complete() => progress == maximum;
        if (greeting.Length == 0)
        {
            await session.RunTurn(system, identity + "\n\n" + context, [skill], token, submitted: Complete,
                privateInput: true, taskSkillsOnly: true);
            return;
        }
        system += " This is your room opening. Complete these preset instructions as part of preparation. " +
            "Use chat_send for any visible opening messages. Report full progress only after you finish the opening.\n\n" + greeting;
        await Run(context, token, inputRole: "system", privateInput: true, turnInstructions: system,
            taskSkill: skill, submitted: Complete);
    }

    public async Task<string> Run(string input, CancellationToken cancellationToken, JsonArray? attachments = null,
        string inputRole = "user", bool privateInput = false, string turnInstructions = "",
        Func<bool>? finishAfterTool = null, IReadOnlySet<string>? terminalTools = null, string? inputId = null,
        AgentSkill? taskSkill = null, Func<bool>? submitted = null)
    {
        var prompt = playsPlayer ? workspace.Config.GetObject("copilot").GetString("player_prompt") : workspace.AgentPrompt("chat");
        var hasPresetRole = !string.IsNullOrWhiteSpace(prompt) ||
            workspace.Config.GetObject("agentTemplates").GetString("chat", AgentTemplate.BaseUrl("chat")) != AgentTemplate.BaseUrl("chat");
        if (!playsPlayer)
        {
            session.FormatTemplate = instructions => instructions.Replace("{date}", workspace.AgenticSearch
                ? WorldCalendar.Render(WorldCalendar.Today) : workspace.WorldDate, StringComparison.Ordinal);
            if (session.AssignedTemplate is not null || prompt.Length == 0) prompt = AgentSession.TemplateSlot;
        }
        if (!playsPlayer && (workspace.Config.ContainsKey("chat_mode") || workspace.Chat.ContainsKey("mode")))
            prompt += "\n" + PresetDesign.ChatGuidance(workspace.Mode, hasPresetRole && workspace.EnvironmentChatIdentity.Length > 0);
        if (identity.Length > 0) prompt += "\n" + identity;
        if (turnInstructions.Length > 0) prompt += "\n" + turnInstructions;
        if (!workspace.AgenticSearch)
        {
            prompt = prompt.Replace("{date}", workspace.WorldDate, StringComparison.Ordinal);
            if (!playsPlayer) prompt += "\n" + workspace.WorldText;
            prompt += "\nSearchAgent is disabled for this preset. You own research, tool orchestration, and world consistency. " +
                "Use real_search, real_fetch or virtual_search when useful. Edit candidates through their Asset URLs. " +
                "Use cache_library_research to save chosen result refs or a page ref in the Research cache library. Refs expire at the end of this turn. " +
                "Answer the user's request after using the tools.\n" + workspace.State.GetString("chat_search_guidance");
            return await search.RunDirect(session, prompt, input, attachments, cancellationToken, inputRole, privateInput,
                finishAfterTool, terminalTools, inputId, taskSkill, submitted);
        }
        prompt = prompt.Replace("{date}", WorldCalendar.Render(WorldCalendar.Today), StringComparison.Ordinal);
        prompt += "\nUse search when the user asks you to look up information or the answer needs current external facts. " +
            "Use open_url when the user asks you to read a URL, or when you need the source's actual text to verify a search result. " +
            "Use the preset's world and conversation for fictional events unless real-world research is relevant.";
        var tools = new JsonArray(
            Tools.Define("search", "Find relevant online sources for a query.", new()
            {
                ["query"] = Tools.String()
            }, "query"),
            Tools.Define("open_url", "Read a web page as Markdown. Long bodies are returned as an Asset URL for inspection with assets.", new()
            {
                ["url"] = Tools.String()
            }, "url"));
        async Task<JsonNode?> Execute(string name, JsonObject arguments, CancellationToken token) => name switch
        {
            "search" => Supply(ResearchResult.Public(await search.Run("search", arguments.GetString("query"), token, session))),
            "open_url" => await OpenUrl(arguments.GetString("url"), token),
            _ => throw new ArgumentException("Unknown chat tool: " + name)
        };
        var research = new AgentSkill("search", "Find and read online sources when useful.", tools, Execute, Required: true);
        var response = await session.RunTurn(prompt, input, taskSkill is null ? [research] : [research, taskSkill], cancellationToken,
            submitted: submitted, terminalTools: terminalTools, attachments: attachments, inputRole: inputRole, privateInput: privateInput,
            finishAfterTool: finishAfterTool, inputId: inputId);
        return response.GetString("content");
    }

    private async Task<JsonObject> OpenUrl(string url, CancellationToken ct)
    {
        var page = Supply(ResearchResult.PublicPage(await search.Run("page", url, ct, session), url));
        if (session.Assets is not { } assets || page.GetString("content") is not { Length: > 0 } markdown) return page;
        var output = await assets.Output.Publish(markdown, "webpage.md", "text/markdown", ct);
        if (!output.ContainsKey("asset_url")) return page;
        page.Remove("content");
        if (page["asset_url"] is { } cached) page["source_asset_url"] = cached.DeepClone();
        foreach (var (field, value) in output) page[field] = JsonValues.Clone(value);
        return page;
    }

    private JsonObject Supply(JsonObject result)
    {
        session.Assets?.GrantResearch(result.GetString("asset_url"));
        foreach (var item in result.GetArray("results"))
            session.Assets?.GrantResearch(item.GetString("asset_url"));
        return result;
    }
}
