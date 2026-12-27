using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed class ChatAgent(Workspace workspace, AgentSession session, PageSource? web = null,
    string identity = "", bool playsPlayer = false)
{
    internal async Task Prepare(string context, string greeting, long maximum, bool declaredProgress,
        Action<long> reportProgress, CancellationToken token)
    {
        long progress = 0;
        var field = declaredProgress ? "progress" : "percent";
        Task<PreparationReport> Report(PreparationReport input, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var points = input switch
            {
                LoadingProgress value when declaredProgress => value.Progress,
                LoadingPercent value when !declaredProgress => value.Percent,
                _ => throw new ArgumentException($"Report {field}.")
            };
            if (points < progress || points > maximum)
                throw new ArgumentException($"Report a whole number from 0 to {maximum} that does not go backwards.");
            if (points > progress && points < maximum) reportProgress(points);
            progress = points;
            return Task.FromResult(input);
        }
        var action = RoomLoadingSkill.MethodRoomProgress.Bind(Report);
        // The manifest selects exactly one branch of the contract for this participant.
        var method = action.Definition.GetObject("function");
        var branch = method.GetObject("parameters").GetArray("oneOf").OfType<JsonObject>()
            .Single(schema => schema.GetObject("properties").ContainsKey(field));
        var range = branch.GetObject("properties").GetObject(field);
        range["minimum"] = 0;
        range["maximum"] = maximum;
        method["parameters"] = branch.DeepClone();
        method["returns"] = branch.DeepClone();
        var skill = RoomLoadingSkill.Contract.Bind("chat", true, [action], new());
        var system = "Prepare for the user to enter this ensemble room. Review your identity and chat memberships. " +
            $"Decide how to report your progress with roomProgress. Report {field} = {maximum} only after all assigned work is complete.";
        bool Complete() => progress == maximum;
        if (greeting.Length == 0)
        {
            await session.RunTurn(system, identity + "\n\n" + context, [skill], token, submitted: Complete,
                privateInput: true, taskSkillsOnly: true);
            return;
        }
        system += " This is your room opening. Complete these preset instructions as part of preparation. " +
            "Use chatSend for any visible opening messages. Report full progress only after you finish the opening.\n\n" + greeting;
        await Run(context, token, inputRole: "system", privateInput: true, turnInstructions: system,
            taskSkill: skill, submitted: Complete);
    }

    public async Task<string> Run(string input, CancellationToken cancellationToken, JsonArray? attachments = null,
        string inputRole = "user", bool privateInput = false, string turnInstructions = "",
        Func<bool>? finishAfterTool = null, string? inputId = null,
        AgentSkill? taskSkill = null, Func<bool>? submitted = null)
    {
        var prompt = playsPlayer ? workspace.Config.GetObject("copilot").GetString("player_prompt") : workspace.AgentPrompt("chat");
        var hasPresetRole = !string.IsNullOrWhiteSpace(prompt) ||
            PresetLibrary.AssetReference(workspace.Config.GetObject("agentTemplates"), "chat", AgentTemplate.BaseUrl("chat")) != AgentTemplate.BaseUrl("chat");
        if (!playsPlayer)
        {
            session.FormatTemplate = instructions => instructions.Replace("{date}",
                WorldCalendar.Render(WorldCalendar.Today), StringComparison.Ordinal);
            if (session.AssignedTemplate is not null || prompt.Length == 0) prompt = AgentSession.TemplateSlot;
        }
        if (!playsPlayer && (workspace.Config.ContainsKey("chat_mode") || workspace.Chat.ContainsKey("mode")))
            prompt += "\n" + PresetDesign.ChatGuidance(workspace.Mode, hasPresetRole && workspace.EnvironmentChatIdentity.Length > 0);
        if (identity.Length > 0) prompt += "\n" + identity;
        if (turnInstructions.Length > 0) prompt += "\n" + turnInstructions;
        prompt = prompt.Replace("{date}", WorldCalendar.Render(WorldCalendar.Today), StringComparison.Ordinal);
        if (workspace.SearchEnabled)
            prompt += "\nUse the Search Skill when the user asks you to look up information or the answer needs current external facts. " +
                "Use openUrl when the user asks you to read a URL, or when you need the source's actual text to verify a search result. " +
                "Use the preset's world and conversation for fictional events unless real-world research is relevant.";
        Task<JsonObject> Ask() => session.RunTurn(prompt, input, taskSkill is null ? [] : [taskSkill], cancellationToken,
            submitted: submitted, attachments: attachments, inputRole: inputRole, privateInput: privateInput,
            finishAfterTool: finishAfterTool, inputId: inputId);
        var search = workspace.SearchEnabled && web is not null
            ? new SearchTurn("direct", "", workspace, session) : null;
        var response = search is null ? await Ask() : await SearchTurn.InContext(session, search, web!, Ask);
        return response.GetString("content");
    }
}

[Variant(typeof(LoadingProgress)), Variant(typeof(LoadingPercent))]
internal abstract record PreparationReport;
internal sealed record LoadingProgress(long Progress) : PreparationReport;
internal sealed record LoadingPercent(long Percent) : PreparationReport;

[Skill("RoomLoading", "Report your preparation progress.", SkillAccess.Private, "chat")]
internal interface IRoomLoading
{
    [Action("Report this character's preparation progress with percent or progress as specified by the room. Report the maximum only after all loading work is finished. The room uses progress to coordinate opening.", SessionState = true)]
    Task<PreparationReport> RoomProgress(PreparationReport input, CancellationToken ct);
}
