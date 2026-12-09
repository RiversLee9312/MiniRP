using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.App;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

// A confirmation always names the same archive that produced the inspection result.
internal sealed class TerminalPluginInstall(Action<JsonObject> send, TerminalLanguage language)
{
    private sealed record Inspection(string Request, string Path);
    private Inspection? pending;

    public bool TryHandle(TerminalInput input)
    {
        switch (input.Command)
        {
            case TerminalCommand.PluginInstall when input.Argument.Length > 0:
                Inspect(input.Argument);
                return true;
            case TerminalCommand.Plugins:
                send(new() { ["op"] = "plugins_list" });
                return true;
            case TerminalCommand.PluginRun when input.Argument.Length > 0:
                send(new() { ["op"] = "plugin_command", ["id"] = input.Argument });
                return true;
            case TerminalCommand.PluginRemove when input.Argument.Length > 0:
                send(new() { ["op"] = "plugin_uninstall", ["id"] = input.Argument });
                return true;
            default:
                return false;
        }
    }

    private void Inspect(string argument)
    {
        var inspection = new Inspection("inspect-plugin:" + JsonValues.NewId(), Path.GetFullPath(argument.Trim('"')));
        pending = inspection;
        send(new() { ["op"] = "plugin_inspect", ["path"] = inspection.Path, ["request"] = inspection.Request });
    }

    public void Confirm(JsonObject item, IApplication? app)
    {
        if (pending is not { } inspection || inspection.Request != item.GetString("request")) return;
        pending = null;
        if (app is null) return;

        var plugin = item.GetObject("item");
        var description = string.Join(", ", plugin.GetArray("permissions").Concat(plugin.GetArray("network"))
            .Select(value => JsonValues.GetText(value)));
        if (MessageBox.Query(app, language.LabelValue(language.Text("install_plugin"), plugin.GetString("name")),
                description, language.Text("install_plugin"), language.Text("cancel")) == 0)
            send(new() { ["op"] = "plugin_install", ["path"] = inspection.Path });
    }

    public void Reject(string request)
    {
        if (pending?.Request == request) pending = null;
    }
}
