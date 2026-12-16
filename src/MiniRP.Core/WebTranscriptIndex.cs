using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record TranscriptSource(Workspace Workspace, string Pane, string Conversation, IList<JsonNode?> Blocks, string Generation,
    bool MessagesOnly, string PluginRun = "")
{
    public int SubagentsIndexed { get; set; }
    public HashSet<string> Subagents { get; } = new(StringComparer.Ordinal);
}
internal sealed record WebDisplayBlock(Workspace Workspace, JsonObject Block, string Id, string Conversation);

/// <summary>Tracks which transcript and display blocks belong to the currently selected workspace.</summary>
internal sealed class WebTranscriptIndex
{
    private readonly object gate = new();
    private readonly Dictionary<string, TranscriptSource> sources = new(StringComparer.Ordinal);
    private readonly Dictionary<JsonObject, WebDisplayBlock> display = new(ReferenceEqualityComparer.Instance);
    private Workspace? owner;

    internal TranscriptSource Project(Workspace workspace, string pane, string conversation, IList<JsonNode?> blocks, bool messagesOnly)
    {
        lock (gate)
        {
            UseOwner(workspace);
            // Appending to the same array preserves the cursor generation.
            if (sources.GetValueOrDefault(pane) is { } current && ReferenceEquals(current.Blocks, blocks) &&
                current.Conversation == conversation && current.MessagesOnly == messagesOnly)
                return current;
            var source = new TranscriptSource(workspace, pane, conversation, blocks, JsonValues.NewId(), messagesOnly);
            sources[pane] = source;
            return source;
        }
    }

    internal TranscriptSource? Find(string pane)
    {
        lock (gate) return sources.GetValueOrDefault(pane);
    }

    internal bool IsCurrent(TranscriptSource source, Func<Workspace> currentWorkspace)
    {
        lock (gate) return ReferenceEquals(source.Workspace, currentWorkspace()) &&
            ReferenceEquals(source, sources.GetValueOrDefault(source.Pane));
    }

    internal void Remove(string pane)
    {
        lock (gate) sources.Remove(pane);
    }

    internal void TrackDisplay(JsonObject block, string id, string conversation, Workspace workspace, Func<Workspace> currentWorkspace)
    {
        if (block["plugin_card"] is not JsonObject && block.GetString("tool").Length == 0 || id.Length == 0) return;
        lock (gate)
        {
            if (!ReferenceEquals(workspace, currentWorkspace())) return;
            UseOwner(workspace);
            display[block] = new(workspace, block, id, conversation);
        }
    }

    internal WebDisplayBlock[] Display(Workspace workspace, string conversation, Func<JsonObject, bool> includes)
    {
        lock (gate)
            return display.Values.Where(block => ReferenceEquals(block.Workspace, workspace) &&
                (block.Conversation.Length == 0 || block.Conversation == conversation) && includes(block.Block)).ToArray();
    }

    internal void Reset()
    {
        lock (gate) UseOwner(null);
    }

    private void UseOwner(Workspace? workspace)
    {
        if (ReferenceEquals(owner, workspace)) return;
        owner = workspace;
        sources.Clear();
        display.Clear();
    }
}
