namespace MiniRP.Core;

internal static class SkillNaming
{
    internal static bool Skill(string? name) => name is { Length: > 0 and <= 48 } &&
        char.IsAsciiLetterUpper(name[0]) && name.All(char.IsAsciiLetterOrDigit);

    internal static bool Type(string? name) => name is { Length: > 0 and <= 128 } &&
        char.IsAsciiLetterUpper(name[0]) && name.All(char.IsAsciiLetterOrDigit);

    internal static bool Field(string? name) => name is { Length: > 0 and <= 64 } &&
        char.IsAsciiLetterLower(name[0]) && name.All(char.IsAsciiLetterOrDigit) &&
        name is not ("then" or "constructor" or "prototype");

    internal static bool Member(string? name) => Field(name) && name!.Length <= 48 &&
        name is not ("hooks" or "activate" or "activateSkill");
}
