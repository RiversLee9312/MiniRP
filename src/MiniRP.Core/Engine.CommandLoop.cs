using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private bool WebScopeChanged(JsonObject command)
    {
        if (command.GetString("_web_client").Length == 0 || command.GetString("preset").Length == 0) return false;
        return command.GetString("preset") != Workspace.PresetId ||
            (command.GetString("agent") != "preset" || command.GetString("chat").Length > 0) &&
            command.ContainsKey("chat") && command.GetString("chat") != Workspace.ChatId;
    }

    private async Task ActivateWebScope(JsonObject command, CancellationToken ct)
    {
        var preset = command.GetString("preset");
        var target = command.GetString("chat");
        if (WebScopeChanged(command))
        {
            if (target.Length > 0) await SelectConversation(preset, target, ct);
            else await OpenPresetHome(preset, command);
        }
        if (command.GetString("conversation") is { Length: > 0 } scene && scene != activeEnsembleChat && ensemble is not null &&
            command.GetString("op") is not ("select_ensemble_chat" or "open_ensemble_dm" or "rename_ensemble_chat" or "branch"))
            SelectEnsembleChat(command);
    }

    private async Task ProcessCommand(JsonObject input, WorkspaceCommandQueue.Operation operation)
    {
        var command = new EngineCommand(input);
        var showsBusy = command.ShowsBusy(ensemble is not null);
        turnRouting = Volatile.Read(ref routing);
        operationEnsembleChat = input.GetString("conversation");
        operationLocale.Value = command.Locale ?? webPresentation.LocaleFor(command.WebClient);
        operationWebClient.Value = command.WebClient;
        commands.BeginExecution(operation);
        workspaceOperation.Value = operation;
        var outcome = "completed";
        if (showsBusy) Emit(new() { ["kind"] = "busy", ["value"] = true });

        try
        {
            plugins.BeginMutation(input, operation);
            await RunQueuedCommand(command, operation.Token);
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
            FinishPendingTrace("Cancelled.", command.Agent);
            Emit(new() { ["kind"] = "cancelled", ["request"] = command.Request });
        }
        catch (Exception error)
        {
            outcome = "failed";
            FinishPendingTrace(error.Message, command.Agent);
            Emit(command.Failure(error));
        }
        finally
        {
            commands.FinishExecution();
            workspaceOperation.Value = null;
            operationEnsembleChat = "";
            operationLocale.Value = null;
            operationWebClient.Value = null;
            await PersistCommand(command, operation.TranscriptSaved);
            try { plugins.CompleteMutation(input, outcome); }
            catch (Exception error) { Emit(command.Failure(error)); }
            if (showsBusy) Emit(new() { ["kind"] = "busy", ["value"] = false });
        }
    }

    private async Task MaintainStorage(CancellationToken token)
    {
        try { await ConversationStorage.MaintainAsync(Workspace.Root, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) { Emit(new() { ["kind"] = "error", ["message"] = error.Message }); }
    }

    private async Task RunQueuedCommand(EngineCommand command, CancellationToken token)
    {
        if (command.ClaimsWebClient)
        {
            Volatile.Write(ref activeWebClient, command.WebClient!);
            if (command.ActivatesWebScope) await ActivateWebScope(command.Input, token);
        }
        if (command.Input.GetBoolean("_web_dispatch")) Dispatch(command.Input);
        else if (command.Name == "_web_client_closed") webPresentation.Disconnect(command.Input.GetString("client"));
        else await Execute(command, token);
    }

    private async Task PersistCommand(EngineCommand command, bool transcriptSaved)
    {
        try
        {
            if (!transcriptSaved && command.SavesPresetTrace) SavePresetTrace();
            if (command.ModifiesChat && Workspace.ChatId.Length > 0)
            {
                if (!transcriptSaved) Workspace.Save();
                await Index(Workspace);
            }
        }
        catch (Exception error)
        {
            Emit(new() { ["kind"] = "error", ["message"] = error.Message });
        }
    }
}
