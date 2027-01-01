using System.Text.Json.Nodes;
using static MiniRP.Core.Tests.SkillContractFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SkillTypeScopeTests
{
    private const string Package = "test.scopedtypes";

    private const string BoxType = Package + ".Producer.Box";
    private const string ConsumerLocal = Package + ".Consumer.Local";
    private const string ProducerLocal = Package + ".Producer.Local";
    private const string DetailType = Package + ".Details.Detail";
    private const string DetailsLocal = Package + ".Details.Local";
    private const string AssetEvent = "minirp.api.Assets.AssetChangedEvent";
    private const string AssetMetadata = "minirp.api.Assets.AssetMetadata";

    private static JsonObject Load(params (string Id, byte[] Library)[] libraries)
    {
        var assets = new Dictionary<string, PluginAsset>();
        var files = new Dictionary<string, byte[]>();
        var manifest = new JsonObject { ["packageName"] = Package, ["skills"] = new JsonArray(), ["assets"] = new JsonArray() };
        foreach (var (id, data) in libraries)
        {
            var path = id + ".library";
            files.Add(path, data);
            assets.Add(id, new(id, "file", "application/vnd.sqlite3", "public", path, "", false));
            manifest.GetArray("assets").Add(new JsonObject
            {
                ["id"] = id, ["type"] = "file", ["accessibility"] = "public", ["path"] = path
            });
            // SkillLibraries receives the normalized manifest after PluginManifestEncoding.Decode.
            manifest.GetArray("skills").Add($"minirp://assets/{Package}/{id}");
        }
        SkillLibraries.Load(manifest, assets, path => files[path]);
        return manifest.GetObject("actions").GetObject("contracts");
    }

    [TestMethod]
    public void NestedImportsAndGenericDefaultsUseTheirDeclaringSkillButArgumentsUseTheCaller()
    {
        var box = Alias(BoxType, $"{{ value:T, source:{ProducerLocal}, detail:{DetailType} }}");
        box["typeParameters"] = new JsonArray(new JsonObject
        {
            ["name"] = "T", ["desc"] = "Input type", ["default"] = ProducerLocal
        });
        var consumer = SkillDocumentation.Create(Metadata("Consumer", "Consume data."),
            [ActionRow("convert", "Convert input.", BoxType, ("input", $"{BoxType}<{ConsumerLocal}[]>"))],
            [HookRow("onChange", "Receive an update.", BoxType)],
            [Alias(ConsumerLocal, "string"), Alias(Package + ".Consumer.Detail", "string")], [Import(BoxType)]);
        var producer = SkillDocumentation.Create(Metadata("Producer", "Produce data."), [], [],
            [box, Alias(ProducerLocal, "number")], [Import(DetailType)]);
        var details = SkillDocumentation.Create(Metadata("Details", "Describe data."), [], [],
            [Alias(DetailType, $"{{ flag:{DetailsLocal} }}"), Alias(DetailsLocal, "boolean")]);
        foreach (var contracts in new[]
        {
            Load(("consumer", consumer), ("producer", producer), ("details", details)),
            Load(("details", details), ("producer", producer), ("consumer", consumer))
        })
        {
            var contract = contracts.GetObject("Consumer");
            var method = contract.GetObject("methods").GetObject("convert");
            var input = method.GetObject("parameters").GetObject("properties").GetObject("input").GetObject("properties");
            Assert.AreEqual("string", input.GetObject("value").GetObject("items").GetString("type"));
            Assert.AreEqual("number", input.GetObject("source").GetString("type"));
            Assert.AreEqual("boolean", input.GetObject("detail").GetObject("properties").GetObject("flag").GetString("type"));
            var result = method.GetObject("returns");
            Assert.AreEqual("number", result.GetObject("properties").GetObject("value").GetString("type"));
            Assert.IsTrue(JsonNode.DeepEquals(result, contract.GetObject("hooks").GetObject("onChange")["data"]));
        }
    }

    [TestMethod]
    public void FiniteAliasChainsAndRepeatedGenericArgumentsDoNotConsumeWireDepth()
    {
        const string prefix = Package + ".Layered.";
        const string envelope = prefix + "Envelope";
        const int layers = 24;
        var exported = Enumerable.Range(0, layers).Select(index =>
            Alias(prefix + "Layer" + index, index + 1 == layers ? "string" : prefix + "Layer" + (index + 1))).ToList();
        var box = Alias(envelope, "{ value:T }");
        box["typeParameters"] = new JsonArray(new JsonObject { ["name"] = "T", ["desc"] = "The envelope value." });
        exported.Add(box);
        var library = SkillDocumentation.Create(Metadata("Layered", "Resolve aliases."),
            [ActionRow("read", "Read a value.", prefix + "Layer0", ("item", $"{envelope}<{envelope}<number>>"))], [], exported);
        var method = Load(("layered", library)).GetObject("Layered").GetObject("methods").GetObject("read");
        var parameters = method.GetObject("parameters");
        var result = method.GetObject("returns");
        PluginRpc.Schema(parameters, 0);
        PluginRpc.Schema(result, 0);
        Assert.AreEqual("string", result.GetString("type"));
        var outer = parameters.GetObject("properties").GetObject("item");
        var inner = outer.GetObject("properties").GetObject("value");
        Assert.AreEqual("number", inner.GetObject("properties").GetObject("value").GetString("type"));
    }

    [TestMethod]
    public void SdkUuidRequiresItsCanonicalImportAndCompilesAsAString()
    {
        const string id = "minirp.api.CodeMode.UUID";
        byte[] Library(string result, params JsonObject[] imports) => SkillDocumentation.Create(
            Metadata("Identity", "Read an identifier."), [ActionRow("read", "Read an identifier.", result)], [], importedTypes: imports);
        Assert.ThrowsExactly<InvalidDataException>(() => Load(("identity", Library("UUID", Import(id)))));
        Assert.ThrowsExactly<InvalidDataException>(() => Load(("identity", Library(id))));
        var method = Load(("identity", Library(id, Import(id)))).GetObject("Identity").GetObject("methods").GetObject("read");
        Assert.AreEqual("string", method.GetObject("returns").GetString("type"));
        PluginRpc.Schema(method.GetObject("returns"), 0);
    }

    [TestMethod]
    public void PublicDeclarationsEnforceIdentifierCaseAndAsciiCharacters()
    {
        const string reportId = Package + ".Reports2.RoomReport2";
        static JsonObject Record(string fieldName, string method) => new()
        {
            ["id"] = reportId, ["kind"] = "interface", ["desc"] = "Room report.",
            ["fields"] = new JsonObject
            {
                [fieldName] = new JsonObject
                {
                    ["type"] = "string", ["desc"] = "Room title.", ["static"] = false, ["optional"] = false, ["readonly"] = true
                }
            },
            ["methods"] = new JsonObject
            {
                [method] = new JsonArray(JsonValues.ParseObject("""
                    {"static":false,"arguments":[],"result":{"type":"string","desc":"A title."},
                    "desc":"Read the title.","example":{"codemode":"report.getTitle()","plugin":"report.getTitle()"}}
                    """))
            }
        };

        byte[] Document(JsonObject[]? types = null, JsonObject[]? imports = null, string skill = "Reports2",
            string action = "readReport2", string hook = "reportReady2", string input = "roomId", string result = reportId) =>
            SkillDocumentation.Create(Metadata(skill, "Read reports."),
                [ActionRow(action, "Read a report.", result, (input, "string"))], [HookRow(hook, "Report ready.", reportId)],
                types ?? [Record("roomTitle2", "getTitle2")], imports);

        var valid = Load(("reports", Document()));
        Assert.IsTrue(valid.GetObject("Reports2").GetObject("methods").ContainsKey("readReport2"));

        var invalidIdentifiers = new Action[]
        {
            () => Document(types: [Alias(Package + ".Reports2.roomReport2", "string")]),
            () => Document(types: [Alias(Package + ".Reports2.Room_Report", "string")]),
            () => Document(imports: [Import(Package + ".Details.roomReport2")])
        };
        foreach (var invalid in invalidIdentifiers) Assert.ThrowsExactly<InvalidDataException>(invalid);

        var cases = new (Func<byte[]> Library, string Expected)[]
        {
            (() => Document(skill: "reports2"), "Skill name"),
            (() => Document(imports: [new JsonObject { ["id"] = DetailType, ["alias"] = "Detail" }]), "alias"),
            (() => Document(types: [Record("RoomTitle", "getTitle")]), "camelCase field"),
            (() => Document(types: [Record("roomTitle", "get_title")]), "camelCase method"),
            (() => Document(types: [Record("roomTitle", "[Symbol.asyncIterator]")]), "camelCase method"),
            (() => Document(action: "ReadReport"), "camelCase Action"),
            (() => Document(hook: "report_ready"), "camelCase Hook"),
            (() => Document(input: "room_é"), "argument"),
            (() => Document(result: "{RoomTitle:string}"), "data field")
        };
        foreach (var (library, expected) in cases)
        {
            var error = Assert.ThrowsExactly<InvalidDataException>(() => Load(("reports", library())));
            StringAssert.Contains(error.Message, expected);
        }
    }

    [TestMethod]
    public void AssetEventHookRequiresItsSdkImport()
    {
        var consumer = SkillDocumentation.Create(Metadata("Consumer", "Read an asset."), [],
            [HookRow("onChange", "Observe changes.", AssetEvent)]);
        var error = Assert.ThrowsExactly<InvalidDataException>(() => Load(("consumer", consumer)));
        StringAssert.Contains(error.Message, "AssetChangedEvent");
    }

    [TestMethod]
    public void ImportedSdkTypesRetainTheirOwnImportsDespiteLocalNamesakes()
    {
        var consumer = SkillDocumentation.Create(Metadata("Consumer", "Read an asset."),
            [ActionRow("inspect", "Read metadata.", AssetMetadata)],
            [HookRow("onChange", "Observe changes.", AssetEvent)], [Alias(Package + ".Consumer.EventUrl", "number")],
            [Import(AssetMetadata), Import(AssetEvent)]);
        var contract = Load(("consumer", consumer)).GetObject("Consumer");
        var result = contract.GetObject("methods").GetObject("inspect").GetObject("returns");
        var field = result.GetObject("properties").GetObject("changeEvent");
        Assert.AreEqual("typed-url", field.GetString("format"));
        Assert.AreEqual("hook", field.GetString("kind"));
        Assert.IsTrue(JsonNode.DeepEquals(PluginRpc.AssetChangedEventSchema, contract.GetObject("hooks").GetObject("onChange")["data"]));
    }

    [TestMethod]
    public void ImportCycleCannotResetTheExpansionBudget()
    {
        const string start = Package + ".Left.Start";
        const string next = Package + ".Right.Next";
        var left = SkillDocumentation.Create(Metadata("Left", "Left."),
            [ActionRow("read", "Read data.", start)], [],
            [Alias(start, next)], [Import(next)]);
        var right = SkillDocumentation.Create(Metadata("Right", "Right."), [], [],
            [Alias(next, start)], [Import(start)]);
        var error = Assert.ThrowsExactly<InvalidDataException>(() => Load(("left", left), ("right", right)));
        StringAssert.Contains(error.Message, "recursive");
    }
}
