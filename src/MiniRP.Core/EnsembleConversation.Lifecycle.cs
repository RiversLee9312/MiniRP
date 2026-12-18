using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

internal sealed partial class EnsembleConversation
{
    private readonly Dictionary<string, FlowTopic> lifecycleFlows = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, LifecycleRequestReceipt> lifecycleReceipts = new Dictionary<string, LifecycleRequestReceipt>();
    internal Action<LifecycleRequestReceipt>? LifecycleSaved { get; set; }

    private void StoreLifecycleReceipt(LifecycleRequestReceipt receipt)
    {
        var entries = (JsonObject)data.GetObject("character_lifecycle_receipts").DeepClone();
        entries.Remove(receipt.Request);
        entries[receipt.Request] = new JsonObject
        {
            ["room"] = world.ChatId,
            ["value"] = LifecycleValue(receipt)
        };
        foreach (var entry in entries.Where(pair => IsLifecycleTerminal(pair.Value.GetObject("value").GetString("status")))
                     .Reverse().Skip(256).ToArray())
            entries.Remove(entry.Key);
        data["character_lifecycle_receipts"] = entries;
    }

    private void RefreshLifecycleReceipts()
    {
        var receipts = new Dictionary<string, LifecycleRequestReceipt>(StringComparer.Ordinal);
        foreach (var (id, row) in data.GetObject("character_lifecycle_receipts"))
        {
            if (!WorkspaceIds.IsValid(id) || row.GetString("room") != world.ChatId || row?["value"] is not JsonObject value)
                continue;
            try
            {
                var receipt = EnsembleManagementSkill.MethodWatchLifecycle.ReadItem(value);
                if (receipt.Request == id && (IsLifecycleTerminal(receipt.Status) || receipt.Status is "pending" or "deferred"))
                    receipts.Add(id, receipt);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.Text.Json.JsonException) { }
        }
        Volatile.Write(ref lifecycleReceipts, receipts);
    }

    internal LifecycleRequestReceipt? LifecycleReceipt(string request) =>
        Volatile.Read(ref lifecycleReceipts).GetValueOrDefault(request);

    private static JsonNode LifecycleValue(LifecycleRequestReceipt receipt) =>
        EnsembleManagementSkill.MethodWatchLifecycle.WriteItem(receipt);

    internal static bool IsLifecycleTerminal(string status) => status is "completed" or "cancelled" or "failed";

    internal void PublishLifecycleReceipt(LifecycleRequestReceipt receipt)
    {
        if (lifecycleFlows.TryGetValue(receipt.Request, out var flow))
        {
            flow.Emit(LifecycleValue(receipt), null);
            if (IsLifecycleTerminal(receipt.Status))
            {
                lifecycleFlows.Remove(receipt.Request);
                flow.Complete();
            }
        }
        LifecycleSaved?.Invoke(receipt);
    }

    internal FlowSession.Binding WatchLifecycle(string request)
    {
        WorkspaceIds.Require(request);
        void RequireReceipt()
        {
            lock (SyncRoot)
                if (LifecycleReceipt(request) is null) throw new UnauthorizedAccessException("This lifecycle request is unavailable.");
        }
        lock (SyncRoot)
        {
            var receipt = LifecycleReceipt(request) ?? throw new UnauthorizedAccessException("This lifecycle request is unavailable.");
            if (!lifecycleFlows.TryGetValue(request, out var flow))
            {
                flow = new FlowTopic();
                flow.Emit(LifecycleValue(receipt), null);
                if (IsLifecycleTerminal(receipt.Status)) flow.Complete();
                else lifecycleFlows.Add(request, flow);
            }
            var execution = HarnessExecution.Current;
            return new(flow, _ => RequireReceipt(), mode =>
            {
                if (mode is not ("state" or "current")) throw new ArgumentException("Watch a lifecycle request as StateFlow.");
                RequireReceipt();
            }, execution is { Kind: "agent" } ? FlowOrigin.RoomLifecycle(execution.Subject, request) : null);
        }
    }

    internal async IAsyncEnumerable<LifecycleRequestReceipt> ReadLifecycle(LifecycleRequest input,
        [EnumeratorCancellation] CancellationToken token)
    {
        var binding = WatchLifecycle(input.Request);
        var changes = Channel.CreateBounded<bool>(1);
        using var reader = binding.Topic.Open("state", () => changes.Writer.TryWrite(true), binding.Authorize);
        while (!reader.Completed && await changes.Reader.WaitToReadAsync(token))
        {
            changes.Reader.TryRead(out _);
            if (reader.Read(out var item)) yield return EnsembleManagementSkill.MethodWatchLifecycle.ReadItem(item!.Value);
        }
    }
}
