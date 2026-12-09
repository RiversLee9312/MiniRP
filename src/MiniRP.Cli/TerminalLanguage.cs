using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Resources;
using MiniRP.Protocol;
using Terminal.Gui.ViewBase;

namespace MiniRP.Cli;

internal sealed partial class TerminalLanguage
{
    private const string Default = "en";
    private static readonly ResourceManager Resources = new("MiniRP.Cli.TerminalText", typeof(TerminalLanguage).Assembly);
    private static readonly Lazy<Dictionary<string, string>> Tags = new(() =>
        Resources.GetString("terminal_supported_locales", CultureInfo.InvariantCulture)!
            .Split(',').ToDictionary(tag => tag, StringComparer.OrdinalIgnoreCase));
    private readonly string hostLocale;
    private string locale;

    public TerminalLanguage(string preference, string? hostLocale = null)
    {
        this.hostLocale = hostLocale ?? CultureInfo.CurrentUICulture.Name;
        locale = Resolve(preference) ?? Resolve(this.hostLocale) ?? Default;
    }

    public string Locale => Volatile.Read(ref locale);
    public CultureInfo Culture => CultureInfo.GetCultureInfo(Locale);
    public bool RightToLeft => Culture.TextInfo.IsRightToLeft;
    public Alignment TextAlignment => RightToLeft ? Alignment.End : Alignment.Start;
    public Alignment ButtonAlignment => RightToLeft ? Alignment.Start : Alignment.End;
    public static IEnumerable<string> Available => Tags.Value.Values.Order(StringComparer.Ordinal);

    public void Select(string preference) =>
        Volatile.Write(ref locale, Resolve(preference) ?? Resolve(hostLocale) ?? Default);

    public string Text(string key, params object?[] values) => Find(key, values) ?? key;

    public string Error(JsonObject error, string field = "message")
    {
        var key = error.GetString("message_key");
        var diagnostic = error.GetString(field, error.GetString("error"));
        var message = Find(key, error.GetArray("message_args")
            .Select(argument => argument is JsonValue value && value.TryGetValue<long>(out var number)
                ? (object)number : JsonValues.GetText(argument)).ToArray());
        if (message is null) return diagnostic.Length > 0 ? diagnostic : Text("error");
        return key == "core_error_operation" && diagnostic.Length > 0 ? LabelValue(message, diagnostic) : message;
    }

    public string LabelValue(string label, string value)
    {
        if (value.Length == 0) return label;
        return label + " · " + Isolate(value, RightToLeft);
    }

    internal string? Find(string key, params object?[] values)
    {
        var culture = Culture;
        var template = Resources.GetString(key, culture);
        if (template is null || values.Length == 0) return template;
        return Placeholders().Replace(template, match =>
        {
            if (match.Value == "%%") return "%";
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - 1;
            if (index < 0 || index >= values.Length) return match.Value;
            return Isolate(Convert.ToString(values[index], culture) ?? "", culture.TextInfo.IsRightToLeft);
        });
    }

    private static string Isolate(string value, bool enabled) => enabled ? "\u2068" + value + "\u2069" : value;

    // Locale folder names are also the available language list, so new supported locales need no desktop registration.
    internal static string? Resolve(string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;
        var candidate = requested.Replace('_', '-');
        var tags = Tags.Value;
        if (tags.TryGetValue(candidate, out var found)) return found;
        if (!BundledLocale.SupportsRequestedScript(candidate)) return null;
        try
        {
            for (var culture = CultureInfo.GetCultureInfo(candidate); culture.Name.Length > 0; culture = culture.Parent)
                if (tags.TryGetValue(culture.Name, out found)) return found;
        }
        catch (CultureNotFoundException) { return null; }
        var original = requested.Replace('_', '-');
        var parts = original.ToLowerInvariant().Split('-');
        return parts[0] switch
        {
            "zh" => parts.Skip(1).FirstOrDefault(part => part.Length == 4 && part.All(char.IsAsciiLetter)) switch
            {
                "hant" => "zh-Hant",
                "hans" => "zh-Hans",
                _ => parts.Skip(1).FirstOrDefault(part => part.Length == 2) is "tw" or "hk" or "mo" ? "zh-Hant" : "zh-Hans"
            },
            "pt" => "pt-BR",
            "iw" => "he",
            "in" => "id",
            "tl" => "fil",
            "no" => "nb",
            _ => null
        };
    }

    [GeneratedRegex(@"%([1-9][0-9]*)\$[sd]|%%", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Placeholders();
}
