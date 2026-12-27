using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PluginHostCommands(PluginRuntime plugins, Func<string> currentPreset, Func<string, JsonObject> environment,
    Action<JsonObject?> refreshCards, Action<JsonObject> emit)
{
    private string pluginLocale = "";
    public string Locale => Volatile.Read(ref pluginLocale);

    public string LocaleFor(JsonObject command) => command.GetString("locale", Locale);

    public bool TryHandle(JsonObject command)
    {
        var op = command.GetString("op");
        var request = command.GetString("request");
        switch (op)
        {
            case "_plugin_state_changed":
                refreshCards(command.GetObject("change"));
                return true;
            case "plugins_start":
                plugins.Load();
                plugins.Publish("app.ready", new(), new() { ["locale"] = Locale });
                return true;
            case "plugin_locale":
                Volatile.Write(ref pluginLocale, command.GetString("locale"));
                EmitPluginList(request);
                EmitPluginSettings(request);
                refreshCards(null);
                return true;
            case "plugins_list":
                EmitPluginList(request, LocaleFor(command), Client(command));
                return true;
            case "plugin_inspect":
            case "plugin_install":
                var inspect = op == "plugin_inspect";
                var package = plugins.Install(command.GetString("path"), inspect, environment: environment(""));
                emit(new() { ["kind"] = "plugin", ["request"] = request, ["item"] = plugins.Descriptor(package, LocaleFor(command)) });
                if (!inspect) refreshCards(null);
                return true;
            case "plugin_uninstall":
                plugins.Uninstall(command.GetString("id"));
                EmitPluginList(request, LocaleFor(command));
                EmitPluginSettings();
                refreshCards(null);
                return true;
            case "plugin_command":
                plugins.RequireScope(command.GetString("id"), currentPreset());
                plugins.Publish("plugin.command", command.GetObject("arguments"), environment(""), command.GetString("id"));
                return true;
            case "plugin_scope":
                plugins.SetScope(command.GetString("id"), PluginScope.Parse(command.GetObject("scope")));
                EmitPluginList(request, LocaleFor(command));
                EmitPluginSettings();
                refreshCards(null);
                return true;
            case "plugin_enabled":
                if (command["enabled"] is not JsonValue value || !value.TryGetValue<bool>(out var enabled))
                    throw new ArgumentException("Choose whether to enable this plugin.");
                plugins.SetEnabled(command.GetString("id"), enabled, environment(""));
                EmitPluginList(request, LocaleFor(command));
                EmitPluginSettings();
                refreshCards(null);
                return true;
            case "plugin_permission":
                if (command["allowed"] is not JsonValue access || !access.TryGetValue<bool>(out var allowed))
                    throw new ArgumentException("Choose whether to allow this permission.");
                plugins.SetPermission(command.GetString("id"), command.GetString("permission"), allowed);
                EmitPluginList(request, LocaleFor(command));
                EmitPluginSettings();
                refreshCards(null);
                return true;
            case "plugin_settings":
                EmitPluginSettings(request, LocaleFor(command), Client(command));
                return true;
            case "plugin_page":
                EmitPluginPage(command);
                return true;
            case "plugin_setting":
                plugins.SetSetting(command.GetString("id"), command.GetString("key"), command["value"], environment(""));
                EmitPluginSettings(request);
                return true;
            case "plugin_action":
                plugins.OpenSettingLink(command.GetString("id"), command.GetString("key"), environment(""));
                return true;
        }
        return false;
    }

    private static string? Client(JsonObject command) => command.GetString("_web_client") is { Length: > 0 } id ? id : null;

    public void EmitPluginList(string request = "", string? locale = null, string? client = null)
    {
        var item = new JsonObject { ["kind"] = "plugins", ["upgrade_required"] = plugins.HasLegacyPlugins, ["request"] = request, ["items"] = plugins.List(locale ?? Locale) };
        WebPresentation.Address(item, client, locale);
        emit(item);
    }

    public void EmitPluginSettings(string request = "", string? locale = null, string? client = null)
    {
        var preset = currentPreset();
        var item = new JsonObject { ["kind"] = "plugin_settings", ["request"] = request,
            ["preset"] = preset, ["items"] = plugins.Settings(preset, locale ?? Locale) };
        WebPresentation.Address(item, client, locale);
        emit(item);
    }

    public void EmitPluginPage(JsonObject command) => emit(new()
    {
        ["kind"] = "plugin_page", ["request"] = command.GetString("request"),
        ["item"] = plugins.Page(command.GetString("id"), command.GetString("key"), currentPreset(), LocaleFor(command))
    });
}
