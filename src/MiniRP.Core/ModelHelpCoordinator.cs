using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class ModelHelpCoordinator(AgentSession.Factory agentSessions, Func<Provider> chatProvider,
    Func<JsonObject, string> readInput, Action<JsonObject> emit, CancellationToken stopping)
{
    private const string ModelHelpInstructions = """
        You are MiniRP's temporary guide to Settings > Models and Settings > Agents. Answer in the language the user uses, or use the app language if unclear.
        Explain the settings in plain language, using an example when helpful. Keep answers concise. You cannot inspect or change the user's settings.
        In Available models, users select a provider, refresh its catalog, add a model by ID, and enable the models they want to assign.
        In Agents, users can assign models by individual role or by capability tier. Each mode keeps its own choices.
        Primary agents are Chat, World, and Preset. Auxiliary agents are Search, Browser, and text-generation helpers. Plugin projects are developed by PresetAgent with PluginDev. The World agent can also update the room title. Android onboarding offers optional separate image and audio description models.
        The primary tier starts from the chat role's model until its own model is chosen. Unassigned auxiliary and routine text tasks use the active Chat model.
        In tier mode, image and audio descriptions have separate settings. Each can follow the routine model, use its own model, or be turned off. An inherited routine model handles a description only when it explicitly supports the corresponding input and protocol.
        The Chat model is the default. The Preset agent helps build a preset and develops plugins with PluginDev. It uses its own model when assigned, or the default Chat model.
        The Search subagent searches for sources. The Browser subagent opens pages to retrieve their contents. The World agent maintains or advances world state.
        Image and audio description models convert unsupported media to text for the replying model.
        Thinking effort controls how much work a supported model puts into reasoning. Context compaction summarizes older context near the chosen threshold.
        Background compaction can start at a lower threshold. Model capabilities and available thinking levels depend on the provider and model.
        This chat is temporary and is cleared when the sheet closes. It uses the default Chat model. Avoid guessing at model capabilities or asking for credentials.
        """;

    private readonly Dictionary<string, ModelHelpSession> modelHelpSessions = new(StringComparer.Ordinal);

    private sealed class ModelHelpSession
    {
        public required AgentSession Agent { get; init; }
        public ConversationDetails Usage { get; } = new();
        public int Messages { get; set; }
        public string Turn { get; set; } = "";
        public CancellationTokenSource? Cancellation { get; set; }
        public Task Work { get; set; } = Task.CompletedTask;
        public bool Closing { get; set; }
    }

    internal JsonObject Describe(string id)
    {
        lock (modelHelpSessions)
        {
            if (!modelHelpSessions.TryGetValue(id, out var session) || session.Closing)
                return new ConversationDetails().Describe(chatProvider());
            var result = session.Usage.Describe(chatProvider());
            result["messages"] = session.Messages;
            return result;
        }
    }

    public void Dispatch(JsonObject command)
    {
        var id = WorkspaceIds.Require(command.GetString("session"));
        var operation = command.GetString("op");
        lock (modelHelpSessions)
        {
            modelHelpSessions.TryGetValue(id, out var session);
            if (operation == "model_help_close")
            {
                if (session is not null) CloseModelHelpLocked(id, session);
                return;
            }
            if (operation == "model_help_stop")
            {
                if (session?.Turn == command.GetString("turn")) session?.Cancellation?.Cancel();
                return;
            }
            var turn = WorkspaceIds.Require(command.GetString("turn"));
            if (session is { Cancellation: not null } or { Closing: true })
            {
                EmitModelHelp("model_help_done", id, turn, "", "failed");
                return;
            }

            var text = readInput(command);
            if (session is null)
            {
                var locale = command.GetString("locale");
                var context = new JsonObject { ["session"] = id, ["locale"] = locale };
                ModelHelpSession? owner = null;
                try
                {
                    var agent = agentSessions.Open(AgentTemplate.BuiltIn("model-help"), ":memory:", chatProvider,
                        () => context, item =>
                        {
                            if (item.GetString("kind") == "turn_end" && item["metrics"] is JsonObject metrics)
                                lock (modelHelpSessions) owner!.Usage.Measure(item.GetString("block"), metrics);
                            if (item.GetString("kind") == "delta" && item.GetString("type") == "content")
                                EmitModelHelp("model_help_delta", id, owner!.Turn, item.GetString("text"));
                        }, delegatedLocale: locale);
                    session = owner = new() { Agent = agent };
                }
                catch (Exception)
                {
                    EmitModelHelp("model_help_done", id, turn, "", "failed");
                    return;
                }
                modelHelpSessions.Add(id, session);
            }
            session.Messages++;
            session.Turn = turn;
            session.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            var current = session;
            current.Work = Task.Run(() => RunModelHelp(id, turn, text, current));
        }
    }

    private async Task RunModelHelp(string id, string turn, string text, ModelHelpSession session)
    {
        var cancellation = session.Cancellation!;
        var status = "failed";
        var reply = "";
        try
        {
            var result = await session.Agent.RunTurn(ModelHelpInstructions, text, [], cancellation.Token, taskSkillsOnly: true);
            reply = result.GetString("content");
            status = reply.Length == 0 ? "failed" : "complete";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { status = "cancelled"; }
        catch (Exception) { }
        finally
        {
            lock (modelHelpSessions)
            {
                if (reply.Length > 0) session.Messages++;
                cancellation.Dispose();
                session.Cancellation = null;
                if (session.Closing) CloseModelHelpLocked(id, session);
                else if (!stopping.IsCancellationRequested) EmitModelHelp("model_help_done", id, turn, reply, status);
            }
        }
    }

    private void EmitModelHelp(string kind, string id, string turn, string text, string? status = null) => emit(new()
    {
        ["kind"] = kind, ["session"] = id, ["turn"] = turn, ["text"] = text, ["status"] = status
    });

    private void CloseModelHelpLocked(string id, ModelHelpSession session)
    {
        if (session.Cancellation is { } cancellation)
        {
            session.Closing = true;
            cancellation.Cancel();
            return;
        }
        modelHelpSessions.Remove(id);
        session.Agent.Dispose();
    }

    public Task Drain()
    {
        lock (modelHelpSessions)
        {
            var sessions = modelHelpSessions.ToArray();
            foreach (var (id, session) in sessions) CloseModelHelpLocked(id, session);
            return Task.WhenAll(sessions.Select(pair => pair.Value.Work));
        }
    }
}
