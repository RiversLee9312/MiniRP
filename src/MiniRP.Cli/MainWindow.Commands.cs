using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

internal sealed partial class MainWindow
{
    private void Submit(string role, string text)
    {
        var input = TerminalInput.Parse(text);
        if (roomLoading.Active && !input.WhileLoading) return;
        try
        {
            if (input.Command == TerminalCommand.Message)
            {
                Send(role, input.Argument);
                return;
            }
            if (TryHandleWindowCommand(input, role) || TryHandleConversationCommand(input, role) ||
                TryHandleLibraryCommand(input, role) || pluginInstall.TryHandle(input)) return;
            main.Notice(language.Text("terminal_unknown_command"));
        }
        catch (DesktopCommandException error) { main.Notice(language.Error(error.Error)); }
    }

    private bool TryHandleWindowCommand(TerminalInput input, string role)
    {
        switch (input.Command)
        {
            case TerminalCommand.Quit:
                App?.RequestStop();
                return true;
            case TerminalCommand.Web:
                if (room.IsGenerating) main.Notice(language.Text("terminal_stop_before_web"));
                else
                {
                    OpenWeb = true;
                    App?.RequestStop();
                }
                return true;
            case TerminalCommand.Close when role != "chat":
                CloseSidebar(role);
                return true;
            case TerminalCommand.World:
                OpenSidebar("env");
                return true;
            case TerminalCommand.PresetAgent:
                OpenSidebar("preset");
                return true;
            case TerminalCommand.Thoughts:
                SetCot(input.Argument.Length > 0 ? input.Argument is "on" or "true" : !cot);
                return true;
            case TerminalCommand.Configure:
                settingsDialog.Show(App);
                return true;
            case TerminalCommand.Language:
                settingsDialog.ShowLanguage(App);
                return true;
            case TerminalCommand.Models:
                SendCommand(new() { ["op"] = "models", ["provider"] = settings.Configure()["provider"]!.DeepClone() });
                return true;
            default:
                return false;
        }
    }

    private bool TryHandleConversationCommand(TerminalInput input, string role)
    {
        switch (input.Command)
        {
            case TerminalCommand.Attach:
                AttachToAgent(role, input.Argument);
                return true;
            case TerminalCommand.Copilot:
                if (room.CopilotEnabled && room.Ensemble) ShowCopilot();
                return true;
            case TerminalCommand.Answer when role == "chat" && room.Question is { } question:
                if (input.TryAnswer(question.GetArray("options").Count, out var option, out var attach))
                {
                    if (attach) AttachToAgent(role, "", option: option);
                    else SendQuestionAnswer("", option);
                }
                return true;
            case TerminalCommand.RoomChats:
                PickEnsembleChat();
                return true;
            case TerminalCommand.Canon:
                OpenSidebar("env");
                if (input.Argument.Length > 0) Send("env", input.Argument);
                return true;
            case TerminalCommand.Stop:
                SendCommand(new() { ["op"] = "cancel" });
                return true;
            case TerminalCommand.Join or TerminalCommand.Leave:
                if (room.CanChangePresence)
                    SendCommand(new() { ["op"] = "set_ensemble_presence", ["preset"] = room.Preset, ["chat"] = room.Chat,
                        ["conversation"] = room.Scene, ["join"] = input.Command == TerminalCommand.Join, ["note"] = input.Argument });
                else main.Notice(language.Text("terminal_group_chat_required"));
                return true;
            case TerminalCommand.System when input.Argument.Length > 0:
                var systemInput = TerminalInput.Parse(input.Argument);
                if (systemInput.Command == TerminalCommand.Attach)
                    AttachToAgent(role, systemInput.Argument.TrimStart(), system: true);
                else Send(role, input.Argument, system: true);
                return true;
            case TerminalCommand.Memory:
                SendCommand(new() { ["op"] = "memory", ["agent"] = role,
                    ["tool"] = input.Argument.Length > 0 ? "db_search" : "db_list",
                    ["arguments"] = new JsonObject { ["query"] = input.Argument } });
                return true;
            default:
                return false;
        }
    }

    private bool TryHandleLibraryCommand(TerminalInput input, string role)
    {
        switch (input.Command)
        {
            case TerminalCommand.CreatePreset:
                SendCommand(new() { ["op"] = "create_preset", ["open"] = true,
                    ["name"] = input.Argument.Length > 0 ? input.Argument : language.Text("preset") });
                return true;
            case TerminalCommand.Presets:
                SendCommand(new() { ["op"] = "list_presets" });
                return true;
            case TerminalCommand.Chats:
                SendCommand(new() { ["op"] = "list_chats", ["preset"] = room.Preset });
                return true;
            case TerminalCommand.New:
                SendCommand(new() { ["op"] = "select_chat", ["preset"] = room.Preset });
                return true;
            case TerminalCommand.Save:
                if (input.Argument.Length > 0) SendCommand(new() { ["op"] = "rename", ["name"] = input.Argument });
                SendCommand(new() { ["op"] = "save" });
                return true;
            default:
                return TryTransferArchive(input, role);
        }
    }

    private bool TryTransferArchive(TerminalInput input, string role)
    {
        switch (input.Command)
        {
            case TerminalCommand.ExportRoom: TransferArchive("export", "room", input.Argument); return true;
            case TerminalCommand.ExportPreset: TransferArchive("export", "preset", input.Argument); return true;
            case TerminalCommand.ExportSave: TransferArchive("export", "save", input.Argument); return true;
            case TerminalCommand.ExportTranscript: TransferArchive("export", "transcript", input.Argument, agent: role); return true;
            case TerminalCommand.ImportPreset: TransferArchive("import", "preset", input.Argument); return true;
            case TerminalCommand.ImportSave: TransferArchive("import", "save", input.Argument); return true;
            case TerminalCommand.PluginExport:
                var archive = input.Argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (archive.Length == 2) TransferArchive("export", "plugin", archive[1], archive[0]);
                else main.Notice("/plugin-export <id> <path>");
                return true;
            default:
                return false;
        }
    }
}
