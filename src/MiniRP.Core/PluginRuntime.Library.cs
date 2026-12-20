using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal Func<Provider?>? EmbeddingProvider { get; init; }

    internal Task<JsonArray> Embed(string text, CancellationToken ct) =>
        ModelClient.Embed(port, EmbeddingProvider?.Invoke(), text, ct);

    // The retired title role is accepted only as an inert access-list entry for
    // existing signed manifests; AgentRoles cannot resolve it to a live identity.
    private static readonly string[] LibraryRoles = [.. PluginPackage.Agents, "copilot", "plugin", "model-help",
        "title", "media-description", "plugin-generation", "*"];

    internal static bool CanUseCoreLibrary(string library, string role, bool write = false) =>
        Allows(Base.Value.Manifest.GetObject("libraryAccess").GetObject(library), role, write);

    private static bool Allows(JsonObject access, string role, bool write)
    {
        var key = write ? "write" : "read";
        if (access[key] is not JsonArray roles) return !write;
        return roles.Any(item => JsonValues.GetText(item) is var value && (value == "*" || value == role));
    }

    internal static bool CanUseLibraryAsset(PluginPackage package, string id, string role, bool write = false) =>
        package.Manifest.GetArray("libraries").Where(library => library.GetString("asset") == id ||
            library.GetArray("entries").Any(entry => entry.GetString("asset") == id))
            .All(library => Allows(library.GetObject("access"), role, write) &&
                (!write || Allows(library.GetObject("access"), role, write: false)));

    internal static void ValidateLibraries(JsonObject manifest, bool signed, IReadOnlyDictionary<string, PluginAsset> assets)
    {
        if (!manifest.ContainsKey("libraries")) return;
        if (!signed || manifest["libraries"] is not JsonArray libraries || libraries.Count > 16)
            throw new InvalidDataException("Declare up to 16 libraries in a signed manifest.");
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            if (!declared.Add(library.GetString("asset")) || !PublicAsset(library.GetString("asset")) ||
                library.GetString("title").Length is 0 or > 120 ||
                library?["entries"] is not JsonArray entries || entries.Count is 0 or > 128)
                throw new InvalidDataException("Each library needs a unique public index Asset, a title, and 1 to 128 entries.");
            if (library is JsonObject declaration && declaration.ContainsKey("access"))
            {
                if (library["access"] is not JsonObject access || access.Any(field => field.Key is not ("read" or "write") ||
                    field.Value is not JsonArray roles || roles.Count > LibraryRoles.Length ||
                    roles.Any(role => !LibraryRoles.Contains(JsonValues.GetText(role), StringComparer.Ordinal)) ||
                    roles.Select(role => JsonValues.GetText(role)).Distinct(StringComparer.Ordinal).Count() != roles.Count))
                    throw new InvalidDataException("Library access must declare read and write lists of Agent roles.");
            }
            var documents = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
                if (!documents.Add(entry.GetString("asset")) || !PublicAsset(entry.GetString("asset")) ||
                    entry.GetString("title").Length is 0 or > 120 || entry.GetString("description").Length > 500)
                    throw new InvalidDataException("A library entry needs a unique public Asset and a title.");
        }
        bool PublicAsset(string id) => assets.TryGetValue(id, out var asset) && asset.Accessibility == "public";
    }

    internal IEnumerable<(PluginPackage Package, JsonNode? Declaration)> Libraries(string preset)
    {
        foreach (var package in catalog.Current)
            if (Available(package, preset))
                foreach (var library in package.Manifest.GetArray("libraries"))
                    yield return (package, library);
    }

    internal static string LibraryAssetUrl(PluginPackage package, string id) => AssetUrl(package, id);
}
