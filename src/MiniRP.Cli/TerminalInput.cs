using System.Globalization;
using System.Text;

namespace MiniRP.Cli;

internal enum TerminalCommand
{
    Message, Unknown, Attach, Web, World, PresetAgent, CreatePreset, Chats, RoomChats, Copilot, Answer, Join, Leave,
    ExportTranscript, Configure, Language, Thoughts, Stop, Quit, Close, Models, Canon, System, Memory, Presets, New, Save,
    ExportRoom, ExportPreset, ExportSave, ImportPreset, ImportSave, PluginExport, PluginInstall, Plugins, PluginRun, PluginRemove
}

internal readonly record struct TerminalInput(TerminalCommand Command, string Argument)
{
    private static readonly (string Name, TerminalCommand Command, bool Footer)[] Commands =
    [
        ("/attach", TerminalCommand.Attach, true), ("/web", TerminalCommand.Web, true),
        ("/env", TerminalCommand.World, true), ("/preset-agent", TerminalCommand.PresetAgent, true),
        ("/create-preset", TerminalCommand.CreatePreset, true), ("/chats", TerminalCommand.Chats, true),
        ("/room-chats", TerminalCommand.RoomChats, true), ("/copilot", TerminalCommand.Copilot, true),
        ("/answer", TerminalCommand.Answer, true), ("/join", TerminalCommand.Join, true), ("/leave", TerminalCommand.Leave, true),
        ("/export-transcript", TerminalCommand.ExportTranscript, true), ("/config", TerminalCommand.Configure, true),
        ("/language", TerminalCommand.Language, true), ("/cot", TerminalCommand.Thoughts, true),
        ("/stop", TerminalCommand.Stop, true), ("/quit", TerminalCommand.Quit, true),
        ("/close", TerminalCommand.Close, false), ("/models", TerminalCommand.Models, false),
        ("/canon", TerminalCommand.Canon, false), ("/system", TerminalCommand.System, false),
        ("/memory", TerminalCommand.Memory, false), ("/presets", TerminalCommand.Presets, false),
        ("/new", TerminalCommand.New, false), ("/save", TerminalCommand.Save, false), ("/export-room", TerminalCommand.ExportRoom, false),
        ("/export-preset", TerminalCommand.ExportPreset, false), ("/export-save", TerminalCommand.ExportSave, false),
        ("/import-preset", TerminalCommand.ImportPreset, false), ("/import-save", TerminalCommand.ImportSave, false),
        ("/plugin-export", TerminalCommand.PluginExport, false), ("/plugin-install", TerminalCommand.PluginInstall, false),
        ("/plugins", TerminalCommand.Plugins, false), ("/plugin-run", TerminalCommand.PluginRun, false),
        ("/plugin-remove", TerminalCommand.PluginRemove, false)
    ];

    private static readonly Dictionary<string, TerminalCommand> ByName =
        Commands.ToDictionary(entry => entry.Name, entry => entry.Command, StringComparer.Ordinal);
    public static string Footer { get; } = string.Join("  ", Commands.Where(entry => entry.Footer).Select(entry => entry.Name));
    public bool WhileLoading => Command is TerminalCommand.Stop or TerminalCommand.Quit;

    public static TerminalInput Parse(string text)
    {
        if (!text.StartsWith('/')) return new(TerminalCommand.Message, text);
        var parts = text.Split(' ', 2);
        return new(ByName.GetValueOrDefault(parts[0], TerminalCommand.Unknown), parts.Length > 1 ? parts[1] : "");
    }

    public bool TryAnswer(int optionCount, out int index, out bool attach)
    {
        var parts = Argument.Split(' ', 2, StringSplitOptions.TrimEntries);
        index = -1;
        attach = parts.Length > 1 && parts[1] == "/attach";
        if (parts.Length > 1 && !attach || !TryOption(parts[0], out var option) || option <= 0 || option > optionCount)
            return false;
        index = option - 1;
        return true;
    }

    private static bool TryOption(string text, out int option)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out option)) return true;
        option = 0;
        foreach (var digit in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(digit) != UnicodeCategory.DecimalDigitNumber) return false;
            var value = (int)Rune.GetNumericValue(digit);
            if (option > (int.MaxValue - value) / 10) return false;
            option = option * 10 + value;
        }
        return option != 0;
    }
}
