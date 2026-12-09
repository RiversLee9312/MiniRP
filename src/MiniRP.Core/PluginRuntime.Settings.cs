using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    public JsonArray Settings(string preset, string? locale = null)
    {
        var items = new JsonArray();
        foreach (var package in catalog.Current)
        {
            if (!Available(package, preset)) continue;
            foreach (var setting in package.LocalizedManifest(locale).GetArray("settings").OfType<JsonObject>())
                items.AddNode(PluginSettingProjection.Render(package, setting, locale, SettingValue));
        }
        return items;
    }

    public JsonObject Page(string id, string key, string preset, string? locale = null)
    {
        if (id == "licenses" && key == "notices") id = "base";
        var package = Installed(id);
        RequireScope(package, preset);
        if (package.BuiltIn && key.StartsWith("license-", StringComparison.Ordinal) && PluginLicenses.Read(key) is { } notice)
            return notice;
        var setting = Setting(package.LocalizedManifest(locale), key);
        if (setting.GetString("type") != "page") throw new ArgumentException("This setting is not a page.");
        var page = PluginSettingProjection.Render(package, setting, locale, SettingValue, expandPage: true);
        if (package.BuiltIn && key == "notices")
        {
            var rows = page.GetArray("items").OfType<JsonObject>()
                .Concat(PluginLicenses.List());
            page["items"] = new JsonArray(rows.OrderBy(row => row.GetString("title"), StringComparer.OrdinalIgnoreCase)
                .Select(row => row.DeepClone()).ToArray());
        }
        return page;
    }

    public void SetSetting(string id, string key, JsonNode? value, JsonObject environment)
    {
        var package = Installed(id);
        RequireScope(package, environment.GetString("preset"));
        var setting = Setting(package, key);
        if (setting.GetString("binding").Length > 0 || value is not JsonValue typed) throw new ArgumentException("This setting does not store a value.");
        var valid = setting.GetString("type") switch
        {
            "boolean" => typed.TryGetValue<bool>(out _),
            "choice" => typed.TryGetValue<string>(out var choice) && setting.GetArray("options").Any(option => option.GetString("value") == choice),
            "text" => typed.TryGetValue<string>(out var text) && text.Length <= 16000,
            _ => false
        };
        if (!valid) throw new ArgumentException("Invalid setting value.");
        using var db = SettingsDb(package);
        db.Write("setting/" + key, JsonValues.Serialize(value), internalWrite: true);
        Publish("settings.changed", new() { ["key"] = key, ["value"] = JsonValues.Clone(value) }, environment, package.Id);
    }

    private JsonNode? SettingValue(PluginPackage package, string key)
    {
        var setting = Setting(package, key);
        if (setting.GetString("type") is not ("boolean" or "choice" or "text") || setting.GetString("binding").Length > 0)
            throw new ArgumentException("This setting does not store a value.");
        using var db = SettingsDb(package);
        var value = db.Get("setting/" + key);
        return value is null ? JsonValues.Clone(setting["default"]) : JsonNode.Parse(value);
    }

    private string SettingsPath(PluginPackage package) => Path.Combine(root, "data", package.StorageKey, "settings.sqlite");
    private MemoryDb SettingsDb(PluginPackage package) => new(SettingsPath(package));
    private static JsonObject Setting(PluginPackage package, string key) => Setting(package.Manifest, key);
    private static JsonObject Setting(JsonObject manifest, string key) =>
        PluginPackage.Settings(manifest.GetArray("settings")).FirstOrDefault(item => item.GetString("key") == key) ??
        throw new ArgumentException("Unknown plugin setting.");

    public void OpenSettingLink(string id, string key, JsonObject environment)
    {
        var package = Installed(id);
        RequireScope(package, environment.GetString("preset"));
        var setting = Setting(package, key);
        if (setting.GetString("type") != "link") throw new ArgumentException("This setting is not a link.");
        if (package.UsesActions) DispatchAction(package, "actions.invoke", new() { ["url"] = setting.GetString("url") }, environment);
        else OpenUrl(setting.GetString("url"), environment, package.Id, package.BuiltIn);
    }
}
