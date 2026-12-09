using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.App;
using Terminal.Gui.Editor;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

internal sealed class TerminalSettings(EnvironmentSettings settings, TerminalCoreRequests requests, TerminalLanguage language,
    Action<string> applyLanguage, CancellationToken stopping,
    Func<JsonArray> providerTemplates, Func<bool> thoughtsExpanded, Action<bool> setThoughts, Func<Task> saveSettings,
    Action<string> notice)
{
    private int settingsOpen;

    public void Show(IApplication? app) => Open(app, BrowseRoot);
    public void ShowLanguage(IApplication? app) => Open(app, EditLanguage);

    private async void Open(IApplication? app, Func<IApplication, Task> show)
    {
        if (app is null || Interlocked.Exchange(ref settingsOpen, 1) != 0) return;
        try
        {
            await show(app);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception error) when (!stopping.IsCancellationRequested)
        {
            app.Invoke(() => notice(error is DesktopCommandException native ? language.Error(native.Error) : error.Message));
        }
        finally { Interlocked.Exchange(ref settingsOpen, 0); }
    }

    private async Task BrowseRoot(IApplication app)
    {
        var response = await requests.Query(new() { ["op"] = "plugin_settings" });
        await BrowseSettings(app, language.Text("settings"), response.GetArray("items").OfType<JsonObject>()
            .Where(item => item.GetString("plugin") == "base"), root: true);
    }

    private async Task<bool> BrowseSettings(IApplication app, string title, IEnumerable<JsonObject> entries, bool root = false)
    {
        var supported = entries.Select(TerminalSettingItem.Read).OfType<TerminalSettingItem>().ToArray();
        if (supported.Length == 0)
        {
            await RunSettingsDialog(app, () =>
            {
                notice(language.Text("terminal_no_settings"));
                return true;
            });
            return false;
        }

        while (true)
        {
            var key = await ChooseSettingsItem(app, title, supported.Select(item => item.Source), "key", language.Text(root ? "close" : "back"));
            if (key is null) return false;
            var selected = supported.First(item => item.Key == key);
            var name = TerminalSettingItem.Title(selected.Source, language, "key");
            switch (selected.Opens)
            {
                case TerminalSettingItem.Destination.Page:
                    var response = await requests.Query(new() { ["op"] = "plugin_page", ["id"] = selected.Plugin, ["key"] = key });
                    var page = response.GetObject("item");
                    var children = page.GetArray("items").OfType<JsonObject>().ToArray();
                    if (children.Length > 0 && children.All(IsSettingDocument))
                    {
                        var documents = new List<string>();
                        foreach (var document in children) documents.Add(await ReadSettingDocument(document));
                        await ViewSettingText(app, name, string.Join("\n\n", documents));
                    }
                    else if (await BrowseSettings(app, name, children)) return true;
                    break;
                case TerminalSettingItem.Destination.Language:
                    if (await EditLanguage(app)) return true;
                    break;
                case TerminalSettingItem.Destination.Thoughts:
                    await EditReasoningPreference(app, name);
                    break;
                case TerminalSettingItem.Destination.FetchMode:
                    await EditFetchMode(app, name, selected.Source.GetArray("options").OfType<JsonObject>());
                    break;
                default:
                    await OpenSettingsLink(app, name, selected.Opens);
                    break;
            }
        }
    }

    private async Task OpenSettingsLink(IApplication app, string title, TerminalSettingItem.Destination link)
    {
        if (link == TerminalSettingItem.Destination.Plugins)
        {
            var response = await requests.Query(new() { ["op"] = "plugins_list" });
            var names = response.GetArray("items").OfType<JsonObject>()
                .Select(item => item.GetString("name", item.GetString("id")));
            await ViewSettingText(app, title, string.Join('\n', names));
            return;
        }
        var section = link switch
        {
            TerminalSettingItem.Destination.Providers => ConfigurationSection.Providers,
            TerminalSettingItem.Destination.Models => ConfigurationSection.Models,
            _ => ConfigurationSection.Research
        };
        var saved = await RunSettingsDialog(app, () =>
        {
            var templates = providerTemplates();
            using var dialog = new ConfigurationDialog(title, section, settings, language,
                templates.Count == 0 ? null : apply =>
                    TerminalChoiceDialog.Show(app, language, language.Text("providers"), templates, id =>
                        apply(templates.OfType<JsonObject>().First(item => item.GetString("id") == id))));
            app.Run(dialog);
            return dialog.Saved;
        });
        if (saved) await saveSettings();
    }

    private async Task<bool> EditLanguage(IApplication app)
    {
        var current = TerminalLanguage.Resolve(settings.Desktop().GetObject("preferences").GetString("locale")) ?? "";
        var system = new JsonObject { ["value"] = "", ["title"] = language.Text("system_default") };
        var choices = TerminalLanguage.Available.Select(tag => new JsonObject
        {
            ["value"] = tag, ["title"] = CultureInfo.GetCultureInfo(tag).NativeName
        }).Prepend(system);
        var selected = await ChooseSettingsItem(app, language.Text("language"), choices, "value",
            language.Text("cancel"), language.Text("save"), current);
        if (selected is null || selected == current) return false;
        await Task.Run(() => settings.SavePreferences(new() { ["locale"] = selected }), stopping);
        await RunSettingsDialog(app, () =>
        {
            applyLanguage(selected);
            return true;
        });
        return true;
    }

    private async Task EditReasoningPreference(IApplication app, string title)
    {
        var preference = await ChooseSettingsItem(app, title,
            [new() { ["value"] = "true", ["title"] = language.Text("thinking_on") },
             new() { ["value"] = "false", ["title"] = language.Text("thinking_off") }],
            "value", language.Text("cancel"), language.Text("save"), thoughtsExpanded() ? "true" : "false");
        if (preference is null) return;
        var value = preference == "true";
        var preferences = settings.Desktop().GetObject("preferences");
        preferences["thoughts"] = value;
        settings.SavePreferences(preferences);
        await RunSettingsDialog(app, () =>
        {
            setThoughts(value);
            return true;
        });
    }

    private async Task EditFetchMode(IApplication app, string title, IEnumerable<JsonObject> options)
    {
        var active = settings.Configure().GetObject("settings").GetString("fetch_backend");
        var value = await ChooseSettingsItem(app, title, options, "value", language.Text("cancel"), language.Text("save"), active);
        if (value is null) return;

        settings["MINIRP_FETCH_BACKEND"] = value;
        var desktop = settings.Desktop();
        var research = desktop.GetObject("research");
        if (research.ContainsKey("fetch_backend"))
        {
            research["fetch_backend"] = value;
            settings.SaveDesktop(desktop);
        }
        await saveSettings();
    }

    private static bool IsSettingDocument(JsonObject item) =>
        item.GetString("type") == "markdown" && (item["markdown"] is not null || item.GetString("assetUrl").Length > 0);

    private async Task<string> ReadSettingDocument(JsonObject item)
    {
        if (item["markdown"] is JsonValue inline) return inline.GetValue<string>();
        var info = await requests.OpenAsset(new() { ["op"] = "asset_open", ["url"] = item.GetString("assetUrl") });
        var handle = info.GetString("handle");
        try
        {
            using var bytes = new MemoryStream();
            await requests.CopyAsset(handle, bytes);
            return Encoding.UTF8.GetString(bytes.ToArray());
        }
        finally { requests.CloseAsset(handle); }
    }

    private Task<string?> ChooseSettingsItem(IApplication app, string title, IEnumerable<JsonObject> entries, string idKey,
        string cancel, string? select = null, string? current = null) =>
        RunSettingsDialog(app, () =>
        {
            var items = new JsonArray(entries.Select(item => (JsonNode)new JsonObject
            {
                ["id"] = item.GetString(idKey),
                ["name"] = TerminalSettingItem.Title(item, language, idKey) + (item.GetString(idKey) == current ? " ✓" : "")
            }).ToArray());
            string? selected = null;
            TerminalChoiceDialog.Show(app, language, title, items, value => selected = value,
                cancelLabel: cancel, selectLabel: select, selectedId: current);
            return selected;
        });

    private Task ViewSettingText(IApplication app, string title, string text) =>
        RunSettingsDialog(app, () =>
        {
            using var dialog = new Dialog { Title = title, Width = Dim.Percent(85), Height = Dim.Percent(85),
                ButtonAlignment = language.ButtonAlignment };
            dialog.Add(new Editor { Text = text, ReadOnly = true, WordWrap = true, Width = Dim.Fill(), Height = Dim.Fill(2),
                ViewportSettings = ViewportSettingsFlags.HasScrollBars });
            var close = new Button { Text = language.Text("back") };
            close.Accepted += (_, _) => app.RequestStop();
            dialog.AddButton(close);
            app.Run(dialog);
            return true;
        });

    private Task<T> RunSettingsDialog<T>(IApplication app, Func<T> show)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Invoke(() =>
        {
            if (stopping.IsCancellationRequested) return;
            try { result.TrySetResult(show()); }
            catch (Exception error) { result.TrySetException(error); }
        });
        return result.Task.WaitAsync(stopping);
    }
}
