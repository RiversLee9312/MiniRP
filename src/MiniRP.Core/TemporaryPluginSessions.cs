using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class TemporaryPluginSessions(PluginRuntime plugins, AgentSession.Factory agentSessions, Func<Provider> chatProvider,
    Func<JsonObject, string> readInput, Func<JsonArray, JsonObject, JsonArray> pageMessages)
{
    private readonly ConcurrentDictionary<string, TemporarySession> temporary = new();
    private sealed record TemporarySession(string Owner, string Preset, AgentSession Session, SemaphoreSlim Gate);

    public async Task<JsonArray> Read(PluginPackage package, JsonObject args, string id, CancellationToken ct)
    {
        var entry = PluginTemporarySession(id, package);
        await entry.Gate.WaitAsync(ct);
        try
        {
            // A close, scope change or package replacement may have won the gate.
            var current = PluginTemporarySession(id, package);
            return pageMessages(current.Session.History, args);
        }
        finally { entry.Gate.Release(); }
    }

    public async Task<JsonNode?> Run(PluginPackage package, JsonObject context, string op,
        JsonObject args, string id, CancellationToken ct)
    {
        if (op == "createTemporarySession")
        {
            var key = WorkspaceIds.New();
            var temporaryContext = new JsonObject { ["session"] = key, ["agent"] = "temporary", ["preset"] = JsonValues.Clone(context["preset"]) };
            var session = agentSessions.OpenForPlugin(package, "temporary", chatProvider, temporaryContext);
            temporary[key] = new(package.StorageKey, context.GetString("preset"), session, new(1));
            return new JsonObject { ["id"] = key };
        }
        var item = PluginTemporarySession(id, package, requireScope: op != "closeTemporary");
        await item.Gate.WaitAsync(ct);
        try
        {
            PluginTemporarySession(id, package, requireScope: op != "closeTemporary");
            if (op == "closeTemporary")
            {
                temporary.TryRemove(id, out _);
                item.Session.Dispose();
                return new JsonObject { ["closed"] = true };
            }
            var result = await item.Session.Run(args.GetString("system", "You are a concise assistant."), readInput(args),
                AgentSkill.SubagentTask,
                ct);
            return new JsonObject { ["text"] = result.GetString("content") };
        }
        finally { item.Gate.Release(); }
    }

    private TemporarySession PluginTemporarySession(string id, PluginPackage package, bool requireScope = true)
    {
        if (!temporary.TryGetValue(id, out var session) || session.Owner != package.StorageKey ||
            session.Session.CreatorGroup() != PrincipalGroup.Plugin(package))
            throw new ArgumentException("Unknown temporary session.");
        if (requireScope) plugins.RequireScope(package, session.Preset);
        return session;
    }

    public async Task Drain()
    {
        foreach (var entry in temporary.Values)
        {
            await entry.Gate.WaitAsync();
            entry.Session.Dispose();
            entry.Gate.Dispose();
        }
    }
}
