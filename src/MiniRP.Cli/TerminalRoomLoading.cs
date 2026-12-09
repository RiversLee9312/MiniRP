using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

internal sealed class TerminalRoomLoading(Label footer, string commands, TerminalLanguage language)
{
    private JsonObject? roomLoading;
    private long roomLoadingStarted;
    private long nextRefresh;
    private volatile bool showRoomLoading;

    public bool Active => showRoomLoading;

    // Only the polling loop advances the refresh clock. The UI thread owns the label and the latest event.
    public bool NeedsRefresh()
    {
        var now = Environment.TickCount64;
        if (!showRoomLoading || now < nextRefresh) return false;
        nextRefresh = now + 500;
        return true;
    }

    public void Update(JsonObject item)
    {
        if (item.GetBoolean("value"))
        {
            if (roomLoading is null) roomLoadingStarted = Environment.TickCount64;
            roomLoading = item;
            showRoomLoading = true;
            Refresh();
        }
        else
        {
            showRoomLoading = false;
            roomLoading = null;
            footer.Text = commands;
        }
    }

    public void Refresh()
    {
        if (roomLoading is not { } loading) return;
        var messages = loading.GetArray("messages");
        var index = messages.Count == 0 ? 0 : (int)((Environment.TickCount64 - roomLoadingStarted) / 3000 % messages.Count);
        var status = loading.GetBoolean("creating") ? language.Text("creating_room") : language.Text("opening_room");
        var text = messages.Count == 0 ? status : language.LabelValue(status, JsonValues.GetText(messages[index]));
        var percent = loading["progress"]?.GetValue<double>() ?? 0;
        var progress = string.Create(language.Culture, $"[{loading.GetInt32("ready")}/{loading.GetInt32("total")} · {percent:P0}] /stop");
        footer.Text = language.RightToLeft ? language.LabelValue(text, progress) : progress + "  " + text;
    }
}
