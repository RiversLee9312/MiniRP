using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private static IEnumerable<JsonObject> ToolDeclarations(JsonObject manifest) => manifest.GetArray("skills")
        .SelectMany(skill => skill.GetObject("display").Select(item => item.Value).OfType<JsonObject>());

    internal static void ValidateToolPresentations(JsonObject manifest, bool signed)
    {
        foreach (var tool in ToolDeclarations(manifest))
        {
            if (!tool.TryGetPropertyValue("presentation", out var value)) continue;
            if (!signed || value is not JsonObject { Count: > 0 } declaration)
                throw new InvalidDataException("Tool presentations must be declared as an object in a signed plugin.");
            foreach (var (phase, reference) in declaration)
            {
                if (phase is not (ToolPresentation.Arguments or ToolPresentation.Result) ||
                    reference is not JsonValue scalar || !scalar.TryGetValue<string>(out var id))
                    throw new InvalidDataException("Tool presentation must map arguments or result to a declared card ID.");
                var card = manifest.GetArray("cards").OfType<JsonObject>().FirstOrDefault(card => card.GetString("id") == id);
                if (card is null || card.ContainsKey("state") || ToolPresentation.ContainsAction(card.GetString("program")))
                    throw new InvalidDataException("Tool presentation must reference a static card without actions or stored state.");
            }
        }
    }

    private static string LegacyToolPrefix(PluginPackage package, string tool) =>
        package.BuiltIn ? tool : "plugin_" + package.Id + "_" + tool;

    private static JsonObject ToolPresentationReference(PluginPackage package, string skill, string card, bool plain) =>
        new() { ["package"] = package.PackageName, ["signer"] = package.Signer, ["skill"] = skill, ["card"] = card, ["plain"] = plain };

    private ToolPresentation? PresentTool(PluginPackage package, string preset, string skill, JsonObject declaration,
        string name, string phase, string text, bool plain, string? locale)
    {
        lock (PackageGate)
        {
            if (!IsCurrent(package) || !Available(package, preset)) return null;
            var id = declaration.GetObject("presentation").GetString(phase);
            if (RenderToolPresentation(package, id, name, phase, text, plain, locale) is not { } display) return null;
            return new(display, ToolPresentationReference(package, skill, id, plain));
        }
    }

    internal (JsonObject Origin, JsonObject? Arguments, JsonObject? Result)? LegacyBuiltInToolTrace(string preset, string tool,
        string agent, bool plain)
    {
        lock (PackageGate)
        {
            var traceAgent = agent == "plugin" ? "preset" : agent;
            foreach (var package in catalog.Current.Where(package => package.BuiltIn && Available(package, preset)))
            foreach (var skill in package.Manifest.GetArray("skills"))
            {
                if (!PluginRpc.AllowsAgent(skill.GetObject("access"), traceAgent, package, HarnessExecution.AgentGroup)) continue;
                var id = skill.GetString("name");
                var toolDeclaration = skill.GetObject("display")[BuiltInSkillIds.Tool(tool)];
                if (toolDeclaration is null) continue;
                var declaration = toolDeclaration.GetObject("presentation");
                var origin = new JsonObject { ["package"] = package.PackageName, ["signer"] = package.Signer, ["skill"] = id };
                JsonObject? Reference(string phase) => declaration.GetString(phase) is { Length: > 0 } card
                    ? ToolPresentationReference(package, id, card, phase == ToolPresentation.Result && plain) : null;
                return (origin, Reference(ToolPresentation.Arguments), Reference(ToolPresentation.Result));
            }
            return null;
        }
    }

    private (PluginPackage Package, JsonObject Skill, JsonNode? Tool, string? NativeAlias)? ResolveToolTrace(
        JsonObject reference, string preset, string tool, string agent)
    {
        var package = catalog.Current.FirstOrDefault(item => (item.Signed || item.BuiltIn) &&
            item.PackageName == PluginUrls.CanonicalPackage(reference.GetString("package")) && item.Signer == reference.GetString("signer"));
        if (package is null || !Available(package, preset) || agent == "plugin" && !package.BuiltIn) return null;
        var skillId = reference.GetString("skill");
        if (package.BuiltIn)
        {
            skillId = BuiltInSkillIds.Current(skillId);
            tool = BuiltInSkillIds.Tool(tool);
        }
        var skill = package.Manifest.GetArray("skills").OfType<JsonObject>().FirstOrDefault(item => item.GetString("name") == skillId);
        var traceAgent = package.BuiltIn && agent == "plugin" ? "preset" : agent;
        if (skill is null || traceAgent.Length > 0 && !PluginRpc.AllowsAgent(skill.GetObject("access"), traceAgent, package, HarnessExecution.AgentGroup)) return null;
        if (skill.GetString("service") is { Length: > 0 } url)
        {
            var (_, service) = PluginRpc.Parse(url);
            if (package.Manifest.GetObject("actions").GetObject("services").GetObject(service).GetObject("methods").ContainsKey(tool))
                return (package, skill, skill.GetObject("display")[tool], package.BuiltIn ? tool : null);
        }
        // Legacy aliases are only for rendering saved traces. Never register them as Actions.
        if (package.BuiltIn && skillId == BuiltInSkillIds.PluginDev && tool is "preview" or "catalog")
            return (package, skill, null, tool);
        var prefix = LegacyToolPrefix(package, skillId);
        if (tool == prefix + "-state" && skill.GetArray("stateEntries").Count > 0)
            return (package, skill, null, "plugin_state_read");
        if (tool == prefix + "-card" && skill.GetArray("cards").Count > 0 && agent is "chat" or "env" or "preset")
            return (package, skill, null, "plugin_card_show");
        return null;
    }

    internal (string? Title, string? SkillTitle, string? NativeAlias)? ReadToolTraceLabels(
        JsonObject origin, string preset, string tool, string agent, string? locale)
    {
        lock (PackageGate)
        {
            if (ResolveToolTrace(origin, preset, tool, agent) is not { } resolved) return null;
            var (package, skill, declaration, nativeAlias) = resolved;
            var title = declaration is null ? "" : package.Localization?.Text(declaration, "title", locale) ?? declaration.GetString("title");
            var skillTitle = package.BuiltIn && skill.GetString("name") is "Search" or "SearchFull"
                ? AgentLanguage.SkillName(origin.GetString("skill"), locale ?? AgentLanguage.Default)
                : package.Localization?.Text(skill, "title", locale) ?? skill.GetString("title");
            if (skillTitle.Length == 0 && package.BuiltIn)
            {
                var id = skill.GetString("name");
                var candidate = AgentLanguage.SkillName(id, locale ?? AgentLanguage.Default);
                if (candidate != id) skillTitle = candidate;
            }
            return (title.Length > 0 ? title : null, skillTitle.Length > 0 ? skillTitle : null, nativeAlias);
        }
    }

    internal JsonObject? ReadToolPresentation(JsonObject reference, string preset, string tool, string phase, string text,
        string? locale, string agent = "")
    {
        lock (PackageGate)
        {
            if (ResolveToolTrace(reference, preset, tool, agent) is not { } resolved) return null;
            var (package, _, declaration, _) = resolved;
            var card = declaration.GetObject("presentation").GetString(phase);
            if (card != reference.GetString("card")) return null;
            return RenderToolPresentation(package, card, tool, phase, text, reference.GetBoolean("plain"), locale);
        }
    }

    private static JsonObject? RenderToolPresentation(PluginPackage package, string id, string tool, string phase,
        string text, bool plain, string? locale)
    {
        if (id.Length == 0) return null;
        var card = FindDeclaration(package, "cards", "id", id);
        var title = package.Localization?.Text(card, "title", locale) ?? card.GetString("title");
        var display = ToolPresentation.Render(card.GetString("program"), title, tool, phase, text, plain, locale);
        if (display is not null)
            foreach (var (key, value) in CardLocaleState(package, card, locale))
                display.GetObject("state")[key] = JsonValues.Clone(value);
        return display;
    }
}
