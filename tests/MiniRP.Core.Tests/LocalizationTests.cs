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

    internal static string[] SupportedLocales()
    {
        var coverage = ReadJson(Path.Combine(Android, "locale-coverage.json"));
        Assert.AreEqual("en-US", coverage.GetString("default"));
        string[] locales = ["en", .. coverage.GetArray("additional").Select(item => JsonValues.GetText(item))];
        Assert.HasCount(coverage.GetInt32("total"), locales);
        Assert.HasCount(locales.Length, locales.Distinct(StringComparer.OrdinalIgnoreCase));
        CollectionAssert.IsSubsetOf(new[] { "ug", "ne", "lo", "bo", "my", "km" }, locales);
        return locales;
    }

    private static string AndroidResourceLocale(string path) =>
        Path.GetFileName(path)["values-b+".Length..].Replace('+', '-') switch
        {
            // Android resources use legacy qualifiers for these languages.
            "iw" => "he",
            "in" => "id",
            var locale => locale
        };

    [TestMethod]
    public void AndroidLocalesMatchTheInventoryWithExactPlaceholderSignatures()
    {
        var localized = Directory.GetDirectories(Resources, "values-b+*")
            .ToDictionary(AndroidResourceLocale, StringComparer.OrdinalIgnoreCase);
        var expected = SupportedLocales();
        CollectionAssert.AreEquivalent(expected.Where(tag => tag != "en").ToArray(), localized.Keys.ToArray());
        foreach (var file in new[] { "strings.xml", "core_messages.xml", "first_run.xml" })
        {
            var source = ReadXml(Path.Combine(Resources, "values", file));
            XNamespace tools = "http://schemas.android.com/tools";
            var required = source.Where(pair => (string?)pair.Value.Attribute(tools + "ignore") != "MissingTranslation")
                .Select(pair => pair.Key).ToArray();
            foreach (var (locale, folder) in localized)
            {
                var translated = ReadXml(Path.Combine(folder, file));
                CollectionAssert.IsSubsetOf(required, translated.Keys.ToArray(), locale + "/" + file);
                CollectionAssert.IsSubsetOf(translated.Keys.ToArray(), source.Keys.ToArray(), locale + "/" + file);
                foreach (var (key, entry) in translated)
                    CheckResource(source[key], entry, locale + "/" + key);
            }
        }
    }

    [TestMethod]
    public void CoreAndGeneratedUiCatalogsCoverEverySupportedLocale()
    {
        var locales = SupportedLocales();
        foreach (var file in new[] { "AgentToolNames", "AgentSkillNames", "ToolCardLabels", "ConversationLabels" })
        {
            var catalog = AgentLanguage.ReadLabels(file);
            foreach (var (key, entry) in catalog)
            {
                var localized = file == "AgentToolNames" ? entry.GetObject("names") : entry!.AsObject();
                SameKeys(locales.Select(locale => locale.ToLowerInvariant()).ToArray(), localized, file + "/" + key);
                var signature = Placeholders().Matches(localized.GetString("en")).Select(match => match.Value).Order().ToArray();
                foreach (var (locale, text) in localized)
                    CollectionAssert.AreEqual(signature, Placeholders().Matches(JsonValues.GetText(text)).Select(match => match.Value).Order().ToArray(), locale + "/" + key);
            }
        }

        var catalogPath = Path.Combine(Android, "genui", "date-picker-messages.json");
        var data = ReadJson(catalogPath);
        CollectionAssert.AreEquivalent(locales, data.Select(entry => entry.Key).ToArray(), Path.GetFileName(catalogPath));
        var keys = data.GetObject("en").Select(entry => entry.Key).ToArray();
        foreach (var (locale, entry) in data) SameKeys(keys, entry!.AsObject(), Path.GetFileName(catalogPath) + "/" + locale);
    }

    [TestMethod]
    [DataRow("en-US", "Branch of Aurora")]
    [DataRow("zh-CN", "分支·Aurora")]
    [DataRow("zh-TW", "分支·Aurora")]
    [DataRow("ja-JP", "Auroraからの分岐")]
    [DataRow("ug-Arab-CN", "\u2068Aurora\u2069 نىڭ تارمىقى")]
    [DataRow("ne-Deva-NP", "Aurora को शाखा")]
    [DataRow("lo-Laoo-LA", "ສາຂາຈາກ Aurora")]
    [DataRow("bo-Tibt-CN", "Aurora ཡི་ཡན་ལག")]
    [DataRow("my-Mymr-MM", "Aurora မှ ခွဲထွက်စကားဝိုင်း")]
    [DataRow("km-Khmr-KH", "សាខាពី Aurora")]
    public void BranchTitleUsesTheLocaleAtCreation(string locale, string expected) =>
        Assert.AreEqual(expected, ConversationTitle.Branch("Aurora", locale));

    [TestMethod]
    public void BranchFallbackAndMixedDirectionsRemainLocalized()
    {
        Assert.AreEqual("分支·新建房间", ConversationTitle.Branch("", "zh-CN", ensemble: true));
        Assert.AreEqual("Branch of \u2068שלום (2)\u2069", ConversationTitle.Branch("שלום (2)", "en"));
        Assert.AreEqual("\u2068Aurora (2)\u2069 کی شاخ", ConversationTitle.Branch("Aurora (2)", "ur"));
        Assert.AreEqual("容器文件系统", AgentLanguage.SkillName("ContainerFS", "zh-CN"));
        Assert.AreEqual("Agent templates", AgentLanguage.SkillName("Agents", "en"));
        Assert.AreEqual("库", AgentLanguage.SkillName("Library", "zh-CN"));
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

    [TestMethod]
    [DataRow("ug-Latn", "ug-Arab-CN")]
    [DataRow("ne-Latn", "ne-Deva-NP")]
    [DataRow("lo-Latn", "lo-Laoo-LA")]
    [DataRow("bo-Latn", "bo-Tibt-CN")]
    [DataRow("my-Latn", "my-Mymr-MM")]
    [DataRow("km-Latn", "km-Khmr-KH")]
    public void ToolCardsFallBackWhenTheRequestedWritingSystemIsUnavailable(string unsupported, string supported)
    {
        Assert.AreEqual(BuiltInToolCards.Title("configure_date", "en"), BuiltInToolCards.Title("configure_date", unsupported));
        Assert.AreNotEqual(BuiltInToolCards.Title("configure_date", "en"), BuiltInToolCards.Title("configure_date", supported));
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

    [GeneratedRegex(@"(?<!%)%\d+\$[ds]|\{[0-9]+\}")]
    private static partial Regex Placeholders();
}
