namespace MiniRP.Core;

// A group label has no authority on its own. The issuer determines the trust boundary.
internal readonly record struct PrincipalGroup(string Issuer, string Name)
{
    internal static PrincipalGroup Host => new("host", "base");

    internal static PrincipalGroup Plugin(PluginPackage package) => package.BuiltIn ? Host :
        package.Signed ? SignedPlugin(package.Signer, package.GroupId) :
        throw new UnauthorizedAccessException("Unsigned packages have no trusted group.");

    internal static PrincipalGroup SignedPlugin(string signer, string group) => new("x509/" + signer.ToLowerInvariant(), group);

    internal static PrincipalGroup FromPreset(string preset, System.Text.Json.Nodes.JsonObject config) =>
        Preset(preset, config.ContainsKey("groupId") ? config.GetString("groupId") : null);

    internal static PrincipalGroup Preset(string preset, string? group) =>
        new("preset/" + WorkspaceIds.Require(preset), group is null ? preset : PluginPackage.GroupIdentifier(group));
}

internal readonly record struct PrincipalAccess(string Subject, PrincipalGroup Group)
{
    internal static PrincipalAccess Plugin(PluginPackage package) =>
        new(WorkspaceIds.Named("principal/plugin/" + package.StorageKey), PrincipalGroup.Plugin(package));

    internal static PrincipalAccess SignedPlugin(string package, string signer, string group) =>
        new(WorkspaceIds.Named("principal/plugin/" + package + "." + signer), PrincipalGroup.SignedPlugin(signer, group));

    internal bool Allows(string visibility, PrincipalAccess caller) => visibility switch
    {
        "public" => true,
        "private" => !string.IsNullOrEmpty(Subject) && Subject == caller.Subject,
        "protected" => !string.IsNullOrEmpty(Group.Issuer) && !string.IsNullOrEmpty(Group.Name) && Group == caller.Group,
        _ => false
    };
}
