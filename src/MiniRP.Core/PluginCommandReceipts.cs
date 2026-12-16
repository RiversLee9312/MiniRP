using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private sealed class CommandReceipt(string generation, string origin, string target)
    {
        internal string Generation { get; } = generation;
        internal string Origin { get; } = origin;
        internal string Target { get; } = target;
        internal bool Revoked { get; set; }
        internal TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long CompletedAt { get; set; }
    }

    // Receipts contain only an opaque request and its outcome. They never contain
    // command arguments, user messages, errors, or workspace documents.
    private readonly Dictionary<string, CommandReceipt> commandReceipts = new(StringComparer.Ordinal);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, CommandReceipt> receiptCommands = new();
    private long receiptSequence;

    private void PruneCommandReceipts()
    {
        foreach (var key in commandReceipts.Where(pair =>
            !catalog.Current.Any(package => package.Generation == pair.Value.Generation)).Select(pair => pair.Key).ToArray())
        {
            commandReceipts[key].Revoked = true;
            commandReceipts[key].Completion.TrySetResult("cancelled");
            commandReceipts.Remove(key);
        }
        var completed = commandReceipts.Where(pair => pair.Value.Completion.Task.IsCompleted)
            .OrderByDescending(pair => pair.Value.CompletedAt).Skip(511).Select(pair => pair.Key).ToArray();
        foreach (var key in completed) commandReceipts.Remove(key);
    }

    internal void CompleteMutation(JsonObject command, string outcome)
    {
        if (!command.ContainsKey("_plugin")) return;
        lock (PackageGate)
        {
            if (!receiptCommands.TryGetValue(command, out var receipt)) return;
            receiptCommands.Remove(command);
            receipt.CompletedAt = ++receiptSequence;
            receipt.Completion.TrySetResult(outcome);
            PruneCommandReceipts();
        }
    }

    internal async Task<JsonNode?> WaitForCommand(PluginPackage package, string origin, JsonObject args,
        bool workspaceBlocked, CancellationToken token)
    {
        RequireHostSkill(package, "harness.waitForCommand");
        if (args.Count != 1) throw new ArgumentException("Supply only the command request ID.");
        var request = WorkspaceIds.Require(args.GetString("request"));
        CommandReceipt receipt;
        lock (PackageGate)
        {
            RequireScope(package, origin);
            PruneCommandReceipts();
            if (!commandReceipts.TryGetValue(request, out receipt!) || receipt.Generation != package.Generation ||
                receipt.Origin != origin || receipt.Revoked)
                throw new UnauthorizedAccessException("This command receipt is unavailable.");
            RequireScope(package, receipt.Target);
            if (workspaceBlocked && !receipt.Completion.Task.IsCompleted)
                throw new InvalidOperationException(
                    "This workspace command cannot wait on the workspace queue. Wait from a separate plugin invocation.");
        }
        var status = await receipt.Completion.Task.WaitAsync(token);
        lock (PackageGate)
        {
            RequireScope(package, origin);
            RequireScope(package, receipt.Target);
            if (receipt.Revoked) throw new UnauthorizedAccessException("This command receipt is unavailable.");
            return new JsonObject { ["request"] = request, ["status"] = status };
        }
    }
}
