using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class DisplayAssetRegistry(PluginRuntime plugins)
{
    private sealed record DisplayAssetLinks(string Chat, JsonObject Links);
    private readonly ConcurrentDictionary<(string Preset, string Room, string Chat, string Block), DisplayAssetLinks> displayAssets = new();

    public void Index(Workspace workspace, JsonObject item, string block, string conversation, string? workerPreset = null,
        string? displayChat = null)
    {
        if (block.Length == 0 || (item["asset_links"] is not JsonObject && item["plugin_card"] is not JsonObject)) return;
        var presetPanel = workerPreset is not null || PresetConversation.IsPreset(item);
        var links = (JsonObject)item.GetObject("asset_links").DeepClone();
        if (item["plugin_card"] is JsonObject card)
            foreach (var url in AgentAssets.PublishedUrls(item.GetString("open_ui") + "\n" + item["open_ui_state"]?.ToJsonString())
                         .Distinct(StringComparer.Ordinal).Take(64))
                links[url] ??= new JsonObject { ["plugin"] = card.DeepClone() };
        var key = (workerPreset ?? workspace.PresetId, presetPanel ? "" : workspace.ChatId, presetPanel ? "" : displayChat ?? conversation, block);
        if (links.Count > 0) displayAssets[key] = new(conversation, links);
        else displayAssets.TryRemove(key, out _);
    }

    public JsonObject Open(Workspace workspace, JsonObject command)
    {
        var preset = command.GetString("preset");
        var room = command.GetString("room");
        var chat = command.GetString("conversation");
        var url = AssetUrlValue.Read(command["url"]);
        if (preset != workspace.PresetId || (room.Length > 0 && room != workspace.ChatId) ||
            !displayAssets.TryGetValue((preset, room, chat, command.GetString("block")), out var links) ||
            links.Links[url] is not JsonObject reference)
            throw new UnauthorizedAccessException("This Asset is unavailable in the displayed reply.");

        var content = reference["attachment"] is JsonObject file ? plugins.OpenAttachmentAsset(file) :
            reference["research"] is JsonObject research ? SearchCache.OpenPublished(workspace.Root, preset, room, url, research) ??
                ResearchAssets.OpenPublished(workspace.Root, preset, research) :
            reference.GetBoolean("room_facts") && room.Length > 0 ? new KnowledgeLibrary(workspace).Open(url) :
            reference.GetBoolean("preset_knowledge") ? (room.Length > 0
                ? new KnowledgeLibrary(workspace).Open(url)
                : new PresetKnowledge(workspace.Root, preset).Open(url)) :
            reference["plugin"] is JsonObject plugin ? plugins.OpenAgentAsset(url, plugin.GetString("package"), plugin.GetString("signer"),
                DisplayAssetEnvironment(plugin, preset, room, links.Chat)) :
            throw new InvalidDataException("Invalid published Asset reference.");
        return plugins.OpenDisplayAsset(content, url);
    }

    public void Clear() => displayAssets.Clear();

    private static JsonObject DisplayAssetEnvironment(JsonObject reference, string preset, string room, string chat)
    {
        var environment = (JsonObject)reference.GetObject("environment").DeepClone();
        environment["preset"] = preset;
        environment["room"] = room;
        environment["chat"] = chat.Length == 0 ? room : chat;
        return environment;
    }
}
