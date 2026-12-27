using System.Globalization;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal sealed class EnvironmentSettings(string root, DesktopSecretStorage? secretStorage = null)
{
    private const string Prefix = "MINIRP_";
    private const string LegacyPrefix = "MINICHAT_";
    private static readonly Dictionary<string, string> ResearchKeys = new(StringComparer.Ordinal)
    {
        ["deepseek"] = "MINIRP_SEARCH_API_KEY",
        ["tavily"] = "MINIRP_TAVILY_API_KEY",
        ["exa"] = "MINIRP_EXA_API_KEY",
        ["brave"] = "MINIRP_BRAVE_SEARCH_API_KEY"
    };
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    private readonly DesktopSecretStorage secrets = secretStorage ?? new(root);
    private readonly object gate = new();
    private string FileName => Path.Combine(root, ".env");
    private string DesktopFile => Path.Combine(root, ".minirp-desktop.json");
    private JsonObject desktop = new();

    public JsonObject Desktop()
    {
        lock (gate) return (JsonObject)desktop.DeepClone();
    }

    public JsonObject DesktopForSettings()
    {
        var current = Desktop();
        var configured = new JsonArray();
        foreach (var service in ResearchKeys.Keys)
            if (!string.IsNullOrWhiteSpace(secrets.Get(PluginSecretNames.Base, service) ?? ResearchDefault(service)))
                configured.AddNode(service);
        var defaults = LegacyConfiguration();
        var environment = defaults.GetObject("provider");
        environment["available"] = environment.GetString("key").Length > 0 || this["DEEPSEEK_BASE_URL"].Length > 0;
        HideProviderKey(environment);
        foreach (var provider in current.GetArray("providers").OfType<JsonObject>()) HideProviderKey(provider);
        current["environment"] = environment.DeepClone();
        var research = defaults.GetObject("settings");
        research.Remove("_research_secret_storage");
        research["configured_keys"] = configured;
        current["default_research"] = JsonValues.Clone(research);
        return current;
    }

    private static void HideProviderKey(JsonObject provider)
    {
        provider["key_configured"] = provider.GetString("key").Length > 0;
        provider.Remove("key");
    }

    public void ApplySavedProviderKey(JsonObject provider)
    {
        if (provider.ContainsKey("key")) return;
        lock (gate)
        {
            var id = provider.GetString("id");
            var saved = id == "environment" ? LegacyConfiguration().GetObject("provider")
                : desktop.GetArray("providers").OfType<JsonObject>().FirstOrDefault(item => item.GetString("id") == id);
            if (saved is not null && ProviderEndpoint.Read(provider["url"]) is { } endpoint &&
                ProviderEndpoint.Read(saved["url"]) == endpoint &&
                saved.GetString("protocol") == provider.GetString("protocol"))
                provider["key"] = saved.GetString("key");
        }
    }

    public void SaveDesktop(JsonObject data)
    {
        lock (gate)
        {
            if (data["agents"] is JsonObject assignments) assignments.Remove("title");
            foreach (var provider in data.GetArray("providers").OfType<JsonObject>())
            {
                if (ProviderEndpoint.Read(provider["url"]) is { } endpoint)
                {
                    ApplySavedProviderKey(provider);
                    provider["url"] = endpoint.Url.ToJson();
                }
                else
                {
                    var saved = desktop.GetArray("providers").OfType<JsonObject>()
                        .FirstOrDefault(item => item.GetString("id") == provider.GetString("id"));
                    if (provider["url"] is not null || saved is null || saved["url"] is not null)
                        throw new ArgumentException("Expected a provider base URL object.");
                    provider["key"] = saved.GetString("key");
                }
                provider.Remove("key_configured");
            }
            if (data["research"] is JsonObject research) RemoveResearchSecrets(research, overwrite: true);
            data["preferences"] = JsonValues.Clone(desktop["preferences"]);
            AtomicFile.Write(DesktopFile, JsonValues.Serialize(data));
            desktop = (JsonObject)data.DeepClone();
        }
    }

    private bool RemoveResearchSecrets(JsonObject research, bool overwrite)
    {
        bool hadSecrets = research.ContainsKey("research_keys") || research.ContainsKey("search_key");
        var keys = research.GetObject("research_keys");
        foreach (var service in ResearchKeys.Keys)
        {
            var value = keys[service] ?? (service == "deepseek" ? research["search_key"] : null);
            if (value is JsonValue text && text.TryGetValue<string>(out var secret) &&
                (overwrite || secrets.Get(PluginSecretNames.Base, service) is null))
                secrets.Set(PluginSecretNames.Base, service, secret);
        }
        research.Remove("research_keys");
        research.Remove("search_key");
        return hadSecrets;
    }

    internal bool ProfessionalMode
    {
        get { lock (gate) return desktop.GetObject("preferences").GetBoolean("professionalMode"); }
    }

    public void SavePreferences(JsonObject changes)
    {
        lock (gate)
        {
            var updated = (JsonObject)desktop.DeepClone();
            var preferences = updated.GetObject("preferences");
            foreach (var (key, value) in changes) preferences[key] = JsonValues.Clone(value);
            if (preferences.Parent is null) updated["preferences"] = preferences;
            AtomicFile.Write(DesktopFile, JsonValues.Serialize(updated));
            desktop = updated;
        }
    }

    public bool TryMarkCopilotMinimizeHintSeen()
    {
        lock (gate)
        {
            if (desktop.GetObject("preferences").GetBoolean("copilotMinimizeHintSeen")) return false;
            SavePreferences(new() { ["copilotMinimizeHintSeen"] = true });
            return true;
        }
    }

    public string this[string key]
    {
        get
        {
            lock (gate)
            {
                var service = ResearchKeys.FirstOrDefault(item => item.Value == key).Key;
                if (service is not null) return secrets.Get(PluginSecretNames.Base, service) ?? ResearchDefault(service) ?? "";
                var configured = Read(key);
                if (configured is not null) return configured;
                return key.StartsWith(Prefix, StringComparison.Ordinal)
                    ? Read(LegacyPrefix + key[Prefix.Length..]) ?? ""
                    : "";
            }
        }
    }

    private string? Read(string key) => values.GetValueOrDefault(key) ?? Environment.GetEnvironmentVariable(key);

    public string? ResearchDefault(string service)
    {
        if (!ResearchKeys.TryGetValue(service, out var key)) return null;
        var value = Environment.GetEnvironmentVariable(key) ?? Environment.GetEnvironmentVariable(LegacyPrefix + key[Prefix.Length..]);
        if (!string.IsNullOrWhiteSpace(value) || service != "deepseek") return value;
        var url = this["DEEPSEEK_BASE_URL"];
        return url.Length == 0 || url.Contains("deepseek", StringComparison.OrdinalIgnoreCase) ? this["DEEPSEEK_API_KEY"] : null;
    }

    public void Load()
    {
        if (File.Exists(DesktopFile))
        {
            using var file = File.OpenRead(DesktopFile);
            // Older saves inherited the umask. Restrict the file we actually read
            // even when loading it does not otherwise require a migration.
            if (!OperatingSystem.IsWindows() && new FileInfo(DesktopFile).LinkTarget is null)
            {
                var mode = File.GetUnixFileMode(file.SafeFileHandle);
                var restricted = mode & (UnixFileMode.UserRead | UnixFileMode.UserWrite);
                if (mode != restricted) File.SetUnixFileMode(file.SafeFileHandle, restricted);
            }
            using var reader = new StreamReader(file);
            desktop = JsonValues.ParseObject(reader.ReadToEnd());
            if (desktop["agents"] is JsonObject assignments) assignments.Remove("title");
        }
        var lines = File.Exists(FileName) ? File.ReadAllLines(FileName) : [];
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            var separator = trimmed.IndexOf('=');
            if (trimmed.StartsWith('#') || separator <= 0)
            {
                continue;
            }
            values[trimmed[..separator]] = trimmed[(separator + 1)..].Trim().Trim('"', '\'');
        }
        var endpointMigration = MigrateProviderEndpoints();
        var researchMigration = desktop["research"] is JsonObject research && RemoveResearchSecrets(research, overwrite: false);
        if (endpointMigration || researchMigration)
            AtomicFile.Write(DesktopFile, JsonValues.Serialize(desktop));
        var migrated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (service, key) in ResearchKeys)
        {
            var legacy = LegacyPrefix + key[Prefix.Length..];
            if (values.TryGetValue(key, out var value) || values.TryGetValue(legacy, out value))
            {
                if (secrets.Get(PluginSecretNames.Base, service) is null) secrets.Set(PluginSecretNames.Base, service, value);
                values.Remove(key);
                values.Remove(legacy);
                migrated.Add(key);
                migrated.Add(legacy);
            }
        }
        if (migrated.Count > 0)
            AtomicFile.Write(FileName, string.Join('\n', lines.Where(line =>
            {
                var entry = line.Trim();
                var separator = entry.IndexOf('=');
                return separator <= 0 || !migrated.Contains(entry[..separator]);
            })) + "\n");
    }

    private bool MigrateProviderEndpoints()
    {
        var providers = desktop.GetArray("providers").OfType<JsonObject>()
            .Where(provider => provider["url"] is JsonValue).ToArray();
        if (providers.Length == 0) return false;
        var backup = DesktopFile + ".before-provider-endpoint-upgrade";
        if (!File.Exists(backup)) AtomicFile.Write(backup, File.ReadAllText(DesktopFile));
        foreach (var provider in providers)
            provider["url"] = ProviderEndpoint.Parse(provider.GetString("url").Trim())?.Url.ToJson();
        return true;
    }

    public JsonObject Configure()
    {
        var command = LegacyConfiguration();
        var configured = Desktop();
        var providers = configured.GetArray("providers").OfType<JsonObject>()
            .Where(provider => provider.GetString("id").Length > 0)
            .ToDictionary(provider => provider.GetString("id"), StringComparer.Ordinal);
        var fallback = command.GetObject("provider");
        var agents = new JsonObject();
        var selections = configured.GetObject("agents");
        var routing = new JsonObject();
        if (configured.GetString("model_assignment_mode") == "tiers")
        {
            var primary = selections["tier:primary"] ?? selections["chat"] ?? selections["default"];
            foreach (var role in new[] { "chat", "env", "preset" }) routing[role] = JsonValues.Clone(primary);
            foreach (var role in new[] { "search", "fetch", "plugin" })
                routing[role] = JsonValues.Clone(selections["tier:auxiliary"] ?? primary);
            if (selections["embedding"] is { } embedding) routing["embedding"] = embedding.DeepClone();
            if (selections["copilot"] is { } copilot) routing["copilot"] = copilot.DeepClone();
            foreach (var kind in new[] { "image", "audio" })
            {
                var role = kind + "_description";
                if (selections.ContainsKey("tier:" + role)) routing[role] = JsonValues.Clone(selections["tier:" + role]);
                else if (selections["tier:utility"] is JsonObject utility && SupportsDescription(utility, kind))
                    routing[role] = utility.DeepClone();
            }
        }
        else
            foreach (var entry in selections.Where(entry => !entry.Key.StartsWith("tier:", StringComparison.Ordinal)))
                routing[entry.Key] = JsonValues.Clone(entry.Value);
        foreach (var group in routing)
        {
            var provider = group.Value.GetString("provider");
            var model = group.Value.GetString("model");
            var source = provider == "environment" ? fallback : providers.GetValueOrDefault(provider);
            if (source is null || model.Length == 0) continue;
            var modelOptions = source.GetObject("model_options")[model] as JsonObject;
            var target = (JsonObject)source.DeepClone();
            target.Remove("model_options");
            target["model"] = model;
            if (modelOptions is not null)
                foreach (var pair in modelOptions) target[pair.Key] = JsonValues.Clone(pair.Value);
            var contextWindow = target["context_window"]?.DeepClone();
            if (group.Value?["options"] is JsonObject options)
                foreach (var pair in options) target[pair.Key] = JsonValues.Clone(pair.Value);
            if (target.ContainsKey("context_window_override")) target["context_window"] = contextWindow;
            if (target.GetArray("effort_levels").Select(level => JsonValues.GetText(level)).Where(level => !string.IsNullOrWhiteSpace(level)).ToArray() is { Length: > 0 } levels &&
                !levels.Contains(target.GetString("reasoning_effort"), StringComparer.Ordinal))
                target["reasoning_effort"] = HighestEffort(levels);
            else if (target.GetBoolean("effort_levels_reported") && target.GetArray("effort_levels").Count == 0)
                target.Remove("reasoning_effort");
            if (group.Key == "default" || group.Key == "chat" && routing["default"] is null)
            {
                command["provider"] = target.DeepClone();
                if (group.Key == "chat") agents[group.Key] = target;
            }
            else agents[group.Key] = target;
        }
        command["agents"] = agents;
        var settings = command.GetObject("settings");
        settings["_web_transcripts"] = true;
        foreach (var option in configured.GetObject("research")) settings[option.Key] = JsonValues.Clone(option.Value);
        // Desktop BrowserHost gives each local page fetch its own temporary
        // profile directory. Hosts without that guarantee must omit this flag.
        settings["browser_isolated_profile"] = true;
        settings["_research_secret_storage"] = true;
        var prompt = Path.Combine(AppContext.BaseDirectory, "wwwroot", "openui", "prompt.txt");
        if (File.Exists(prompt)) settings["android_open_ui"] = File.ReadAllText(prompt);
        return command;

        bool SupportsDescription(JsonObject assignment, string kind)
        {
            var id = assignment.GetString("provider");
            var model = assignment.GetString("model");
            var source = id == "environment" ? fallback : providers.GetValueOrDefault(id);
            if (source is null || kind == "audio" && source.GetString("protocol") is not ("openai" or "gemini")) return false;
            var metadata = source.GetObject("model_options")[model] ?? source;
            return metadata.GetArray("input_modalities").Select(value => JsonValues.GetText(value)).Any(modality =>
                modality.Equals(kind, StringComparison.OrdinalIgnoreCase) || modality.StartsWith(kind + "/", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static string HighestEffort(string[] levels)
    {
        string[] ranks = ["none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra"];
        var ranked = levels.Select(level => (Level: level, Rank: Array.IndexOf(ranks, level.ToLowerInvariant()))).ToArray();
        return ranked.All(item => item.Rank >= 0) ? ranked.MaxBy(item => item.Rank).Level : levels[^1];
    }

    private JsonNode LegacyMaxOutput()
    {
        var value = this["DEEPSEEK_MAX_OUTPUT_TOKENS"];
        if (this["MINIRP_PROVIDER_PROTOCOL"] == "responses" && value.Trim().Equals("provider", StringComparison.OrdinalIgnoreCase))
            return "provider";
        return int.TryParse(value, out var output) ? output : 8192;
    }

    private JsonObject LegacyConfiguration() => new()
    {
        ["op"] = "configure",
        ["provider"] = new JsonObject
        {
            ["id"] = "environment",
            ["name"] = "Environment",
            ["protocol"] = this["MINIRP_PROVIDER_PROTOCOL"].Length > 0 ? this["MINIRP_PROVIDER_PROTOCOL"] : "openai",
            ["url"] = ProviderEndpoint.Parse(this["DEEPSEEK_BASE_URL"].Length > 0
                ? this["DEEPSEEK_BASE_URL"] : "https://api.deepseek.com")?.Url.ToJson(),
            ["key"] = this["DEEPSEEK_API_KEY"],
            ["model"] = this["DEEPSEEK_MODEL"].Length > 0 ? this["DEEPSEEK_MODEL"] : "deepseek-flash",
            ["describe_images"] = this["MINIRP_DESCRIBE_IMAGES"].Length == 0 ? null : this["MINIRP_DESCRIBE_IMAGES"].Equals("yes", StringComparison.OrdinalIgnoreCase),
            ["describe_audio"] = this["MINIRP_DESCRIBE_AUDIO"].Length == 0 ? null : this["MINIRP_DESCRIBE_AUDIO"].Equals("yes", StringComparison.OrdinalIgnoreCase),
            ["thinking"] = this["DEEPSEEK_THINKING"] == "enabled",
            ["context_window"] = int.TryParse(this["DEEPSEEK_CONTEXT_WINDOW"], out var context) ? context : 128000,
            ["max_output"] = LegacyMaxOutput(),
            ["compact_at"] = int.TryParse(this["DEEPSEEK_COMPACT_AT"], out var threshold) ? threshold : 0,
            ["compact_at_percent"] = int.TryParse(this["DEEPSEEK_COMPACT_AT_PERCENT"], out var percent) ? percent : null,
            ["background_compaction"] = !this["DEEPSEEK_BACKGROUND_COMPACTION"].Equals("disabled", StringComparison.OrdinalIgnoreCase),
            ["background_compact_at_percent"] = int.TryParse(this["DEEPSEEK_BACKGROUND_COMPACT_AT_PERCENT"], out var start) ? start : 70,
            ["reasoning_effort"] = this["DEEPSEEK_REASONING_EFFORT"]
        },
        ["settings"] = new JsonObject
        {
            ["fetch_backend"] = this["MINIRP_FETCH_BACKEND"].Length > 0 ? this["MINIRP_FETCH_BACKEND"] : "api_then_local",
            ["browser_isolated_profile"] = true,
            ["search_provider"] = this["MINIRP_SEARCH_PROVIDER"].Length > 0 ? this["MINIRP_SEARCH_PROVIDER"].Trim().ToLowerInvariant() : "deepseek",
            ["fetch_provider"] = this["MINIRP_FETCH_PROVIDER"].Length > 0 ? this["MINIRP_FETCH_PROVIDER"].Trim().ToLowerInvariant() : "deepseek",
            ["_research_secret_storage"] = true,
            ["search_region"] = RegionInfo.CurrentRegion.TwoLetterISORegionName,
            ["search_url"] = MiniRP.Protocol.WebUrl.Parse("https://api.deepseek.com")!.ToJson()
        }
    };
}
