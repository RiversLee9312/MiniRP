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
    public void StateLibraryChecksAccessOnEachOperationWithoutRebuildingItsSnapshot()
    {
        var opens = 0;
        var allowed = true;
        var view = new AgentSkill.StateView(() =>
        {
            if (!allowed) throw new UnauthorizedAccessException();
        }, _ =>
        {
            opens++;
            return LibraryDb.Projection("state", false, db => db.Put("state", "key", new JsonObject { ["revision"] = opens }));
        });
        var state = view.Resource(default);
        Assert.AreEqual(0, opens);
        using var connection = state.Open();
        connection.Begin(["state"], "readonly");
        for (var n = 0; n < 100; n++)
        {
            state.Authorize!(false);
            Assert.AreEqual(1, connection.Get("state", "key").GetInt32("revision"));
        }
        connection.Commit();
        Assert.AreEqual(1, opens);
        allowed = false;
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => state.Authorize!(false));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => state.Open());
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => view.Download());
        Assert.AreEqual(1, opens);
    }

    [TestMethod]
    public async Task NativePresetToolTitlesAndCardsFollowTheUiLocaleOnLiveAndLegacyTraces()
    {
        var root = NewRoot();
        string preset;
        var names = new[] { "getFile", "stat" };
        var titles = new Dictionary<string, string>();
        static void AssertPresetPath(JsonNode? item, string phase) =>
            Assert.IsTrue(item.GetObject("tool_" + phase + "_ui").GetObject("state").GetArray("rows")
                .Any(row => row.GetString("value") == "preset.library"), phase);
        await using (var engine = new Engine(root))
        using (var scripts = new PluginScripts())
        {
            Configure(engine);
            preset = engine.Workspace.PresetId;
            engine.Dispatch(new() { ["op"] = "plugin_locale", ["locale"] = "zh-Hans" });
            await Until(engine, "plugin_settings", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["locale"] = "en-US",
                ["preset"] = preset, ["text"] = "Inspect the preset file." });
            var first = await NextModel(engine, scripts);
            Assert.IsFalse(Offers(first, names[0]) || Offers(first, names[1]));
            var events = new List<JsonObject>();
            Assert.IsFalse(Offers(first, "db_read") || Offers(first, "db_write"));
            ReplyTool(engine, first, CodeMode.Name, new() { ["code"] = """
                const container = await api.Storage.getContainerAssetURL("preset", {});
                const entries=await api.ContainerFS.entries(container);
                if (!entries.some(item=>item.name==="templates" && item.kind==="directory")) throw new Error("Missing templates");
                const file = await api.ContainerFS.getFile(container, "preset.library");
                return await api.ContainerFS.stat(file);
                """ });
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
                Assert.IsFalse(start.ContainsKey(ToolTrace.Source));
                Assert.IsFalse(end.ContainsKey(ToolTrace.ResultPlain));
                if (name == "getFile")
                {
                    Assert.AreEqual("""{"path":"preset.library"}""", start.GetString("arguments"));
                    AssertPresetPath(start, "arguments");
                }
                else
                {
                    var result = JsonValues.ParseObject(end.GetString("text"));
                    Assert.HasCount(2, result);
                    Assert.AreEqual("completed", result.GetString("status"));
                    Assert.AreEqual("preset.library", result.GetString("path"));
                    AssertPresetPath(end, "result");
                }
                titles.Add(start.GetString("block"), title);
            }
            var model = JsonValues.ParseObject(third.GetString("body"));
            Assert.IsFalse(model.GetArray("tools").Any(item => item.GetObject("function").ContainsKey("title")));
            Assert.IsTrue(model.GetArray("messages").Any(item => item.GetString("role") == "tool" &&
                item.GetString("content").Contains("preset.library", StringComparison.Ordinal)));
            Reply(engine, third, "Inspected preset file.");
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
        Assert.HasCount(2, saved.Where(item => titles.ContainsKey(item.GetString("id"))));
        foreach (var block in saved.OfType<JsonObject>().Where(item => titles.ContainsKey(item.GetString("id"))))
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
        foreach (var block in snapshot.GetArray("blocks").Where(item => titles.ContainsKey(item.GetString("id"))))
        {
            Assert.AreEqual(titles[block.GetString("id")], block.GetString("tool_title"));
            Assert.IsFalse(string.IsNullOrWhiteSpace(block.GetObject("tool_result_ui").GetString("program")));
            AssertPresetPath(block, block.GetString("tool") == "getFile" ? "arguments" : "result");
        }
        Assert.HasCount(2, snapshot.GetArray("blocks").Where(item => names.Contains(item.GetString("tool"))));
    }

    [TestMethod]
    public async Task ToolTracePresentationRequiresAnOfferedToolAndAvailableSignedCard()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = PackSkill(root, "trace-display", signer,
            "check(): Promise<boolean>", "check", """
            {"id":"trace-display","packageName":"test.tracedisplay","name":"Trace display","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"check":"check"}},"cards":[
               {"id":"display","title":"Review","labels":{"count":"Count"},"program":"root = Col([Text($labels.count), Text(\"contact@example.invalid\"), Text(@Format(@Count($data.items)))])\n$data = null"}],
             "skills":[{"name":"Fixture","title":"Fixture","description":"Check the data.","access":{"agents":["chat"]},"display":{"check":{"presentation":{"arguments":"display","result":"display"},"title":"Check fixture"}}}],
             "i18n":{"locales":{"fr":{"/cards/0/title":"Vérification","/cards/0/labels/count":"Nombre",
               "/skills/0/title":"Exemple","/skills/0/display/check/title":"Vérifier l’exemple"}}}}
            """, "globalThis.handlers = { check() { return true; } };");
        await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
        runtime.Load();
        var preset = WorkspaceIds.New();
        var environment = new JsonObject { ["preset"] = preset, ["locale"] = "fr" };
        var package = runtime.Install(archive, inspect: false, initialScope: PluginScope.Include(preset));
        const string tool = "check";
        var skills = runtime.Skills("chat", environment).Where(skill => skill.Name == "minirp://skills/test.tracedisplay/Fixture").ToArray();
        Assert.IsNull(new AgentSkill.Turn(skills).Presentation(tool, ToolPresentation.Arguments, "{}"));
        var turn = ExtensionTestFixtures.ActivatedTurn(skills, ["minirp://skills/test.tracedisplay/Fixture"]);
        var definition = turn.Definitions().Select(entry => entry.GetObject("function")).Single(fn => fn.GetString("name") == tool);
        Assert.IsFalse(definition.ContainsKey("presentation"));
        Assert.IsFalse(definition.ContainsKey("title"));
        Assert.IsNull(new AgentSkill.Turn(skills).TraceSource(tool));
        var origin = turn.TraceSource(tool)!;
        var labels = runtime.ReadToolTraceLabels(origin, preset, tool, "chat", "fr");
        Assert.AreEqual("Vérifier l’exemple", labels?.Title);
        Assert.AreEqual("Exemple", labels?.SkillTitle);
        Assert.IsNull(runtime.ReadToolTraceLabels(origin, preset, tool, "env", "fr"));
        Assert.IsNull(runtime.ReadToolTraceLabels(origin, WorkspaceIds.New(), tool, "chat", "fr"));
        // Saved PluginAgent traces remain readable for built-in Skills only; they
        // never gain access to user-installed plugins or a live plugin session.
        Assert.IsNull(runtime.ReadToolTraceLabels(origin, preset, tool, "plugin", "fr"));
        var legacyBuiltIn = runtime.LegacyBuiltInToolTrace(preset, "plugin_base_plugin_debug", "plugin", plain: false);
        Assert.IsNotNull(legacyBuiltIn);
        Assert.AreEqual("PluginDev", legacyBuiltIn.Value.Origin.GetString("skill"));
        Assert.IsNotNull(runtime.ReadToolTraceLabels(legacyBuiltIn.Value.Origin, preset, "pluginDebug", "plugin", "en"));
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
        Assert.IsNull(runtime.ReadToolPresentation(presentation.Reference, preset, tool, ToolPresentation.Arguments, raw, "fr", "plugin"));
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
            var builtIn = new AgentSkill.Turn(runtime.Skills(role, environment, builtInOnly: true)
                .Append(new AgentLibrary(runtime, role).Skill()), ["base-" + skill]);
            Assert.IsTrue(builtIn.IsActive(AgentLibrary.Name));
            Assert.IsFalse(builtIn.Offers("read_manual"));
            Assert.IsFalse(builtIn.Offers("plugin_base_" + docs));
            var legacy = runtime.LegacyBuiltInToolTrace(preset, "plugin_base_" + docs, role, plain: false);
            Assert.IsNull(legacy);
            Assert.IsNotNull(BuiltInToolCards.Present("read_manual", ToolPresentation.Arguments, "{}", false, "en"));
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
            ["skills"] = new JsonArray(new JsonObject { ["display"] = new JsonObject { ["run"] = tool } }) };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRuntime.ValidateToolPresentations(manifest, signed: true));
    }

    [TestMethod]
    [DataRow("stateEntries")]
    [DataRow("cards")]
    public void LibraryAndOpenUiRejectUnknownSkillResources(string field)
    {
        var skill = new JsonObject { [field] = new JsonArray("missing") };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRuntime.ValidateStateDeclarations(
            new JsonObject { ["skills"] = new JsonArray(skill) }, signed: true));
    }

    [TestMethod]
    public async Task ManifestTranslationsStayInDisplayAndModelText()
    {
        var root = NewRoot();
        using var signer = Certificate();
        // The legacy synthesized -state and -card names would both exceed 64 characters.
        var archive = PackSkill(root, "localized", signer,
            "run(args:{value:string}): Promise<boolean>", "run", """
            {"id":"localized-00000000-0000-4000-8000-000000000001","packageName":"test.localized","name":"Source package","description":"Source description",
             "apiVersion":2,"entry":"index.js","permissions":["picker"],"actions":{"handlers":{"run":"run"}},
             "attachments":[{"id":"sample","name":"Source attachment","description":"Attachment details",
                "mimeTypes":["text/plain"],"handler":"minirp://hooks/test.localized/run"}],
             "stateEntries":[{"key":"state","scope":"session","initial":{"title":"State value"},"description":"Source state"}],
             "cards":[{"id":"sample","title":"Source card","program":"root = Col([Text(\"Fixture\")])"}],
             "skills":[{"name":"Sample","title":"Source skill","description":"Source skill description","stateEntries":["state"],"cards":["sample"],"access":{"agents":["chat"]}}],
             "settings":[{"key":"page","type":"page","title":"Source page","items":[
               {"key":"group","type":"group","title":"Source group","items":[
                 {"key":"choice","type":"choice","title":"Source choice","titles":{"zh-Hans":"Legacy choice"},"default":"safe",
                  "options":[{"value":"safe","title":"Source option"}]},
                 {"key":"markdown","type":"markdown","markdown":"Source Markdown"}]}]}],
             "i18n":{"defaultLocale":"en-GB","locales":{
               "en":{"/description":"Default description"},
               "zh-Hans":{"/name":"简体扩展","/attachments/0/name":"本地附件","/settings/0/title":"页面",
                 "/skills/0/title":"工具技能","/stateEntries/0/description":"状态说明","/cards/0/title":"本地卡片",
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
        Assert.AreEqual("picker", JsonValues.GetText(display.GetArray("permissions")[0]));
        var attachment = display.GetArray("attachments")[0];
        Assert.AreEqual("本地附件", attachment.GetString("name"));
        Assert.AreEqual("Attachment details", attachment.GetString("description"));
        Assert.AreEqual("minirp://hooks/test.localized/run", attachment.GetString("handler"));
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
        var agent = runtime.Skills("chat", new() { ["locale"] = locale, ["session"] = WorkspaceIds.New() }, showCard: value => card = value);
        var turn = ExtensionTestFixtures.ActivatedTurn(agent, ["minirp://skills/test.localized/Sample"]);
        StringAssert.Contains(turn.Prompt, "具体技能");
        Assert.IsFalse(turn.Prompt.Contains("本地说明", StringComparison.Ordinal));
        var info = turn.CodeSkills().GetObject("minirp://skills/test.localized/Sample");
        var reference = turn.LibraryReference(info.GetObject("documentation").GetString("href"))!;
        var bytes = await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, default);
        using var guide = LibraryDb.ReadImage(bytes);
        guide.BeginSkillReference();
        Assert.AreEqual("Sample", guide.Get("metadata", "root").GetString("name"));
        Assert.AreEqual("value", guide.Get("actions", "run").GetArray("arguments")[0].GetString("name"));
        guide.Commit();
        var tools = turn.Definitions().Select(item => item.GetObject("function")).ToArray();
        var tool = tools.Single(item => item.GetString("name") == "run");
        Assert.AreEqual("string", tool.GetObject("parameters").GetObject("properties").GetObject("value").GetString("type"));
        var legacyPrefix = $"plugin_{package.Id}_sample";
        Assert.IsFalse(tools.Any(item => item.GetString("name") == legacyPrefix + "-state" ||
            item.GetString("name") == legacyPrefix + "-card"));
        var projected = turn.CodeSkills().GetObject("minirp://skills/test.localized/Sample");
        var url = projected.GetObject("stateLibrary").GetString("href");
        var resource = await turn.StateResource(url, default);
        Assert.IsNotNull(resource);
        Assert.AreEqual(0, resource.Image.Length);
        Assert.IsNotNull(resource.Connect);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => resource.Authorize!(true));
        using (var db = resource.Open())
        {
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Begin(["state"], "readwrite"));
            db.Begin(["state"], "readonly");
            Assert.AreEqual("状态说明", db.Get("state", "state").GetString("description"));
            db.Commit();
        }
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(resource!));
        var scoped = new LibraryProjectionFixture.Invocation(bridge, url);
        await scoped.Start("readonly", "state");
        var read = LibraryProjectionFixture.Selection("state", LibraryProjectionFixture.KeyEquals("state"));
        Assert.HasCount(1, (await scoped.Call("select", read))!.AsArray());
        using var cancelled = new CancellationTokenSource();
        var pending = await turn.StateResource(url, cancelled.Token);
        cancelled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => pending!.Open());
        var snapshot = turn.LibraryReference(url)!;
        using (var db = LibraryDb.ReadImage(await LibraryDb.ReadBytes(snapshot, 1_000_000, default)))
        {
            db.Begin(["state"], "readonly");
            Assert.AreEqual("状态说明", db.Get("state", "state").GetString("description"));
            db.Commit();
        }
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => new AgentSkill.Turn(agent).LibraryReference(url));
        await turn.Invoke("show", new() { ["skill"] = SkillUrl.Write("minirp://skills/test.localized/Sample"), ["id"] = "sample" }, default, "OpenUI");
        Assert.IsNotNull(card);
        Assert.AreEqual("本地卡片", card.GetString("open_ui_title"));
        Assert.AreEqual("root = Col([Text(\"Fixture\")])", card.GetString("open_ui"));
        Assert.AreEqual("Source card", runtime.ReadCard(card.GetObject("plugin_card"), "it").GetString("open_ui_title"));
        runtime.SetScope(package.Id, PluginScope.Include(WorkspaceIds.New()));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => resource.Authorize!(false));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => resource.Open());
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => bridge.Call("select", read, default));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => LibraryDb.ReadBytes(snapshot, 1_000_000, default));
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
    [DataRow("/skills/0/access/agents/0")]
    [DataRow("/skills/0/display/run/presentation/result")]
    [DataRow("/cards/0/program")]
    [DataRow("/stateEntries/0/initial/title")]
    [DataRow("/i18n/locales/en/~1name")]
    [DataRow("/__proto__/title")]
    public void ManifestTranslationsRejectPointersOutsideDeclaredText(string pointer)
    {
        var manifest = JsonValues.ParseObject("""
            {"id":"fixed","name":"Source","permissions":["picker"],"settings":[{"title":"Label","url":"fixed",
                "options":[{"value":"fixed","title":"Option"}]}],"skills":[{"name":"Fixed","access":{"agents":["chat"]},
                "display":{"run":{"title":"Label","presentation":{"result":"fixed"}}}}],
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
