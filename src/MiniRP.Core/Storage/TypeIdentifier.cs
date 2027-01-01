using MiniRP.Protocol;

namespace MiniRP.Core;

internal readonly record struct TypeIdentifier(string Package, string Skill, string Name)
{
    internal static TypeIdentifier Parse(string value) => TryParse(value, out var identifier)
        ? identifier
        : throw new InvalidDataException($"Invalid Type Identifier '{value}'. Expected package.PascalCaseSkill.PascalCaseType.");

    internal static bool TryParse(string value, out TypeIdentifier identifier)
    {
        identifier = default;
        var typeSeparator = value.LastIndexOf('.');
        if (typeSeparator <= 0) return false;
        var skillSeparator = value.LastIndexOf('.', typeSeparator - 1);
        if (skillSeparator <= 0) return false;
        var package = value[..skillSeparator];
        var skill = value[(skillSeparator + 1)..typeSeparator];
        var name = value[(typeSeparator + 1)..];
        if (!PluginPackageName.IsValid(package) || !SkillNaming.Skill(skill) || !SkillNaming.Type(name)) return false;
        identifier = new(package, skill, name);
        return true;
    }

    public override string ToString() => $"{Package}.{Skill}.{Name}";
}
