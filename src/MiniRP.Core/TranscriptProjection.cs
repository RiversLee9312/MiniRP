using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class TranscriptProjection(Func<Workspace> currentWorkspace, Func<string> selectedConversation,
    Func<JsonObject, string, string?, Workspace?, string?, JsonObject> renderBlock)
{
    private const int TranscriptPageSize = 80;
    private readonly WebTranscriptIndex transcripts = new();

    public void TrackDisplay(JsonObject block, string id, string conversation, Workspace workspace) =>
        transcripts.TrackDisplay(block, id, conversation, workspace, currentWorkspace);

    public WebDisplayBlock[] Cards(Workspace workspace) =>
        transcripts.Display(workspace, selectedConversation(), block => block["plugin_card"] is JsonObject);

    public WebDisplayBlock[] ToolTraces(Workspace workspace) =>
        transcripts.Display(workspace, selectedConversation(), block => block.GetString("tool").Length > 0);

    public void Reset() => transcripts.Reset();

    private static string TranscriptPane(JsonObject block) => block.GetString("agent") switch
    {
        "env" or "EnvAgent" => "env",
        "preset" or "PresetAgent" or "plugin" or "PluginAgent" => "preset",
        _ => "chat"
    };

    public JsonArray ProjectRoom(Workspace workspace, PresetConversation conversation, JsonObject? history)
    {
        var blocks = workspace.Chat.GetArray("blocks");
        if (history is null)
            return new JsonArray(blocks.OfType<JsonObject>().Where(block => !PresetConversation.IsPreset(block))
                .Concat(conversation.Blocks.OfType<JsonObject>()).Select(RenderStoredBlock).ToArray());

        var result = new JsonArray();
        foreach (var (pane, source) in new[] { ("chat", blocks), ("env", blocks), ("preset", conversation.Blocks) })
            ProjectPane(workspace, pane, source, history, result);
        return result;
    }

    public JsonArray ProjectPreset(Workspace workspace, PresetConversation conversation, JsonObject? history)
    {
        if (history is null) return new JsonArray(conversation.Blocks.OfType<JsonObject>().Select(RenderStoredBlock).ToArray());
        var result = new JsonArray();
        ProjectPane(workspace, "preset", conversation.Blocks, history, result);
        return result;
    }

    private JsonObject RenderStoredBlock(JsonObject block) => renderBlock(block, block.GetString("conversation"), null, null, null);

    public JsonObject ProjectEnsemble(Workspace workspace, JsonObject item, EnsembleConversation hub, string conversation, bool webHistory)
    {
        if (conversation.Length == 0)
        {
            item["blocks"] = new JsonArray();
            if (webHistory)
            {
                transcripts.Remove("ensemble");
                item["history"] = new JsonObject { ["ensemble"] = null };
            }
            return item;
        }
        var blocks = hub.Blocks(conversation);
        if (!webHistory)
            item["blocks"] = new JsonArray(blocks.OfType<JsonObject>()
                .Where(EnsembleConversation.IsMessage)
                .Select(block => workspace.Pacing.AnimateMessage(renderBlock(block, conversation, null, null, null))).ToArray());
        else
        {
            var history = new JsonObject();
            var result = new JsonArray();
            ProjectPane(workspace, "ensemble", blocks, history, result, conversation, messagesOnly: true);
            item["blocks"] = result;
            item["history"] = history;
        }
        return item;
    }

    public void ProjectPane(Workspace workspace, string pane, JsonArray blocks, JsonObject history, JsonArray result, string conversation = "",
        bool preserveRunning = false, bool messagesOnly = false)
    {
        var source = transcripts.Project(workspace, pane, conversation, blocks, messagesOnly);
        var (page, older) = ReadTranscript(source, blocks.Count, preserveRunning);
        foreach (var block in page) result.AddNode(block);
        history[pane] = older;
        if (history["_subagents"] is not JsonObject summaries) history["_subagents"] = summaries = new();
        summaries[pane] = IndexSubagents(source);
        if (history["_ruler"] is not JsonObject rulers) history["_ruler"] = rulers = new();
        rulers[pane] = TranscriptRulerPrefix(source, older);
    }

    private static bool InTranscript(TranscriptSource source, JsonObject block) =>
        (!source.MessagesOnly || EnsembleConversation.IsMessage(block)) &&
        (source.PluginRun.Length == 0 || PluginRunId(block) == source.PluginRun) &&
        (source.Pane is not ("chat" or "env") || TranscriptPane(block) == source.Pane);

    internal static bool IsBrowserTrace(JsonObject block) =>
        block.GetString("agent") is "fetch" or "BrowserAgent" or "FetchAgent" ||
        block.GetString("agent") is "env" or "EnvAgent" or "preset" or "PresetAgent" or "plugin" or "PluginAgent" &&
        block.GetString("speaker") is "BrowserAgent" or "FetchAgent";

    private static JsonArray IndexSubagents(TranscriptSource source)
    {
        if (source.SubagentsIndexed > source.Blocks.Count)
        {
            source.SubagentsIndexed = 0;
            source.Subagents.Clear();
        }
        for (; source.SubagentsIndexed < source.Blocks.Count; source.SubagentsIndexed++)
        {
            if (source.Blocks[source.SubagentsIndexed] is not JsonObject block || !InTranscript(source, block)) continue;
            if (PluginRunId(block) is { Length: > 0 } run)
                source.Subagents.Add("plugin:" + block.GetString("plugin_agent", run));
            else if (IsBrowserTrace(block))
                source.Subagents.Add(block.GetString("parent_agent") is "search" or "SearchAgent" ? "search/browser" : "browser");
            else if (block.GetString("agent") is "search" or "SearchAgent") source.Subagents.Add("search");
        }
        return new JsonArray(source.Subagents.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
    }

    private (JsonObject[] Blocks, string? Before) ReadTranscript(TranscriptSource source, int end, bool preserveRunning = false,
        string? locale = null, int start = 0, bool bounded = true)
    {
        var page = new List<JsonObject>(TranscriptPageSize);
        string? older = null;
        for (var index = end - 1; index >= start; index--)
        {
            if (source.Blocks[index] is not JsonObject block || !InTranscript(source, block))
                continue;
            if (bounded && page.Count == TranscriptPageSize)
            {
                older = source.Generation + ":" + (index + 1).ToString(CultureInfo.InvariantCulture);
                break;
            }
            var loaded = renderBlock(block, source.Conversation,
                source.Generation + "-" + index.ToString(CultureInfo.InvariantCulture), source.Workspace, locale);
            if (source.Pane == "ensemble") source.Workspace.Pacing.AnimateMessage(loaded);
            if (preserveRunning) loaded["running"] = block.GetBoolean("running");
            page.Add(loaded);
        }
        page.Reverse();
        return ([.. page], older);
    }

    public void ReadPage(JsonObject command, JsonObject reply, object presetGate)
    {
        var preset = WorkspaceIds.Require(command.GetString("preset"));
        var room = command.GetString("room");
        var conversation = command.GetString("conversation");
        var agent = command.GetString("agent");
        var pane = agent == "chat" && conversation.Length != 0 ? "ensemble" : agent;
        if (agent is not ("chat" or "env" or "preset") || (agent != "chat" && conversation.Length != 0) ||
            (agent == "preset" ? room.Length != 0 : !WorkspaceIds.IsValid(room)))
            throw new ArgumentException("Choose a transcript to read.");

        var before = command.GetString("before");
        var source = transcripts.Find(pane);
        if (source is null || source.Workspace.PresetId != preset || source.Conversation != conversation ||
            (pane != "preset" && source.Workspace.ChatId != room) ||
            !before.StartsWith(source.Generation + ":", StringComparison.Ordinal) ||
            !int.TryParse(before.AsSpan(source.Generation.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var end))
            throw new InvalidOperationException("The displayed transcript has changed.");

        lock (source.Workspace.RoomGate)
        lock (presetGate)
        {
            bool Current() => transcripts.IsCurrent(source, currentWorkspace) &&
                (pane != "ensemble" || conversation == selectedConversation());
            if (!Current() || end < 1 || end > source.Blocks.Count)
                throw new InvalidOperationException("The displayed transcript has changed.");
            var (page, older) = ReadTranscript(source, end, locale: command.GetString("locale"));
            if (!Current()) throw new InvalidOperationException("The displayed transcript has changed.");
            reply["blocks"] = new JsonArray(page);
            reply["before"] = older;
        }
    }

    public void ReadPresetActivity(Workspace workspace, JsonArray blocks, string run, JsonObject command, JsonObject reply)
    {
        var preset = workspace.PresetId;
        if (run.Length == 0)
        {
            var items = blocks.OfType<JsonObject>().GroupBy(PluginRunId)
                .Where(group => group.Key.Length != 0)
                .Select(group =>
                {
                    var status = group.FirstOrDefault(block => block.GetString("plugin_status").Length > 0);
                    var worker = group.First();
                    return new JsonObject
                    {
                        ["id"] = group.Key, ["worker"] = worker.GetString("plugin_agent", group.Key),
                        ["name"] = worker.GetString("plugin_agent_name"), ["status"] = status.GetString("plugin_status")
                    };
                });
            reply["items"] = new JsonArray(items.ToArray());
        }
        else
        {
            var runBlocks = blocks.OfType<JsonObject>().Where(block => PluginRunId(block) == run).ToArray();
            if (runBlocks.Length == 0)
                throw new InvalidOperationException("The plugin subagent run is unavailable.");
            var generation = "preset-run-" + preset + "-" + run;
            var before = command.GetString("before");
            var after = command.GetString("after");
            var end = blocks.Count;
            var start = 0;
            int Cursor(string value) =>
                value.StartsWith(generation + ":", StringComparison.Ordinal) &&
                int.TryParse(value.AsSpan(generation.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
                index > 0 && index <= blocks.Count
                    ? index : throw new ArgumentException("The displayed run has changed.");
            if (before.Length > 0 && after.Length > 0)
                throw new ArgumentException("Choose one end of the displayed run.");
            if (before.Length > 0) end = Cursor(before);
            if (after.Length > 0 && after != "0") start = Cursor(after);
            var status = runBlocks.FirstOrDefault(block => block.GetString("plugin_status").Length > 0);
            var source = new TranscriptSource(workspace, "preset", "", blocks, generation, MessagesOnly: false, PluginRun: run);
            var (page, older) = ReadTranscript(source, end, preserveRunning: status.GetString("plugin_status") == "running",
                locale: command.GetString("locale"), start: start, bounded: after.Length == 0);
            reply["blocks"] = new JsonArray(page);
            reply["before"] = after.Length > 0 && start > 0 ? after : older;
            if (before.Length == 0 && after.Length == 0) reply["ruler"] = TranscriptRulerPrefix(source, older);
            reply["has_browser"] = runBlocks.Any(IsBrowserTrace);
        }
    }

    public void ReadArchive(Workspace workspace, EnsembleConversation hub, JsonObject command, JsonObject reply)
    {
        var room = workspace.ChatId;
        var conversation = command.GetString("conversation");
        if (conversation.Length == 0)
            reply["items"] = hub.ListArchived();
        else
        {
            conversation = WorkspaceIds.Require(conversation);
            var blocks = hub.ArchivedBlocks(conversation);
            var generation = "archive-" + room + "-" + conversation;
            var before = command.GetString("before");
            var end = blocks.Count;
            if (before.Length > 0 && (!before.StartsWith(generation + ":", StringComparison.Ordinal) ||
                !int.TryParse(before.AsSpan(generation.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out end) ||
                end < 1 || end > blocks.Count))
                throw new ArgumentException("The archived transcript has changed.");
            var source = new TranscriptSource(workspace, "ensemble", conversation, blocks, generation, MessagesOnly: true);
            var (page, older) = ReadTranscript(source, end, locale: command.GetString("locale"));
            reply["blocks"] = new JsonArray(page);
            reply["before"] = older;
            if (before.Length == 0) reply["ruler"] = TranscriptRulerPrefix(source, older);
        }
    }

    internal static string PluginRunId(JsonObject block) => block.GetString("plugin_run", block.GetString("plugin_agent"));

    private static JsonArray TranscriptRulerPrefix(TranscriptSource source, string? before)
    {
        var rows = new JsonArray();
        if (before is null) return rows;
        var end = int.Parse(before.AsSpan(source.Generation.Length + 1), CultureInfo.InvariantCulture);
        for (var index = 0; index < end; index++)
        {
            if (source.Blocks[index] is not JsonObject block || !InTranscript(source, block)) continue;
            var kind = block.GetString("kind", block.GetString("role"));
            var user = kind is "user" or "system";
            var content = block.GetString("content");
            var attachment = user ? block.GetArray("attachments").FirstOrDefault() : null;
            var card = block.GetString("open_ui").Length != 0;
            if (kind != "reply_end" && (user
                ? content.Length == 0 && attachment is null
                : block.GetString("tool").Length != 0 || block.GetBoolean("compaction") ||
                    block.GetString("plugin_status").Length != 0 || string.IsNullOrWhiteSpace(content) && !card))
                continue;
            var id = block.GetString("id");
            var row = new JsonObject
            {
                ["id"] = string.IsNullOrWhiteSpace(id) ? source.Generation + "-" + index.ToString(CultureInfo.InvariantCulture) : id
            };
            foreach (var key in new[] { "agent", "parent_agent", "plugin_run", "plugin_agent", "speaker" })
                CopyText(row, key, block.GetString(key));
            CopyText(row, "kind", kind);
            if (kind == "reply_end")
            {
                CopyText(row, "reply", RulerExcerpt(block.GetString("reply")));
                CopyText(row, "first_block", block.GetString("first_block"));
            }
            else
            {
                CopyText(row, "content", RulerExcerpt(content));
                if (user && block.GetBoolean("interjection")) row["interjection"] = true;
                if (user && block.GetString("version").Length != 0) row["version"] = true;
                if (attachment is not null)
                {
                    var excerpt = new JsonObject();
                    CopyText(excerpt, "kind", attachment.GetString("kind"));
                    CopyText(excerpt, "name", RulerExcerpt(attachment.GetString("name")));
                    CopyText(excerpt, "text", RulerExcerpt(attachment.GetString("text")));
                    row["attachments"] = new JsonArray(excerpt);
                }
                if (card)
                {
                    row["open_ui"] = true;
                    CopyText(row, "open_ui_title", RulerExcerpt(block.GetString("open_ui_title")));
                }
            }
            rows.AddNode(row);
        }
        return rows;
    }

    private static string RulerExcerpt(string text)
    {
        text = text.Trim();
        if (text.Length <= 320) return text;
        return text[..(char.IsHighSurrogate(text[319]) ? 319 : 320)];
    }

    private static void CopyText(JsonObject target, string key, string value)
    {
        if (value.Length != 0) target[key] = value;
    }
}
