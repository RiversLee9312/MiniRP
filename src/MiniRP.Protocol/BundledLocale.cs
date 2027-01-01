namespace MiniRP.Protocol;

public static class BundledLocale
{
    // These language-only bundles contain text in one script. The Chinese bundles name both scripts explicitly.
    public static bool SupportsRequestedScript(string locale)
    {
        var parts = locale.ToLowerInvariant().Split('-', '_');
        var scriptIndex = 1;
        while (scriptIndex < parts.Length && parts[scriptIndex].Length == 3 && parts[scriptIndex].All(char.IsAsciiLetter))
            scriptIndex++;
        if (scriptIndex >= parts.Length || parts[scriptIndex].Length != 4 || !parts[scriptIndex].All(char.IsAsciiLetter)) return true;
        var script = parts[scriptIndex];
        return parts[0] switch
        {
            "bo" => script == "tibt",
            "km" => script == "khmr",
            "lo" => script == "laoo",
            "my" => script == "mymr",
            "ne" => script == "deva",
            "pa" => script == "guru",
            "sr" => script == "cyrl",
            "ug" => script == "arab",
            "zh" => script is "hans" or "hant",
            _ => true
        };
    }
}
