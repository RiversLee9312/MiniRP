using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record WorkspaceCommandUpdate(string Request, string Status);

[Skill("Sessions", "Interact with authorized sessions and observe queued commands.", SkillAccess.Public)]
internal interface ISessions
{
    [Hook("Current and recent queued commands for this installation and preset. Match the request ID from the queued receipt.",
        Permission = "harness.write")]
    SkillHook<WorkspaceCommandUpdate[]> CommandStatus { get; }
}

internal sealed partial class PluginRuntime
{
    internal Func<JsonObject, bool>? WorkspaceQueueBlocked { get; init; }

    private sealed class CommandReceipt(string request, string generation, string origin, string target)
    {
        internal string Request { get; } = request;
        internal string Generation { get; } = generation;
        internal string Origin { get; } = origin;
        internal string Target { get; } = target;
        internal bool Revoked { get; set; }
        internal string Status { get; set; } = "queued";
        internal long CompletedAt { get; set; }
    }

    // Receipts contain only an opaque request and its outcome. They never contain
    // command arguments, user messages, errors, or workspace documents.
    private readonly Dictionary<string, CommandReceipt> commandReceipts = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Generation, string Preset), SkillHook<WorkspaceCommandUpdate[]>> commandUpdates = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, CommandReceipt> receiptCommands = new();
    private long receiptSequence;

    private void PruneCommandReceipts()
    {
        foreach (var key in commandReceipts.Where(pair =>
            !catalog.Current.Any(package => package.Generation == pair.Value.Generation)).Select(pair => pair.Key).ToArray())
            ExpireCommandReceipt(key);
        var completed = commandReceipts.Where(pair => pair.Value.CompletedAt != 0)
            .OrderByDescending(pair => pair.Value.CompletedAt).Skip(511).Select(pair => pair.Key).ToArray();
        foreach (var key in completed) ExpireCommandReceipt(key);
        foreach (var key in commandUpdates.Keys.Where(key => !catalog.Current.Any(package => package.Generation == key.Generation)).ToArray())
        {
            commandUpdates[key].Source.Binding.Topic.Retire();
            commandUpdates.Remove(key);
        }
        foreach (var key in commandUpdates.Keys) PublishCommands(key.Generation, key.Preset);
    }

    private void ExpireCommandReceipt(string key)
    {
        var receipt = commandReceipts[key];
        RevokeCommandReceipt(receipt);
        commandReceipts.Remove(key);
    }

    private void RevokeCommandReceipt(CommandReceipt receipt)
    {
        receipt.Revoked = true;
        if (receipt.CompletedAt == 0) receipt.CompletedAt = ++receiptSequence;
    }

    internal void CompleteMutation(JsonObject command, string outcome)
    {
        if (!command.ContainsKey("_plugin")) return;
        lock (PackageGate)
        {
            if (!receiptCommands.TryGetValue(command, out var receipt)) return;
            receiptCommands.Remove(command);
            if (receipt.Revoked) return;
            receipt.CompletedAt = ++receiptSequence;
            receipt.Status = outcome;
            PruneCommandReceipts();
        }
    }

    private IEnumerable<CommandReceipt> VisibleCommands(string generation, string preset) => commandReceipts.Values
        .Where(receipt => receipt.Generation == generation && receipt.Origin == preset && !receipt.Revoked);

    private void PublishCommands(string generation, string preset)
    {
        if (commandUpdates.TryGetValue((generation, preset), out var source))
            source.Publish(VisibleCommands(generation, preset).Select(receipt => new WorkspaceCommandUpdate(receipt.Request, receipt.Status)).ToArray());
    }

    internal FlowSession.Binding OpenCommandStatus(PluginPackage package, string origin, Func<bool> workspaceBlocked)
    {
        void RequireAccess()
        {
            RequireHostHook(package, "harness", SessionsSkill.Contract.Url("commandStatus"));
            RequireScope(package, origin);
        }
        lock (PackageGate)
        {
            RequireAccess();
            var key = (package.Generation, origin);
            if (!commandUpdates.TryGetValue(key, out var updates))
            {
                commandUpdates[key] = updates = SessionsSkill.NewCommandStatus();
                PublishCommands(package.Generation, origin);
            }
            return new(updates.Source.Binding.Topic, _ => { lock (PackageGate) RequireAccess(); }, mode =>
            {
                lock (PackageGate)
                {
                    RequireAccess();
                    if (mode != "current" && workspaceBlocked() && VisibleCommands(package.Generation, origin).Any(receipt => receipt.CompletedAt == 0))
                        throw new InvalidOperationException(
                            "This workspace command cannot wait on the workspace queue. Collect its Hook from a separate plugin invocation.");
                }
            });
        }
    }
}
