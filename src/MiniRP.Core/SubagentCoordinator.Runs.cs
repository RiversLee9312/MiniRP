using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator
{
    private readonly Dictionary<(string Preset, string Run), FlowTopic> runTopics = new();

    internal static string RunReceiptKey(string run) => AgentRun.Prefix + "children/" + WorkspaceIds.Require(run);

    internal static SubagentRunUpdate? ReadRunReceipt(MemoryDb db, string run) =>
        ReadRunReceipt(db.Get(RunReceiptKey(run)), run);

    private static SubagentRunUpdate? ReadRunReceipt(string? record, string run)
    {
        if (record is null or "{}") return null;
        var stored = JsonValues.ParseObject(record);
        var report = stored.GetString("content") is { Length: > 0 } legacy && legacy.StartsWith(CompletionHeader, StringComparison.Ordinal)
            ? Update(JsonValues.ParseObject(legacy[CompletionHeader.Length..])) : Update(stored);
        return report.Run == run && IsStoredWorkerId(report.Id) && report.Status is
            "running" or "finished" or "failed" or "cancelled" or "interrupted" or "archived" ? report : null;
    }

    private static bool IsStoredWorkerId(string id) => WorkspaceIds.IsValid(id) ||
        id.Length == 12 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private void RequireParent(MemoryDb caller, string preset)
    {
        WorkspaceIds.Require(preset);
        if (!string.Equals(Path.GetFullPath(caller.Path), Path.GetFullPath(PresetDatabase(preset)),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Only the parent preset session can control this subagent run.");
    }

    private Worker? FindRun(string preset, string run) => running.FirstOrDefault(pair =>
        pair.Key.Preset == preset && pair.Value.Run == run).Value;

    private SubagentRunUpdate? RestoreRun(MemoryDb db, string preset, string run)
    {
        var receipt = ReadRunReceipt(db, run);
        if (receipt is { Status: not "running" }) return receipt;
        if (receipt is null && db.Get(RunReceiptKey(run)) != "{}") return null;
        var folder = PresetPath(preset);
        if (!Directory.Exists(folder)) return null;
        foreach (var directory in Directory.EnumerateDirectories(folder))
        {
            var path = Path.Combine(directory, "worker.json");
            if (!File.Exists(path)) continue;
            try
            {
                if (JsonValues.ParseObject(File.ReadAllText(path)).GetString("_run") != run) continue;
            }
            catch (System.Text.Json.JsonException) { continue; }
            _ = Read(preset, Path.GetFileName(directory));
            return ReadRunReceipt(db, run) is { Status: not "running" } restored ? restored : null;
        }
        return null;
    }

    internal Task<CancelReceipt> CancelRun(MemoryDb caller, string preset, SubagentRunRequest input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireParent(caller, preset);
        lock (gate)
        {
            if (FindRun(preset, WorkspaceIds.Require(input.Run)) is { } worker)
            {
                var requested = !worker.Cancellation.IsCancellationRequested;
                if (requested) _ = worker.Cancellation.CancelAsync();
                return Task.FromResult(new CancelReceipt(requested));
            }
            return RestoreRun(caller, preset, input.Run) is not null
                ? Task.FromResult(new CancelReceipt(false)) : throw Unavailable();
        }
    }

    internal FlowSession.Binding WatchRun(MemoryDb caller, string preset, string run)
    {
        WorkspaceIds.Require(run);
        RequireParent(caller, preset);
        var subject = HarnessExecution.Current is { Kind: "agent" } execution ? execution.Subject : throw Unavailable();
        void Authorize()
        {
            RequireParent(caller, preset);
            if (caller.Get(RunReceiptKey(run)) is null) throw Unavailable();
        }
        lock (gate)
        {
            Authorize();
            if (!runTopics.TryGetValue((preset, run), out var topic))
            {
                topic = new FlowTopic();
                if (FindRun(preset, run) is { } worker)
                {
                    var entry = running.Single(pair => pair.Key.Preset == preset && pair.Value == worker);
                    topic.Emit(RunValue(new(entry.Key.Id, run, worker.Name, "running", "")), null);
                    runTopics.Add((preset, run), topic);
                }
                else
                {
                    var receipt = RestoreRun(caller, preset, run) ?? throw Unavailable();
                    topic.Emit(RunValue(receipt), null);
                    topic.Complete();
                }
            }
            return new(topic, _ => Authorize(), mode =>
            {
                if (mode is not ("state" or "current")) throw new ArgumentException("Watch a subagent run as StateFlow.");
                Authorize();
            }, FlowOrigin.SubagentRun(subject, run));
        }
    }

    internal async IAsyncEnumerable<SubagentRunUpdate> ReadRun(MemoryDb caller, string preset, SubagentRunRequest input,
        [EnumeratorCancellation] CancellationToken token)
    {
        var binding = WatchRun(caller, preset, input.Run);
        var signal = Channel.CreateBounded<bool>(1);
        using var reader = binding.Topic.Open("state", () => signal.Writer.TryWrite(true), binding.Authorize);
        while (!reader.Completed && await signal.Reader.WaitToReadAsync(token))
        {
            signal.Reader.TryRead(out _);
            if (reader.Read(out var item)) yield return SubagentRunSkill.MethodWatchRun.ReadItem(item!.Value);
        }
    }

    private void PublishRun(string preset, SubagentRunUpdate report)
    {
        if (!runTopics.Remove((preset, report.Run), out var topic)) return;
        topic.Emit(RunValue(report), null);
        topic.Complete();
    }

    internal static JsonNode RunValue(SubagentRunUpdate report) => SubagentRunSkill.MethodWatchRun.WriteItem(report);

    private static UnauthorizedAccessException Unavailable() => new("This subagent run is unavailable.");
}
