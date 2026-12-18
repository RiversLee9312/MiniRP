using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal Func<JsonObject, bool>? WorkspaceQueueBlocked { get; init; }

    private enum CommandStatus { Queued, Running, Completed, Failed, Cancelled, Interrupted, Revoked }

    private sealed class CommandReceipt(string request, PluginPackage package, string origin, string target)
    {
        internal string Request { get; } = request;
        internal PluginPackage Package { get; } = package;
        internal string Generation => Package.Generation;
        internal string Origin { get; } = origin;
        internal string Target { get; } = target;
        internal CommandStatus Status { get; set; } = CommandStatus.Queued;
        internal bool Pending => Status is CommandStatus.Queued or CommandStatus.Running;
        internal long CompletedAt { get; set; }
        internal WorkspaceCommandQueue.Operation? Operation { get; set; }
        internal FlowTopic Flow { get; } = new();
        internal TaskCompletionSource Terminal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal JsonObject Value() => new() { ["request"] = Request, ["status"] = Status.ToString().ToLowerInvariant() };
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
            ExpireCommandReceipt(key);
        var completed = commandReceipts.Where(pair => pair.Value.CompletedAt != 0)
            .OrderByDescending(pair => pair.Value.CompletedAt).Skip(511).Select(pair => pair.Key).ToArray();
        foreach (var key in completed) ExpireCommandReceipt(key);
    }

    private void ExpireCommandReceipt(string key)
    {
        var receipt = commandReceipts[key];
        RevokeCommandReceipt(receipt);
        commandReceipts.Remove(key);
    }

    private void RevokeCommandReceipt(CommandReceipt receipt)
    {
        receipt.Status = CommandStatus.Revoked;
        receipt.Operation?.RequestCancellation();
        receipt.Flow.Retire();
        receipt.Terminal.TrySetResult();
        if (receipt.CompletedAt == 0) receipt.CompletedAt = ++receiptSequence;
    }

    internal void CompleteMutation(JsonObject command, string outcome)
    {
        if (!command.ContainsKey("_plugin")) return;
        lock (PackageGate)
        {
            if (!receiptCommands.TryGetValue(command, out var receipt)) return;
            receiptCommands.Remove(command);
            receipt.Operation = null;
            if (!receipt.Pending) return;
            FinishCommand(receipt, outcome switch
            {
                "completed" => CommandStatus.Completed,
                "failed" => CommandStatus.Failed,
                "cancelled" => CommandStatus.Cancelled,
                _ => throw new ArgumentException("Invalid workspace command outcome.", nameof(outcome))
            });
            PruneCommandReceipts();
        }
    }

    private const string CommandReceiptPrefix = "_context/commands/v1/";

    private static string ReceiptKey(string request) => CommandReceiptPrefix + request;

    private void SaveCommand(CommandReceipt receipt)
    {
        using var db = SettingsDb(receipt.Package);
        var value = receipt.Value();
        value["origin"] = receipt.Origin;
        value["target"] = receipt.Target;
        db.WriteInternal((ReceiptKey(receipt.Request), value.ToJsonString()));
        if (!receipt.Pending)
            db.Execute("""
                DELETE FROM entries WHERE key IN (
                    SELECT key FROM entries WHERE key GLOB ? AND json_valid(content)
                        AND json_extract(content, '$.status') NOT IN ('queued', 'running')
                    ORDER BY updated_at DESC, key DESC LIMIT -1 OFFSET 512
                )
                """, CommandReceiptPrefix + "*");
    }

    private void FinishCommand(CommandReceipt receipt, CommandStatus status)
    {
        receipt.Status = status;
        receipt.CompletedAt = ++receiptSequence;
        try { SaveCommand(receipt); }
        finally
        {
            receipt.Flow.Emit(receipt.Value(), null);
            receipt.Flow.Complete();
            receipt.Terminal.TrySetResult();
        }
    }

    internal void BeginMutation(JsonObject command, WorkspaceCommandQueue.Operation operation)
    {
        lock (PackageGate)
        {
            if (!receiptCommands.TryGetValue(command, out var receipt)) return;
            if (!receipt.Pending)
            {
                operation.RequestCancellation();
                operation.Token.ThrowIfCancellationRequested();
            }
            RequireCommand(receipt, receipt.Package, receipt.Origin);
            operation.Token.ThrowIfCancellationRequested();
            receipt.Operation = operation;
            receipt.Status = CommandStatus.Running;
            SaveCommand(receipt);
            receipt.Flow.Emit(receipt.Value(), null);
        }
    }

    private CommandReceipt FindCommand(PluginPackage package, string origin, string request)
    {
        WorkspaceIds.Require(request);
        RequireScope(package, origin);
        if (!commandReceipts.TryGetValue(request, out var receipt))
        {
            using var db = SettingsDb(package);
            var value = JsonValues.ParseObject(db.Get(ReceiptKey(request)) ?? "{}");
            if (value.GetString("origin") != origin || value.GetString("request") != request)
                throw CommandUnavailable();
            var target = value.GetString("target");
            RequireScope(package, target);
            var stored = value.GetString("status") switch
            {
                "queued" or "running" or "interrupted" => CommandStatus.Interrupted,
                "completed" => CommandStatus.Completed,
                "failed" => CommandStatus.Failed,
                "cancelled" => CommandStatus.Cancelled,
                _ => throw CommandUnavailable()
            };
            receipt = new(request, package, origin, target);
            FinishCommand(receipt, stored);
            commandReceipts.Add(request, receipt);
        }
        RequireCommand(receipt, package, origin);
        return receipt;
    }

    private void RequireCommand(CommandReceipt receipt, PluginPackage package, string origin)
    {
        if (receipt.Status == CommandStatus.Revoked || receipt.Generation != package.Generation || receipt.Origin != origin)
            throw CommandUnavailable();
        RequireScope(package, origin);
        RequireScope(package, receipt.Target);
    }

    private static UnauthorizedAccessException CommandUnavailable() => new("This workspace command is unavailable.");

    internal async Task<JsonObject> WaitCommand(Invocation invocation, string request, CancellationToken token)
    {
        CommandReceipt receipt;
        var origin = invocation.Environment.GetString("preset");
        lock (PackageGate)
        {
            receipt = FindCommand(invocation.Package, origin, request);
            RequireCommandWait(invocation, receipt);
        }
        await receipt.Terminal.Task.WaitAsync(token);
        lock (PackageGate)
        {
            RequireCommand(receipt, invocation.Package, origin);
            return receipt.Value();
        }
    }

    private void RequireCommandWait(Invocation invocation, CommandReceipt receipt)
    {
        if (receipt.Pending && WorkspaceQueueBlocked?.Invoke(invocation.Environment) == true)
            throw new InvalidOperationException("This workspace command cannot wait on the workspace queue. Wait from a separate plugin invocation.");
    }

    internal JsonObject CancelCommand(Invocation invocation, string request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (PackageGate)
        {
            var receipt = FindCommand(invocation.Package, invocation.Environment.GetString("preset"), request);
            var requested = receipt.Pending && receipt.Operation?.Token.IsCancellationRequested != true;
            if (requested)
            {
                if (receipt.Operation is { } active) active.RequestCancellation();
                else FinishCommand(receipt, CommandStatus.Cancelled);
            }
            return new() { ["requested"] = requested };
        }
    }

    internal FlowSession.Binding WatchCommand(Invocation invocation, string request)
    {
        RequireInvocation(invocation);
        RequireHostSkill(invocation.Package, "harness.watchCommand", invocation.SkillSource);
        var origin = invocation.Environment.GetString("preset");
        lock (PackageGate)
        {
            var receipt = FindCommand(invocation.Package, origin, request);
            return new(receipt.Flow, _ =>
            {
                RequireInvocation(invocation);
                lock (PackageGate) RequireCommand(receipt, invocation.Package, origin);
            }, mode =>
            {
                lock (PackageGate)
                {
                    if (mode is not ("state" or "current")) throw new ArgumentException("Watch a workspace command as StateFlow.");
                    RequireCommand(receipt, invocation.Package, origin);
                    if (mode == "state") RequireCommandWait(invocation, receipt);
                }
            });
        }
    }

    private void RevokeScopedCommands(PluginPackage package, PluginScope scope)
    {
        foreach (var receipt in commandReceipts.Values)
        {
            if (receipt.Generation == package.Generation && (!scope.Allows(receipt.Origin) || !scope.Allows(receipt.Target)))
                RevokeCommandReceipt(receipt);
        }
        using var db = SettingsDb(package);
        var revoked = db.Query("SELECT key,content FROM entries WHERE key GLOB ?", CommandReceiptPrefix + "*")
            .Where(entry =>
            {
                var value = JsonValues.ParseObject(entry.GetValueOrDefault("content") ?? "{}");
                return !scope.Allows(value.GetString("origin")) || !scope.Allows(value.GetString("target"));
            }).Select(entry => (entry["key"]!, (string?)null)).ToArray();
        db.WriteInternal(revoked);
    }
}
