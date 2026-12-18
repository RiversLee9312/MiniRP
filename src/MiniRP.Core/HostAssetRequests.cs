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
                        command.GetString("participant"), AssetUrlValue.Read(command["url"]));
                    break;
                case "preset_background_open":
                    var workspace = currentWorkspace();
                    var background = PresetLibrary.AssetReference(workspace.Config.GetObject("appearance"), "background_url");
                    if (background.Length == 0 || workspace.PresetId != command.GetString("preset") || background != AssetUrlValue.Read(command["url"]))
                        throw new UnauthorizedAccessException("The requested background is not active for this preset.");
                    response["result"] = plugins.OpenPresetBackground(background, workspace.PresetId, command.GetString("frame"));
                    break;
                case "asset_open":
                    var url = AssetUrlValue.Read(command["url"]);
                    var agent = command.GetString("agent", "chat");
                    var attachment = command.GetObject("attachment");
                    if (attachment.Count != 0)
                    {
                        var id = attachment.GetString("id");
                        var thumbnail = attachment["thumbnail_url"] is { } reference ? AssetUrlValue.Read(reference) : "";
                        if (id.Length == 0 || (url != thumbnail &&
                                !(PluginUrls.IsLegacyThumbnail(url) && attachment["thumbnail"] is JsonObject)))
                            throw new UnauthorizedAccessException("This attachment preview is unavailable.");
                        _ = Workspace.Safe(id);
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
