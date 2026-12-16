using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private JsonObject LoadBlock(JsonObject block) => LoadBlock(block, block.GetString("conversation"));

    private JsonObject LoadBlock(JsonObject block, string conversation, string? fallbackId = null, Workspace? scope = null,
        string? locale = null, string? displayChat = null)
    {
        var cleaned = LoadedBlock(block, fallbackId);
        ProjectRetries(scope ?? Workspace, cleaned, conversation);
        if (cleaned["plugin_card"] is JsonObject reference)
        {
            RefreshCard(cleaned, reference, locale);
            if (WebHistory && locale is null) AddCardLocales(cleaned, reference);
        }
        var preset = scope?.PresetId ?? Workspace.PresetId;
        ProjectToolTrace(block, cleaned, preset, locale);
        if (WebHistory && locale is null && block.GetString("tool").Length > 0)
            AddToolLocales(block, cleaned, preset);
        displayAssets.Index(scope ?? Workspace, cleaned, cleaned.GetString("id"), conversation, displayChat: displayChat);
        if (scope is not null) transcriptProjection.TrackDisplay(block, cleaned.GetString("id"), conversation, scope);
        return cleaned;
    }

    private void RefreshCards(JsonObject? change = null, string? locale = null, string? client = null)
    {
        var workspace = Workspace;
        lock (workspace.RoomGate)
        lock (presetTraceGate)
        {
            if (change is null) RefreshToolTraces(workspace, locale, client);
            if (WebHistory || AndroidHistory)
            {
                foreach (var card in transcriptProjection.Cards(workspace))
                    EmitCardUpdate(card.Block, card.Id, card.Conversation, change, locale, client);
                return;
            }
            var locations = new List<(IList<JsonNode?> Blocks, string Conversation)>() { (workspace.StoredBlocks, "") };
            if (presetConversation is not null) locations.Add((presetConversation.Blocks, ""));
            if (ensemble is { } group)
                foreach (var conversation in group.List())
                    locations.Add((group.Blocks(conversation.GetString("id")), conversation.GetString("id")));
            foreach (var (blocks, conversation) in locations)
                foreach (var block in blocks.OfType<JsonObject>())
                    EmitCardUpdate(block, block.GetString("id"), conversation, change, locale, client);
        }
    }

    private void EmitCardUpdate(JsonObject block, string id, string conversation, JsonObject? change, string? locale, string? client)
    {
        if (block["plugin_card"] is not JsonObject reference || change is not null &&
            (reference.GetString("package") != change.GetString("package") ||
             reference.GetString("signer") != change.GetString("signer")))
            return;
        var display = client is null ? block : (JsonObject)block.DeepClone();
        RefreshCard(display, reference, locale);
        displayAssets.Index(Workspace, display, id, conversation);
        var payload = new JsonObject { ["kind"] = "open_ui_card_update", ["chat"] = Workspace.ChatId,
            ["agent"] = block.GetString("agent"), ["block"] = id, ["open_ui"] = JsonValues.Clone(display["open_ui"]),
            ["open_ui_title"] = JsonValues.Clone(display["open_ui_title"]),
            ["open_ui_state"] = JsonValues.Clone(display["open_ui_state"]),
            ["open_ui_revision"] = JsonValues.Clone(display["open_ui_revision"]) };
        if (conversation.Length > 0) payload["conversation"] = conversation;
        WebPresentation.Address(payload, client, locale);
        if (WebHistory && client is null) AddCardLocales(payload, reference);
        Emit(payload);
    }

    private void AddCardLocales(JsonObject item, JsonObject reference) => webPresentation.AddLocales(item, locale =>
    {
        var card = new JsonObject();
        RefreshCard(card, reference, locale);
        // Program and revision are shared. Only the title and bound state are localized.
        return new() { ["open_ui_title"] = JsonValues.Clone(card["open_ui_title"]), ["open_ui_state"] = JsonValues.Clone(card["open_ui_state"]) };
    });

    private void RefreshCard(JsonObject block, JsonObject reference, string? locale = null)
    {
        try
        {
            foreach (var (key, value) in plugins.ReadCard(reference, AgentLanguage.Normalize(locale) ?? pluginCommands.Locale))
                block[key] = JsonValues.Clone(value);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            block.Remove("open_ui");
            block.Remove("open_ui_state");
        }
    }
}
