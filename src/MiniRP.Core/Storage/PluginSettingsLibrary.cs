using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Host-declared rules for the official plugin settings Library. The schema is
// derived from the signed manifest declarations and is attached by trusted host
// code; plugin code only reaches it through a managed mount bound to its own
// current installation generation.
internal static class PluginSettingsLibrary
{
    internal const string Store = "settings";
    internal const string FileName = "settings.library";
    internal const string HostRole = "host";
    internal const string PluginRole = "plugin";
    internal const int MaxTextLength = 16000;
    internal const string RepairBackupName = "settings.library.before-repair";

    internal static IEnumerable<JsonObject> UserSettings(PluginPackage package) =>
        PluginPackage.Settings(package.Manifest.GetArray("settings")).OfType<JsonObject>().Where(setting =>
            setting.GetString("type") is "boolean" or "choice" or "text" && setting.GetString("binding").Length == 0);

    internal static JsonObject ValueSchema(JsonObject setting) => setting.GetString("type") switch
    {
        "boolean" => new JsonObject { ["type"] = "boolean" },
        "choice" => new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray(setting.GetArray("options").OfType<JsonObject>()
                .Select(option => (JsonNode?)JsonValue.Create(option.GetString("value"))).ToArray())
        },
        "text" => new JsonObject { ["type"] = "string", ["maxLength"] = MaxTextLength },
        _ => throw new InvalidDataException("A setting value declaration has an unsupported type.")
    };

    internal static JsonObject StoreSchema() => new()
    {
        ["type"] = new JsonArray("boolean", "string"),
        ["maxLength"] = MaxTextLength,
        ["description"] = "A declared plugin setting value."
    };

    internal static bool IsValidValue(JsonObject setting, JsonNode? value)
    {
        try
        {
            LibraryRecordSchema.Validate(value, ValueSchema(setting), Store);
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    internal static void ValidateValue(JsonObject setting, JsonNode? value)
    {
        if (!IsValidValue(setting, value)) throw new ArgumentException("Invalid setting value.");
    }

    internal static void ValidateDeclaration(JsonObject setting, string kind)
    {
        if (kind is not ("boolean" or "choice" or "text")) return;
        if (!setting.ContainsKey("default") || setting["default"] is null) return;
        if (!IsValidValue(setting, setting["default"]))
            throw new InvalidDataException("A setting default does not match its declared type and limits.");
    }

    internal static LibraryPolicy Policy(PluginPackage package)
    {
        var keySchemas = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var setting in UserSettings(package))
        {
            var key = setting.GetString("key");
            keySchemas.Add(key, ValueSchema(setting));
        }
        var store = new LibraryStorePolicy(StoreSchema(),
            new LibraryAccessRule([HostRole, PluginRole], [HostRole, PluginRole]),
            allowClear: false, keySchemas: keySchemas);
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy> { [Store] = store });
    }
}
