using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private async Task SearchChats(JsonObject command)
    {
        var reply = new JsonObject { ["kind"] = "chat_search", ["request"] = command.GetString("request") };
        try
        {
            var preset = WorkspaceIds.Require(command.GetString("preset"));
            var query = command.GetString("query").Trim();
            if (query.Length is 0 or > 256) throw new ArgumentException("Enter between 1 and 256 characters.");
            var workspace = Workspace;
            var matches = workspace.ChatEntries(preset, query, lifetime.Token).OfType<JsonObject>().ToArray();
            reply["items"] = (await catalog).SidebarMatches(preset, matches, preset == workspace.PresetId ? workspace.ChatId : "");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
        catch (Exception error) { reply["error"] = error.Message; }
        Emit(reply);
    }

    private async Task LibraryPage(JsonObject command)
    {
        var reply = new JsonObject { ["kind"] = "library_page", ["request"] = command.GetString("request") };
        try
        {
            var index = await catalog;
            var preset = command.GetString("preset");
            var selected = preset.Length == 0 ? Workspace.PresetId : preset == Workspace.PresetId ? Workspace.ChatId : "";
            var page = index.SidebarPage(preset, Math.Max(0, command.GetInt32("offset")), Math.Clamp(command.GetInt32("limit"), 1, 100), selected);
            if (preset.Length == 0)
            {
                foreach (var item in page.OfType<JsonObject>())
                    item["ensemble"] = IsEnsemblePreset(item.GetString("id"));
            }
            reply["items"] = page;
        }
        catch (Exception error)
        {
            reply["error"] = error.Message;
        }
        Emit(reply);
    }

    private async Task Index(Workspace workspace)
    {
        var index = await catalog;
        index.Preset(workspace.PresetId, workspace.Config.GetString("name", workspace.PresetId));
        string title, updated;
        JsonObject? avatar;
        lock (workspace.RoomGate)
        {
            title = workspace.RoomInfo.GetString("name");
            avatar = ChatAvatars.Entry(workspace.RoomInfo);
            updated = workspace.RoomInfo.GetString("updated_at");
        }
        index.Chat(workspace.PresetId, workspace.ChatId, title, updated, avatar);
        Emit(new() { ["kind"] = "library_changed", ["preset"] = workspace.PresetId });
    }

    private async Task DiscoverModels(Provider requestedProvider, string request)
    {
        Emit(new() { ["kind"] = "models_loading", ["provider"] = requestedProvider.Id, ["request"] = request, ["value"] = true });
        try
        {
            var models = await Model.Models(requestedProvider, lifetime.Token);
            Emit(new() { ["kind"] = "models", ["provider"] = requestedProvider.Id, ["request"] = request, ["items"] = models });
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            Emit(new() { ["kind"] = "models_error", ["provider"] = requestedProvider.Id, ["request"] = request, ["message"] = error.Message });
            if (request.Length == 0)
            {
                Emit(new() { ["kind"] = "error", ["message"] = error.Message });
            }
        }
        finally
        {
            Emit(new() { ["kind"] = "models_loading", ["provider"] = requestedProvider.Id, ["request"] = request, ["value"] = false });
        }
    }

    private async Task DiscoverModelEffortLevels(Provider provider, string request)
    {
        var reply = new JsonObject { ["kind"] = "model_effort_levels", ["request"] = request };
        try
        {
            reply["effort_levels"] = await Model.EffortLevels(provider, lifetime.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) { reply["error"] = error.Message; }
        Emit(reply);
    }

    private void QueueTitleRequest()
    {
        var owner = Workspace;
        string reference;
        lock (owner.RoomGate)
        {
            reference = ConversationTitle.Transcript(owner.Chat.GetArray("messages"));
            if (ensemble is { } room)
                reference = "Active scenes: " + JsonValues.Serialize(room.List());
        }
        if (reference.Length == 0) return;
        var selected = Volatile.Read(ref routing);
        var provider = selected.Optional("title") ?? selected.For("env");
        if (provider is not { Url.Length: > 0, Model.Length: > 0 })
            throw new InterfaceError("core_error_title_model", "Configure a model to generate a title.");
        (roomAgentMail ?? throw new InvalidOperationException("Open a chat first.")).StartTitle(this, provider, reference);
    }

    private async Task GenerateChatTitle(Workspace owner, Provider provider, string reference, CancellationToken token)
    {
        using var session = agentSessions.Open(AgentTemplate.BuiltIn("env"), ":memory:", () => provider,
            () => PluginEnvironment("env"), _ => { }, conversationWorkspace: owner, followAssignment: false, isolatedTask: true);
        var agent = new EnvAgent(owner, session, updateTitle: (title, replaceManual, ct) =>
            UpdateRoomTitle(owner, title, "generated", replaceManual, ct));
        await agent.GenerateTitle(reference, new AgentLibrary(plugins, "env").Skill(allowEmbedding: false), token);
    }

    private async Task<JsonNode?> UpdateRoomTitle(Workspace owner, string value, string source, bool replaceManual, CancellationToken token)
    {
        var title = source == "manual" ? value.Trim() : ConversationTitle.Normalize(value);
        if (source != "manual" && title.Length == 0) throw new ArgumentException("The title is empty.");
        lock (owner.RoomGate)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(owner, Workspace)) throw new InvalidOperationException("The room has changed.");
            var existing = owner.RoomInfo.GetString("name");
            var previousSource = owner.RoomInfo.GetString("title_source");
            if (!replaceManual && existing.Length > 0 && previousSource is not ("generated" or "default"))
                return new JsonObject { ["updated"] = false, ["title"] = existing, ["reason"] = "manual_title" };
            if (existing == title && source == previousSource)
                return new JsonObject { ["updated"] = false, ["title"] = title };
            owner.Chat["name"] = title;
            owner.Chat["title_source"] = source;
            owner.Save();
            Emit(new() { ["kind"] = "title", ["id"] = owner.ChatId, ["preset"] = owner.PresetId,
                ["ensemble"] = owner.Mode == "ensemble", ["name"] = title });
        }
        await Index(owner);
        return new JsonObject { ["updated"] = true, ["title"] = title };
    }
}
