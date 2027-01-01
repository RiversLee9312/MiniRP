namespace MiniRP.Protocol;

public static class PluginPackageName
{
    public static bool IsValid(string? name) => name is { Length: > 0 and <= 150 } &&
        name[0] != '.' && name[^1] != '.' &&
        name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '.');
}
