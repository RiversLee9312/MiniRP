using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PluginSettingProjection
{
    internal static JsonObject Render(PluginPackage package, JsonObject setting, string? locale,
        Func<PluginPackage, string, JsonNode?> readValue, bool expandPage = false)
    {
        var item = new JsonObject();
        foreach (var (key, value) in setting)
        {
            if (key is "items" or "localizedTitle" or "localizedMarkdown" || key == "url" && !package.BuiltIn ||
                key == "icon" && !package.Signed && !package.BuiltIn) continue;
            item[key] = key switch
            {
                "assetUrl" => AssetUrlValue.Write(JsonValues.GetText(value)),
                "icon" when package.Signed => AssetUrlValue.Write(JsonValues.GetText(value)),
                "url" => SkillUrlValue.Write(JsonValues.GetText(value), "hook"),
                _ => JsonValues.Clone(value)
            };
        }
        if (package.Localization?.Text(setting, "title", locale) is { } title) item["localizedTitle"] = title;
        if (package.Localization?.Text(setting, "markdown", locale) is { } localizedMarkdown) item["localizedMarkdown"] = localizedMarkdown;
        if (setting["options"] is JsonArray options && item["options"] is JsonArray renderedOptions)
        {
            for (var index = 0; index < options.Count; index++)
            {
                if (options[index] is not JsonObject option || renderedOptions[index] is not JsonObject rendered) continue;
                rendered.Remove("localizedTitle");
                if (package.Localization?.Text(option, "title", locale) is { } optionTitle) rendered["localizedTitle"] = optionTitle;
            }
        }
        item["plugin"] = package.Id;
        if (item.GetString("type") == "page" && !expandPage) return item;
        if (item.GetString("type") is "boolean" or "text" or "choice" && item.GetString("binding").Length == 0)
            item["value"] = readValue(package, item.GetString("key"));
        if (package.Pages?.GetValueOrDefault(item.GetString("key")) is { } markdown) item["markdown"] = markdown;
        if (item.GetString("content") is { Length: > 0 } asset)
            item["assetUrl"] = AssetUrlValue.Write(PluginRuntime.AssetUrl(package, asset));
        if (setting["items"] is JsonArray children)
            item["items"] = new JsonArray(children.OfType<JsonObject>().Select(child => Render(package, child, locale, readValue)).ToArray());
        return item;
    }
}
