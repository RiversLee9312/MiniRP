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
        if (setting.GetString("binding").Length > 0 || value is not JsonValue)
            throw new ArgumentException("This setting does not store a value.");
        if (setting.GetString("type") is not ("boolean" or "choice" or "text"))
            throw new ArgumentException("This setting does not store a value.");
        PluginSettingsLibrary.ValidateValue(setting, value);
        var path = SettingLibrary(package);
        var policy = PluginSettingsLibrary.Policy(package);
        using (var lease = new FileLease(path, true))
        using (var db = new LibraryDb(path, true))
        {
            try
            {
                db.ConfigurePolicy(policy, PluginSettingsLibrary.HostRole);
                db.Begin([PluginSettingsLibrary.Store], "readwrite");
                db.Put(PluginSettingsLibrary.Store, key, value);
                db.Commit();
            }
            catch { db.Abort(); throw; }
        }
        LibraryChanges.Publish(path);
        Publish("settings.changed", new() { ["key"] = key, ["value"] = JsonValues.Clone(value) }, environment, package.Id);
    }

    private JsonNode? SettingValue(PluginPackage package, string key)
    {
        var setting = Setting(package, key);
        if (setting.GetString("type") is not ("boolean" or "choice" or "text") || setting.GetString("binding").Length > 0)
            throw new ArgumentException("This setting does not store a value.");
        var path = SettingLibrary(package);
        var policy = PluginSettingsLibrary.Policy(package);
        using var lease = new FileLease(path, false);
        using var db = new LibraryDb(path, false);
        try
        {
            db.ConfigurePolicy(policy, PluginSettingsLibrary.HostRole);
            db.Begin([PluginSettingsLibrary.Store], "readonly");
            var stored = db.Get(PluginSettingsLibrary.Store, key);
            db.Commit();
            return stored is not null && PluginSettingsLibrary.IsValidValue(setting, stored)
                ? stored : JsonValues.Clone(setting["default"]);
        }
        catch { db.Abort(); throw; }
    }

    private static IEnumerable<JsonObject> UserSettings(PluginPackage package) =>
        PluginSettingsLibrary.UserSettings(package);

    private string SettingLibrary(PluginPackage package)
    {
        lock (PackageGate)
        {
            var owner = package.StorageKey;
            var file = storage.Get(owner, storage.Container(owner), PluginSettingsLibrary.FileName, directory: false, create: true);
            var path = storage.Open(owner, file, ResourceAccess.Read).Path;
            EnsureSettingsLibrary(package, path);
            return path;
        }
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
        var url = setting.GetString("url");
        var address = PluginActions.Parse(url);
        if (address.Package == AppActions)
        {
            OpenAppAction(address, package.BuiltIn);
            return;
        }
        var handler = PluginActions.BindRequired(package.Manifest, url);
        InvokeAction(package, handler, new() { ["name"] = "actions.invoke", ["setting"] = key,
            ["sender"] = package.PackageName, ["assets"] = new JsonObject() }, environment, package);
    }
}
