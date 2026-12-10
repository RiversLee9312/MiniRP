using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginPresentationFlowTests
{
    [TestMethod]
    public async Task NativePresetToolTitlesAndCardsFollowTheUiLocaleOnLiveAndLegacyTraces()
    {
        var root = NewRoot();
        string preset;
        var names = new[] { "configure_date", "set_value" };
        var titles = new Dictionary<string, string>();
        await using (var engine = new Engine(root))
        using (var scripts = new PluginScripts())
        {
            Configure(engine);
            preset = engine.Workspace.PresetId;
            engine.Dispatch(new() { ["op"] = "plugin_locale", ["locale"] = "zh-Hans" });
            await Until(engine, "plugin_settings", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["locale"] = "en-US",
                ["preset"] = preset, ["text"] = "Set the calendar and preset name." });
            var first = await NextModel(engine, scripts);
            Assert.IsTrue(Offers(first, names[0]) && Offers(first, names[1]));
            var events = new List<JsonObject>();
            ReplyTool(engine, first, names[0], new() { ["mode"] = "plugin", ["initial_date"] = "2042-07-03" });
            var second = await NextModel(engine, scripts, events.Add);
            ReplyTool(engine, second, names[1], new() { ["path"] = "name", ["value"] = "Station fixture" });
            var third = await NextModel(engine, scripts, events.Add);
            foreach (var name in names)
            {
                var start = events.Single(item => item.GetString("kind") == "tool_start" && item.GetString("name") == name);
                var end = events.Single(item => item.GetString("kind") == "tool_end" && item.GetString("name") == name);
                var title = start.GetString("tool_title");
                Assert.IsTrue(title.Length > 0 && title != name);
                Assert.AreEqual(title, end.GetString("tool_title"));
                Assert.IsFalse(string.IsNullOrWhiteSpace(start.GetString("skill_title")));
                Assert.IsFalse(string.IsNullOrWhiteSpace(start.GetObject("tool_arguments_ui").GetString("program")));
                Assert.IsFalse(string.IsNullOrWhiteSpace(end.GetObject("tool_result_ui").GetString("program")));
                if (name == "configure_date")
                {
                    var rows = start.GetObject("tool_arguments_ui").GetObject("state").GetArray("rows");
                    Assert.IsTrue(rows.Any(row => row.GetString("value") == "由插件管理"));
                    Assert.IsTrue(rows.Any(row => row.GetString("value") == "2042-07-03"));
                    Assert.AreEqual("更改已暂存", end.GetObject("tool_result_ui").GetObject("state").GetString("status"));
                }
                Assert.IsFalse(start.ContainsKey(ToolTrace.Source));
                Assert.IsFalse(end.ContainsKey(ToolTrace.ResultPlain));
                titles.Add(start.GetString("block"), title);
            }
            var model = JsonValues.ParseObject(third.GetString("body"));
            Assert.IsFalse(model.GetArray("tools").Any(item => item.GetObject("function").ContainsKey("title")));
            Assert.IsTrue(model.GetArray("messages").Any(item => item.GetString("role") == "tool" &&
                JsonValues.ParseObject(item.GetString("content")).GetBoolean("staged")));
            Reply(engine, third, "Preset updated.");
            await Until(engine, "completed", scripts);
            engine.Dispatch(new() { ["op"] = "plugin_locale", ["locale"] = "en" });
            var refreshed = new Dictionary<string, JsonObject>();
            while (refreshed.Count < titles.Count)
                await Until(engine, "tool_trace_update", scripts, item =>
                {
                    var id = item.GetString("block");
                    if (item.GetString("kind") == "tool_trace_update" && titles.ContainsKey(id)) refreshed[id] = item;
                });
            foreach (var (id, item) in refreshed)
            {
                Assert.AreEqual(preset, item.GetString("preset"));
                Assert.AreNotEqual(titles[id], item.GetString("tool_title"));
                Assert.IsFalse(string.IsNullOrWhiteSpace(item.GetObject("tool_arguments_ui").GetString("program")));
            }
        }

        var file = Path.Combine(SessionFiles.PresetDirectory(root, preset), "blocks.json");
        var saved = (JsonArray)JsonNode.Parse(File.ReadAllText(file))!;
        foreach (var block in saved.OfType<JsonObject>().Where(item => names.Contains(item.GetString("tool"))))
        {
            Assert.IsTrue(block.ContainsKey(ToolTrace.Source));
            Assert.IsFalse(block.ContainsKey("tool_arguments_ui"));
            Assert.IsFalse(block.ContainsKey("tool_title"));
            block.Remove(ToolTrace.Source);
        }
        AtomicFile.Write(file, JsonValues.Serialize(saved));
        await using var reopened = new Engine(root);
        using var reopenedScripts = new PluginScripts();
        reopened.Dispatch(new() { ["op"] = "plugin_locale", ["locale"] = "zh-Hans" });
        await Until(reopened, "plugin_settings", reopenedScripts);
        reopened.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
        var snapshot = await Until(reopened, "preset_opened", reopenedScripts);
        foreach (var block in snapshot.GetArray("blocks").Where(item => names.Contains(item.GetString("tool"))))
        {
            Assert.AreEqual(titles[block.GetString("id")], block.GetString("tool_title"));
            Assert.IsFalse(string.IsNullOrWhiteSpace(block.GetObject("tool_result_ui").GetString("program")));
        }
        Assert.HasCount(2, snapshot.GetArray("blocks").Where(item => names.Contains(item.GetString("tool"))));
    }

    [TestMethod]
    public async Task ToolTracePresentationRequiresAnOfferedToolAndAvailableSignedCard()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "trace-display", signer, """
            {"id":"trace-display","packageName":"test.trace_display","name":"Trace display","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"check":"check"}},"cards":[
               {"id":"display","title":"Review","labels":{"count":"Count"},"program":"root = Col([Text($labels.count), Text(\"contact@example.invalid\"), Text(@Format(@Count($data.items)))])\n$data = null"}],
             "skills":[{"name":"fixture","title":"Fixture","description":"Check the data.","agents":["chat"],"tools":[
               {"name":"check","title":"Check fixture","description":"Check a fixture.","handler":"minirp://actions/test.trace_display/hooks/check",
                "parameters":{"type":"object"},"presentation":{"arguments":"display","result":"display"}}]}],
             "i18n":{"locales":{"fr":{"/cards/0/title":"Vérification","/cards/0/labels/count":"Nombre",
               "/skills/0/title":"Exemple","/skills/0/tools/0/title":"Vérifier l’exemple"}}}}
            """, "globalThis.handlers = { check() { return true; } };");
        await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
        runtime.Load();
        var preset = WorkspaceIds.New();
        var environment = new JsonObject { ["preset"] = preset, ["locale"] = "fr" };
        var package = runtime.Install(archive, inspect: false, initialScope: PluginScope.Include(preset));
        const string tool = "plugin_trace-display_check";
        var skills = runtime.Skills("chat", environment).Where(skill => skill.Name == "trace-display-fixture").ToArray();
        Assert.IsNull(new AgentSkill.Turn(skills).Presentation(tool, ToolPresentation.Arguments, "{}"));
        var turn = new AgentSkill.Turn(skills, ["trace-display-fixture"]);
        var definition = turn.Definitions().Single().GetObject("function");
        Assert.IsFalse(definition.ContainsKey("presentation"));
        Assert.IsFalse(definition.ContainsKey("title"));
        Assert.IsNull(new AgentSkill.Turn(skills).TraceSource(tool));
        var origin = turn.TraceSource(tool)!;
        var labels = runtime.ReadToolTraceLabels(origin, preset, tool, "chat", "fr");
        Assert.AreEqual("Vérifier l’exemple", labels?.Title);
        Assert.AreEqual("Exemple", labels?.SkillTitle);
        Assert.IsNull(runtime.ReadToolTraceLabels(origin, preset, tool, "env", "fr"));
        Assert.IsNull(runtime.ReadToolTraceLabels(origin, WorkspaceIds.New(), tool, "chat", "fr"));
        var forged = (JsonObject)origin.DeepClone();
        forged["signer"] = "another-signer";
        Assert.IsNull(runtime.ReadToolTraceLabels(forged, preset, tool, "chat", "fr"));
        const string raw = "{\"items\":[1,2]}";
        var presentation = turn.Presentation(tool, ToolPresentation.Arguments, raw)!;
        Assert.AreEqual("Vérification", presentation.Display.GetString("title"));
        Assert.AreEqual("Vérification", presentation.Display.GetObject("state").GetString("title"));
        Assert.AreEqual("fr", presentation.Display.GetObject("state").GetString("locale"));
        Assert.AreEqual("Nombre", presentation.Display.GetObject("state").GetObject("labels").GetString("count"));
        Assert.AreEqual(2, presentation.Display.GetObject("state").GetObject("data").GetArray("items").Count);
        Assert.AreEqual("Review", runtime.ReadToolPresentation(presentation.Reference, preset, tool, ToolPresentation.Arguments, raw, "en").GetString("title"));
        Assert.IsNull(runtime.ReadToolPresentation(presentation.Reference, WorkspaceIds.New(), tool, ToolPresentation.Arguments, raw, "en"));
        Assert.IsNull(runtime.ReadToolPresentation(presentation.Reference, preset, "other_tool", ToolPresentation.Arguments, raw, "en"));
        Assert.IsNull(runtime.ReadToolPresentation(presentation.Reference, preset, tool, ToolPresentation.Arguments, raw, "en", "env"));
        Assert.IsNull(turn.Presentation(tool, ToolPresentation.Result, "{\"error\":\"raw fallback\"}"));
        var text = turn.Presentation(tool, ToolPresentation.Result, "123", plain: true)!;
        var data = (JsonValue)text.Display.GetObject("state")["data"]!;
        Assert.IsTrue(data.TryGetValue<string>(out var preserved));
        Assert.AreEqual("123", preserved);
        runtime.SetEnabled(package.Id, false, environment);
        Assert.IsNull(turn.Presentation(tool, ToolPresentation.Arguments, raw));
        Assert.IsNull(runtime.ReadToolPresentation(presentation.Reference, preset, tool, ToolPresentation.Arguments, raw, "en"));
        Assert.IsNull(runtime.ReadToolTraceLabels(origin, preset, tool, "chat", "fr"));

        foreach (var (role, skill, docs) in new[] { ("preset", "preset-docs", "preset_docs"), ("plugin", "plugin-docs", "plugin_docs") })
        {
            var builtIn = new AgentSkill.Turn(runtime.Skills(role, environment, builtInOnly: true), ["base-" + skill]);
            Assert.IsTrue(builtIn.IsActive("library"));
            Assert.IsNotNull(builtIn.Presentation("read_manual", ToolPresentation.Arguments, "{}"));
            Assert.IsFalse(builtIn.Offers("plugin_base_" + docs));
            var legacy = runtime.LegacyBuiltInToolTrace(preset, "plugin_base_" + docs, role, plain: false);
            Assert.IsNotNull(legacy?.Arguments);
            Assert.IsFalse(string.IsNullOrWhiteSpace(runtime.ReadToolTraceLabels(legacy!.Value.Origin, preset,
                "plugin_base_" + docs, role, "en")?.Title));
            Assert.IsNull(runtime.LegacyBuiltInToolTrace(preset, "plugin_base_" + docs, "chat", plain: false));
        }
    }

    [TestMethod]
    [DataRow("arguments", "missing", "root = Text(\"fixture\")", false)]
    [DataRow("handler", "display", "root = Text(\"fixture\")", false)]
    [DataRow("result", "display", "root = Text(\"fixture\")", true)]
    [DataRow("result", "display", "root = Col([Button(\"Ignore\", @OpenUrl(\"https://fixture.invalid\"))])", false)]
    [DataRow("result", "display", "root = Col([Button(\"Ignore\", Action([@Set($data, null)]))])", false)]
    public void ToolTracePresentationRejectsUnrecognizedOrInteractiveReferences(string phase, string id, string program, bool stateBound)
    {
        var card = new JsonObject { ["id"] = "display", ["program"] = program };
        if (stateBound) card["state"] = "saved";
        var tool = new JsonObject { ["presentation"] = new JsonObject { [phase] = id } };
        var manifest = new JsonObject { ["cards"] = new JsonArray(card),
            ["skills"] = new JsonArray(new JsonObject { ["tools"] = new JsonArray(tool) }) };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRuntime.ValidateToolPresentations(manifest, signed: true));
    }

    [TestMethod]
    public async Task ManifestTranslationsStayInDisplayAndModelText()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "localized", signer, """
            {"id":"localized","packageName":"test.localized","name":"Source package","description":"Source description",
             "apiVersion":2,"entry":"index.js","permissions":["settings"],"actions":{"handlers":{"run":"run"}},
             "attachments":[{"id":"sample","name":"Source attachment","description":"Attachment details",
                "mimeTypes":["text/plain"],"handler":"minirp://actions/test.localized/hooks/run"}],
             "stateEntries":[{"key":"state","scope":"session","initial":{"title":"State value"},"description":"Source state"}],
             "cards":[{"id":"sample","title":"Source card","program":"root = Col([Text(\"Fixture\")])"}],
             "skills":[{"name":"sample","title":"Source skill","description":"Source skill description","agents":["chat"],
               "instructions":"Source instructions","stateEntries":["state"],"cards":["sample"],"tools":[
               {"name":"run","description":"Source tool","handler":"minirp://actions/test.localized/hooks/run",
                "parameters":{"type":"object","properties":{"key~/value":{"type":"string","description":"Source argument",
                    "enum":["fixed"]}},"required":["key~/value"]}}]}],
             "settings":[{"key":"page","type":"page","title":"Source page","items":[
               {"key":"group","type":"group","title":"Source group","items":[
                 {"key":"choice","type":"choice","title":"Source choice","titles":{"zh-Hans":"Legacy choice"},"default":"safe",
                  "options":[{"value":"safe","title":"Source option"}]},
                 {"key":"markdown","type":"markdown","markdown":"Source Markdown"}]}]}],
             "i18n":{"defaultLocale":"en-GB","locales":{
               "en":{"/description":"Default description"},
               "zh-Hans":{"/name":"简体扩展","/attachments/0/name":"本地附件","/settings/0/title":"页面",
                 "/skills/0/title":"工具技能","/skills/0/instructions":"本地说明","/skills/0/tools/0/description":"工具说明",
                 "/skills/0/tools/0/parameters/properties/key~0~1value/description":"参数说明",
                 "/stateEntries/0/description":"状态说明","/cards/0/title":"本地卡片",
                 "/settings/0/items/0/items/0/title":"本地选项","/settings/0/items/0/items/0/options/0/title":"保留值",
                 "/settings/0/items/0/items/1/markdown":"本地内容"},
               "zh-Hans-CN":{"/name":"具体扩展","/skills/0/description":"具体技能"}}}}
            """, "globalThis.handlers = { run() { return true; } };");
        await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
        runtime.Load();
        var package = runtime.Install(archive, inspect: false);
        const string locale = "ZH-Hans-CN-u-ca-gregory";
        var display = runtime.List(locale).Single(item => item.GetString("id") == package.Id);
        Assert.AreEqual("具体扩展", display.GetString("name"));
        Assert.AreEqual("Default description", display.GetString("description"));
        Assert.AreEqual("test.localized", display.GetString("packageName"));
        Assert.AreEqual("settings", JsonValues.GetText(display.GetArray("permissions")[0]));
        var attachment = display.GetArray("attachments")[0];
        Assert.AreEqual("本地附件", attachment.GetString("name"));
        Assert.AreEqual("Attachment details", attachment.GetString("description"));
        Assert.AreEqual("minirp://actions/test.localized/hooks/run", attachment.GetString("handler"));
        Assert.AreEqual("Source package", runtime.Descriptor(package, "it").GetString("name"));
        var page = runtime.Page(package.Id, "page", "", locale);
        Assert.AreEqual("页面", page.GetString("localizedTitle"));
        var items = page.GetArray("items")[0].GetArray("items");
        Assert.AreEqual("本地选项", items[0].GetString("localizedTitle"));
        Assert.AreEqual("Legacy choice", items[0].GetObject("titles").GetString("zh-Hans"));
        Assert.AreEqual("safe", items[0].GetString("value"));
        var option = items[0].GetArray("options")[0];
        Assert.AreEqual("保留值", option.GetString("localizedTitle"));
        Assert.AreEqual("safe", option.GetString("value"));
        Assert.AreEqual("本地内容", items[1].GetString("localizedMarkdown"));

        JsonObject? card = null;
        var agent = runtime.Skills("chat", new() { ["locale"] = locale }, showCard: value => card = value);
        var turn = new AgentSkill.Turn(agent, ["localized-sample"]);
        StringAssert.Contains(turn.Prompt, "具体技能");
        StringAssert.Contains(turn.Prompt, "本地说明");
        var tools = turn.Definitions().Select(item => item.GetObject("function")).ToArray();
        var tool = tools.Single(item => item.GetString("name") == "plugin_localized_run");
        Assert.AreEqual("工具说明", tool.GetString("description"));
        var parameter = tool.GetObject("parameters").GetObject("properties").GetObject("key~/value");
        Assert.AreEqual("参数说明", parameter.GetString("description"));
        Assert.AreEqual("fixed", JsonValues.GetText(parameter.GetArray("enum")[0]));
        StringAssert.Contains(tools.Single(item => item.GetString("name") == "plugin_localized_sample-state").GetString("description"), "状态说明");
        await turn.Invoke("plugin_localized_sample-card", new() { ["id"] = "sample" }, default);
        Assert.IsNotNull(card);
        Assert.AreEqual("本地卡片", card.GetString("open_ui_title"));
        Assert.AreEqual("root = Col([Text(\"Fixture\")])", card.GetString("open_ui"));
        Assert.AreEqual("Source card", runtime.ReadCard(card.GetObject("plugin_card"), "it").GetString("open_ui_title"));
        Assert.AreEqual("Source package", package.Manifest.GetString("name"));
        CollectionAssert.AreEqual(File.ReadAllBytes(archive), File.ReadAllBytes(runtime.ExportablePlugin(package.Id)));
    }

    [TestMethod]
    [DataRow("/id")]
    [DataRow("/permissions/0")]
    [DataRow("/settings/0/url")]
    [DataRow("/settings/0/options/0/value")]
    [DataRow("/settings/00/title")]
    [DataRow("/settings/-/title")]
    [DataRow("/settings/0/title~2")]
    [DataRow("/skills/0/name")]
    [DataRow("/skills/0/tools/0/parameters/enum/0/description")]
    [DataRow("/skills/0/tools/0/parameters/properties/missing/description")]
    [DataRow("/cards/0/program")]
    [DataRow("/stateEntries/0/initial/title")]
    [DataRow("/i18n/locales/en/~1name")]
    [DataRow("/__proto__/title")]
    public void ManifestTranslationsRejectPointersOutsideDeclaredText(string pointer)
    {
        var manifest = JsonValues.ParseObject("""
            {"id":"fixed","name":"Source","permissions":["settings"],"settings":[{"title":"Label","url":"fixed",
                "options":[{"value":"fixed","title":"Option"}]}],"skills":[{"name":"fixed","tools":[{"parameters":
                {"enum":[{"description":"Fixed enum payload"}]}}]}],
             "cards":[{"program":"fixed"}],"stateEntries":[{"initial":{"title":"fixed"}}]}
            """);
        manifest["i18n"] = new JsonObject { ["locales"] = new JsonObject { ["en"] = new JsonObject { [pointer] = "Change" } } };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginManifestLocalization.Read(manifest));
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"locales\":{}}")]
    [DataRow("{\"defaultLocale\":null,\"locales\":{\"en\":{\"/name\":\"Value\"}}}")]
    [DataRow("{\"locales\":{\"en_US\":{\"/name\":\"Value\"}}}")]
    [DataRow("{\"locales\":{\"en-x\":{\"/name\":\"Value\"}}}")]
    [DataRow("{\"locales\":{\"en-u-ca-u-nu\":{\"/name\":\"Value\"}}}")]
    [DataRow("{\"locales\":{\"en-1901-1901\":{\"/name\":\"Value\"}}}")]
    [DataRow("{\"locales\":{\"en\":{\"/name\":null}}}")]
    [DataRow("{\"locales\":{\"en\":{\"/name\":\"  \"}}}")]
    [DataRow("{\"locales\":{\"en\":{\"/name\":\"One\"},\"EN\":{\"/name\":\"Two\"}}}")]
    public void ManifestTranslationsRejectMalformedLocalesAndValues(string section)
    {
        var manifest = new JsonObject { ["name"] = "Source", ["i18n"] = JsonNode.Parse(section) };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginManifestLocalization.Read(manifest));
    }
}
