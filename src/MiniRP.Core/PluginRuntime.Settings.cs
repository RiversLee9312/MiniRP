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
        var path = SettingLibrary(package);
        using (var lease = new FileLease(path, true))
        using (var db = new LibraryDb(path, true))
        {
            db.Begin(["settings"], "readwrite");
            db.Put("settings", key, value);
            db.Commit();
        }
        Publish("settings.changed", new() { ["key"] = key, ["value"] = JsonValues.Clone(value) }, environment, package.Id);
    }

    private JsonNode? SettingValue(PluginPackage package, string key)
    {
        var setting = Setting(package, key);
        if (setting.GetString("type") is not ("boolean" or "choice" or "text") || setting.GetString("binding").Length > 0)
            throw new ArgumentException("This setting does not store a value.");
        var path = SettingLibrary(package);
        using var lease = new FileLease(path, false);
        using var db = new LibraryDb(path, false);
        db.Begin(["settings"], "readonly");
        return db.Get("settings", key) ?? JsonValues.Clone(setting["default"]);
    }

    private static IEnumerable<JsonObject> UserSettings(PluginPackage package) =>
        PluginPackage.Settings(package.Manifest.GetArray("settings")).OfType<JsonObject>().Where(setting =>
            setting.GetString("type") is "boolean" or "choice" or "text" && setting.GetString("binding").Length == 0);

    private string SettingLibrary(PluginPackage package)
    {
        lock (PackageGate)
        {
            var owner = package.StorageKey;
            var file = storage.Get(owner, storage.Container(owner), "settings.library", directory: false, create: true);
            var path = storage.Open(owner, file, ResourceAccess.Read).Path;
            if (new FileInfo(path).Length > 0) return path;
            using var lease = new FileLease(path, true);
            using var legacy = File.Exists(SettingsPath(package)) ? MemoryDb.ReadOnly(SettingsPath(package)) : null;
            var staging = path + "." + WorkspaceIds.New();
            try
            {
                using (var db = new LibraryDb(staging, true))
                {
                    db.Begin([], "versionchange", 1);
                    db.CreateStore("settings", new());
                    foreach (var setting in UserSettings(package))
                    {
                        var key = setting.GetString("key");
                        var value = legacy?.Get("setting/" + key) is { } json ? JsonNode.Parse(json) : setting["default"];
                        if (value is not null) db.Put("settings", key, value);
                    }
                    db.Commit();
                }
                using (var check = new LibraryDb(staging, false))
                {
                    check.Begin(["settings"], "readonly");
                    foreach (var setting in UserSettings(package))
                    {
                        var key = setting.GetString("key");
                        if (legacy?.Get("setting/" + key) is { } json && !JsonNode.DeepEquals(JsonNode.Parse(json), check.Get("settings", key)))
                            throw new InvalidDataException("Setting migration verification failed.");
                    }
                    check.Commit();
                }
                File.Move(staging, path, overwrite: true);
                return path;
            }
            finally { File.Delete(staging); }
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
