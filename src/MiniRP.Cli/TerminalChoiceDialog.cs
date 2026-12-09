using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

internal static class TerminalChoiceDialog
{
    public static void Show(IApplication app, TerminalLanguage language, string title, JsonArray items, Action<string> choose, bool allowNew = false,
        string? cancelLabel = null, string? selectLabel = null, string? selectedId = null)
    {
        using var dialog = new Dialog { Title = title, Width = Dim.Percent(65), Height = Dim.Percent(60),
            ButtonAlignment = language.ButtonAlignment };
        var list = new ListView { Width = Dim.Fill(), Height = Dim.Fill(2) };
        var names = new ObservableCollection<string>(items.Select(item => string.IsNullOrWhiteSpace(item.GetString("name")) ? language.Text("new_chat") : item.GetString("name")));
        if (allowNew)
        {
            names.Insert(0, language.Text("new_chat"));
        }

        list.SetSource(names);
        var initial = 0;
        if (selectedId is not null)
        {
            for (var index = 0; index < items.Count; index++)
                if (items[index].GetString("id") == selectedId)
                {
                    initial = index + (allowNew ? 1 : 0);
                    break;
                }
        }
        list.SelectedItem = names.Count > 0 ? initial : null;
        var cancel = new Button { Text = cancelLabel ?? language.Text("cancel") };
        cancel.Accepted += (_, _) => app.RequestStop();
        var confirm = new Button { Text = selectLabel ?? language.Text("terminal_open") };
        var chosen = false;
        void SelectItem()
        {
            if (chosen)
            {
                return;
            }
            var selected = list.SelectedItem;
            if (selected is null || selected < 0 || selected >= names.Count)
            {
                return;
            }

            var index = selected.Value - (allowNew ? 1 : 0);
            var id = index < 0 ? "" : items[index].GetString("id");
            chosen = true;
            app.RequestStop();
            choose(id);
        }
        confirm.Accepted += (_, _) => SelectItem();
        list.Accepted += (_, _) => SelectItem();
        dialog.Add(list);
        dialog.AddButton(cancel);
        dialog.AddButton(confirm);
        app.Run(dialog);
    }
}
