using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class HostAssetRequests(PluginRuntime plugins, DisplayAssetRegistry displayAssets,
    Func<Workspace> currentWorkspace, Func<string, JsonObject> environment, Action<JsonObject> emit, CancellationToken stopping,
    Func<JsonObject, Task<JsonObject>> openChatAvatar)
{
    public async Task Read(JsonObject command)
    {
        var response = new JsonObject { ["kind"] = "asset_result", ["request"] = command.GetString("request") };
        try
        {
            switch (command.GetString("op"))
            {
                case "chat_avatar_open":
                    response["result"] = await openChatAvatar(command);
                    break;
                case "preset_avatar_open":
                    response["result"] = PresetAvatars.Open(currentWorkspace(), plugins, command.GetString("preset"),
                        command.GetString("participant"), command.GetString("url"));
                    break;
                case "preset_background_open":
                    var workspace = currentWorkspace();
                    var background = workspace.Config.GetObject("appearance").GetString("background_url");
                    if (background.Length == 0 || workspace.PresetId != command.GetString("preset") || background != command.GetString("url"))
                        throw new UnauthorizedAccessException("The requested background is not active for this preset.");
                    response["result"] = plugins.OpenPresetBackground(background, workspace.PresetId, command.GetString("frame"));
                    break;
                case "asset_open":
                    var url = command.GetString("url");
                    var agent = command.GetString("agent", "chat");
                    var attachment = command.GetObject("attachment");
                    if (url.Contains('?'))
                    {
                        var id = attachment.GetString("id");
                        if (id.Length == 0 || !url.EndsWith("?attachment=" + Workspace.Safe(id), StringComparison.Ordinal) ||
                            (url != attachment.GetString("thumbnail_url") &&
                                !(PluginUrls.IsLegacyThumbnail(url.Split('?', 2)[0]) && attachment["thumbnail"] is JsonObject)))
                            throw new UnauthorizedAccessException("This attachment preview is unavailable.");
                    }
                    response["result"] = plugins.OpenHostAsset(url, environment(agent), attachment.Count == 0 ? null : attachment);
                    break;
                case "display_asset_open":
                    response["result"] = displayAssets.Open(currentWorkspace(), command);
                    break;
                case "asset_pull":
                    response["result"] = await plugins.PullHostAsset(command.GetString("handle"), stopping);
                    break;
                case "asset_close":
                    await plugins.CloseHostAsset(command.GetString("handle"));
                    break;
            }
        }
        catch (Exception error) when (!stopping.IsCancellationRequested)
        {
            response["kind"] = "error";
            response["message"] = error.Message;
        }
        if (!stopping.IsCancellationRequested) emit(response);
    }
}
