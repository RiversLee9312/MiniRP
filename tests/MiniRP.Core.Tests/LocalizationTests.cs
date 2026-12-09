using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class LocalizationTests
{
    private static readonly string Root = TestWorkspace.Root;
    private static readonly string Android = Path.Combine(Root, "apps", "android");
    private static readonly string Resources = Path.Combine(Android, "app", "src", "main", "res");

    private static string[] SupportedLocales()
    {
        var coverage = ReadJson(Path.Combine(Android, "locale-coverage.json"));
        Assert.AreEqual(50, coverage.GetInt32("total"));
        Assert.AreEqual("en-US", coverage.GetString("default"));
        string[] locales = ["en", .. coverage.GetArray("additional").Select(item => JsonValues.GetText(item))];
        Assert.HasCount(50, locales.Distinct(StringComparer.OrdinalIgnoreCase));
        return locales;
    }

    [TestMethod]
    public void FiftyAndroidLocalesMatchTheInventoryWithExactPlaceholderSignatures()
    {
        var localized = Directory.GetDirectories(Resources, "values-b+*")
            .ToDictionary(path => Path.GetFileName(path)["values-b+".Length..].Replace('+', '-'), StringComparer.OrdinalIgnoreCase);
        var expected = SupportedLocales();
        CollectionAssert.AreEquivalent(expected.Where(tag => tag != "en").ToArray(), localized.Keys.ToArray());
        foreach (var file in new[] { "strings.xml", "core_messages.xml" })
        {
            var source = ReadXml(Path.Combine(Resources, "values", file));
            foreach (var (locale, folder) in localized)
            {
                var translated = ReadXml(Path.Combine(folder, file));
                CollectionAssert.AreEquivalent(source.Keys.ToArray(), translated.Keys.ToArray(), locale + "/" + file);
                foreach (var (key, entry) in source)
                    CheckResource(entry, translated[key], locale + "/" + key);
            }
        }
    }

    [TestMethod]
    public void CoreToolAndDesktopCatalogsCoverTheSameFiftyLocales()
    {
        var locales = SupportedLocales();
        foreach (var file in new[] { "AgentToolNames", "AgentSkillNames", "ToolCardLabels" })
        {
            var catalog = AgentLanguage.ReadLabels(file);
            foreach (var (key, entry) in catalog)
            {
                var localized = file == "AgentToolNames" ? entry.GetObject("names") : entry!.AsObject();
                SameKeys(locales.Select(locale => locale.ToLowerInvariant()).ToArray(), localized, file + "/" + key);
                var signature = BracePlaceholder().Matches(localized.GetString("en")).Select(match => match.Value).Order().ToArray();
                foreach (var (locale, text) in localized)
                    CollectionAssert.AreEqual(signature, BracePlaceholder().Matches(JsonValues.GetText(text)).Select(match => match.Value).Order().ToArray(), locale + "/" + key);
            }
        }

        foreach (var catalog in new[] { Path.Combine(Root, "src", "MiniRP.Cli", "TerminalMessages.json"),
                     Path.Combine(Android, "genui", "date-picker-messages.json") })
        {
            var data = ReadJson(catalog);
            CollectionAssert.AreEquivalent(locales, data.Select(entry => entry.Key).ToArray(), Path.GetFileName(catalog));
            var keys = data.GetObject("en").Select(entry => entry.Key).ToArray();
            foreach (var (locale, entry) in data) SameKeys(keys, entry!.AsObject(), Path.GetFileName(catalog) + "/" + locale);
        }
    }

    [TestMethod]
    public void InterfaceErrorsPreserveDiagnosticsAndProvideStableMessageKeys()
    {
        var failure = new EngineCommand(new() { ["op"] = "resume_run" })
            .Failure(new InvalidOperationException("There is no interrupted run to resume."));
        Assert.AreEqual("core_error_no_run", failure.GetString("message_key"));
        Assert.AreEqual("There is no interrupted run to resume.", failure.GetString("message"));
        Assert.IsTrue(ReadXml(Path.Combine(Resources, "values", "core_messages.xml")).ContainsKey(failure.GetString("message_key")));
    }

    [TestMethod]
    public void BundledLabelsRespectExplicitScripts()
    {
        var labels = new JsonObject { ["en"] = "List", ["pa"] = "ਪੰਜਾਬੀ", ["sr"] = "Списак", ["zh-hans"] = "列表" };
        Assert.AreEqual("ਪੰਜਾਬੀ", AgentLanguage.Localized(labels, "pa-Guru-IN"));
        Assert.AreEqual("Списак", AgentLanguage.Localized(labels, "sr-Cyrl-RS"));
        Assert.AreEqual("List", AgentLanguage.Localized(labels, "pa-Arab-PK"));
        Assert.AreEqual("List", AgentLanguage.Localized(labels, "sr-Latn-RS"));
        Assert.AreEqual("List", AgentLanguage.Localized(labels, "zh-Latn"));
    }

    private static void CheckResource(XElement source, XElement translated, string location)
    {
        Assert.AreEqual(source.Name, translated.Name, location);
        if (source.Name == "plurals")
        {
            var entries = translated.Elements("item").ToDictionary(item => (string)item.Attribute("quantity")!);
            Assert.IsTrue(entries.ContainsKey("other"), location);
            var english = source.Elements("item").ToDictionary(item => (string)item.Attribute("quantity")!);
            foreach (var (category, text) in entries)
                CheckText((english.GetValueOrDefault(category) ?? english["other"]).Value, text.Value, location + "/" + category);
        }
        else CheckText(source.Value, translated.Value, location);
    }

    private static void CheckText(string expected, string actual, string location)
    {
        Assert.IsFalse(string.IsNullOrWhiteSpace(actual), location);
        CollectionAssert.AreEqual(Placeholders().Matches(expected).Select(match => match.Value).Order().ToArray(),
            Placeholders().Matches(actual).Select(match => match.Value).Order().ToArray(), location);
    }

    private static void SameKeys(string[] keys, JsonObject translated, string location)
    {
        CollectionAssert.AreEquivalent(keys, translated.Select(entry => entry.Key).ToArray(), location);
        foreach (var (_, text) in translated) Assert.IsFalse(string.IsNullOrWhiteSpace(JsonValues.GetText(text)), location);
    }

    private static JsonObject ReadJson(string file) => JsonValues.ParseObject(File.ReadAllText(file));

    private static Dictionary<string, XElement> ReadXml(string file) => XDocument.Load(file).Root!.Elements()
        .Where(element => element.Attribute("translatable")?.Value != "false")
        .ToDictionary(element => (string)element.Attribute("name")!);

    [GeneratedRegex(@"(?<!%)%\d+\$[ds]")]
    private static partial Regex Placeholders();

    [GeneratedRegex(@"\{[0-9]+\}")]
    private static partial Regex BracePlaceholder();
}
