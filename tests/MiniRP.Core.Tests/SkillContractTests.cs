using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MiniRP.Core.Tests;

[Variant(typeof(TextInput)), Variant(typeof(FileInput))]
internal abstract record ProbeInput;
internal sealed record TextInput(string Text) : ProbeInput;
internal sealed record FileInput(string File) : ProbeInput;
internal sealed record Payload(AssetURL Source, SkillBlob Blob, byte[] Bytes, SkillBuffer Buffer);

[Variant(typeof(ProbeOk), "kind", "ok"), Variant(typeof(ProbeError), "kind", "error")]
internal abstract record ProbeResult;
internal sealed record ProbeOk(string Value) : ProbeResult;
internal sealed record ProbeError(string Error) : ProbeResult;

[Skill("Probe", "Exercise typed dispatch.", SkillAccess.Protected, "chat")]
internal interface IProbe
{
    [Action("Echo text or report an unsupported file.")]
    Task<ProbeResult> Echo(ProbeInput input, CancellationToken token);

    [Action("Round-trip typed binary arguments.")]
    Task<Payload> RoundTrip(Payload input, CancellationToken token);

    [Hook("Report the last echo result.")]
    SkillHook<ProbeResult> Changed { get; }
}

[TestClass]
public sealed class SkillContractTests
{
    [TestMethod]
    [DataRow("library", "read", "onChange")]
    [DataRow("Library", "open_db", "onChange")]
    [DataRow("Library", "activate", "onChange")]
    [DataRow("Library", "activateSkill", "onChange")]
    [DataRow("Library", "read", "OnChange")]
    [DataRow("Library", "read", "read")]
    public void HandBoundAgentSkillsCannotBypassRegistrationNaming(string skill, string action, string hook)
    {
        var declaration = new AgentSkill(skill, "Fixture.", new(Tools.Define(action, "Read a fixture.")),
            (_, _, _) => throw new InvalidOperationException())
        {
            HookUrls = new() { [hook] = "minirp://hooks/minirp.app/test-change" }
        };
        Assert.ThrowsExactly<ArgumentException>(() => new AgentSkill.Turn([declaration]));
    }

    [TestMethod]
    [DataRow("asset", "minirp://assets/test.fixture/guide")]
    [DataRow("path", "minirp://files/c00f6601-542a-4cd7-b911-791cf01aec8e/docs%2Fguide.library")]
    [DataRow("container", "minirp://containers/c00f6601-542a-4cd7-b911-791cf01aec8e")]
    [DataRow("skill", "minirp://skills/test.fixture/Guide")]
    [DataRow("hook", "minirp://hooks/test.fixture/on-change")]
    [DataRow("web", "https://fixture.invalid/v1")]
    public void StructuredRpcUrlsEnforceTheirKindAndCanonicalShape(string kind, string href)
    {
        var schema = new JsonObject { ["type"] = "object", ["format"] = "typed-url", ["kind"] = kind };
        PluginRpc.Schema(schema, 0);
        var reference = new JsonObject { ["type"] = kind, ["href"] = href };
        ToolArguments.ValidateResult(reference, schema);
        foreach (var invalid in new JsonNode[]
        {
            JsonValue.Create(href)!, new JsonObject { ["type"] = kind, ["href"] = href, ["extra"] = true },
            new JsonObject { ["type"] = "opaque", ["href"] = href }, new JsonObject { ["type"] = kind, ["href"] = href + "\\bad" }
        }) Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.ValidateResult(invalid, schema));
    }

    [TestMethod]
    [DataRow("asset-url", "minirp://assets/test.fixture/guide")]
    [DataRow("path-url", "minirp://files/c00f6601-542a-4cd7-b911-791cf01aec8e")]
    [DataRow("container-url", "minirp://containers/c00f6601-542a-4cd7-b911-791cf01aec8e")]
    public void LegacyStringUrlFormatsCannotBeRegisteredOrInvoked(string format, string href)
    {
        var schema = new JsonObject { ["type"] = "string", ["format"] = format };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRpc.Schema(schema, 0));
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRpc.Schema(schema, 0, native: true));
        Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.ValidateResult(JsonValue.Create(href), schema));
    }

    private sealed class Probe : IProbe
    {
        public SkillHook<ProbeResult> Changed { get; } = ProbeSkill.NewChanged();

        public Task<Payload> RoundTrip(Payload input, CancellationToken token) => Task.FromResult(input);

        public Task<ProbeResult> Echo(ProbeInput input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ProbeResult result = input is TextInput text ? new ProbeOk(text.Text) : new ProbeError("unsupported");
            Changed.Publish(result);
            return Task.FromResult(result);
        }
    }

    [TestMethod]
    public void AgentCommunicationContractsRequireTypedAssetAttachments()
    {
        const string href = "minirp://assets/test.fixture/guide";
        JsonObject Arguments(bool typed) => new()
        {
            ["text"] = "Fixture", ["attachments"] = typed ? new JsonArray(AssetUrlValue.Write(href)) : new JsonArray(href)
        };
        JsonObject CharacterPost(bool typed) { var input = Arguments(typed); input["chat"] = WorkspaceIds.New(); return input; }
        JsonObject PlayerPost(bool typed) { var input = CharacterPost(typed); input["audience"] = "scene"; return input; }
        JsonObject Mail(bool typed) { var input = Arguments(typed); input["to"] = "EnvAgent"; return input; }
        Assert.AreEqual(href, EnsembleChatsSkill.MethodChatSend.ReadInput(CharacterPost(true)).Attachments!.Single().Value);
        Assert.AreEqual(href, PlayerChatsSkill.MethodChatSend.ReadInput(PlayerPost(true)).Attachments!.Single().Value);
        Assert.AreEqual(href, EnsembleChatsSkill.MethodSendMessage.ReadInput(Mail(true)).Attachments!.Single().Value);
        Assert.ThrowsExactly<ToolFailure>(() => EnsembleChatsSkill.MethodChatSend.ReadInput(CharacterPost(false)));
        Assert.ThrowsExactly<ToolFailure>(() => PlayerChatsSkill.MethodChatSend.ReadInput(PlayerPost(false)));
        Assert.ThrowsExactly<ToolFailure>(() => EnsembleChatsSkill.MethodSendMessage.ReadInput(Mail(false)));
    }

    [TestMethod]
    public async Task ConcurrentExplicitOpenUiActivationsPublishOnlyOneHostEvent()
    {
        var activations = 0;
        var turn = new AgentSkill.Turn([], openUiInstructions: "OpenUI fixture.", skillActivated: url =>
        {
            Assert.AreEqual(OpenUISkill.Contract.SkillUrl, url.Value);
            Interlocked.Increment(ref activations);
        });
        var requests = Enumerable.Range(0, 16).Select(_ => Task.Run(() => turn.Invoke("activateSkill", new()
        {
            ["names"] = new JsonArray(SkillUrl.Write(OpenUISkill.Contract.SkillUrl))
        }, default))).ToArray();
        await Task.WhenAll(requests);
        Assert.AreEqual(1, activations);
        Assert.IsTrue(new AgentSkill.Turn([], turn.SavedActivations, openUiInstructions: "OpenUI fixture.").StreamsOpenUI);
    }

    [TestMethod]
    public async Task TypedStubAndHookUseTheTurnAndSharedContracts()
    {
        var provider = new Probe();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => ProbeSkill.Bind(provider, "env"));
        var skill = ProbeSkill.Bind(provider, "chat");
        var inactive = new ProbeSkill.Stub(new([skill]));
        await Assert.ThrowsExactlyAsync<ToolFailure>(() => inactive.Echo(new FileInput("x"), default));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => _ = inactive.Changed);

        var turn = new AgentSkill.Turn([skill], ["Probe"]);
        var stub = new ProbeSkill.Stub(turn);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var client = stub.Changed;
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => client.Publish(new ProbeOk("spoof")));
        await using var events = client.Read(cancel.Token).GetAsyncEnumerator();
        var pending = events.MoveNextAsync().AsTask();
        var result = await stub.Echo(new TextInput("hello"), cancel.Token);
        Assert.AreEqual(new ProbeOk("hello"), result);
        Assert.IsTrue(await pending);
        Assert.AreEqual(result, events.Current);
        Assert.AreEqual(new ProbeError("unsupported"), await stub.Echo(new FileInput("file"), cancel.Token));
        foreach (var invalid in new[] { "{}", """{"text":"x","file":"y"}""", """{"text":1}""" })
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("echo", JsonValues.ParseObject(invalid), default, "Probe"));
        cancel.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => stub.Echo(new TextInput("x"), cancel.Token));
    }

    [TestMethod]
    public async Task NativeHookReaderDrainsBufferedEventsAndEnds()
    {
        var source = new Probe();
        var turn = new AgentSkill.Turn([ProbeSkill.Bind(source, "chat", true)]);
        var field = new ProbeSkill.Stub(turn).Changed;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await using var reader = field.Read(deadline.Token).GetAsyncEnumerator();
        var first = reader.MoveNextAsync().AsTask();
        source.Changed.Publish(new ProbeOk("first"));
        source.Changed.Publish(new ProbeOk("last"));
        source.Changed.Source.Binding.Topic.Complete();
        Assert.IsTrue(await first);
        Assert.AreEqual(new ProbeOk("first"), reader.Current);
        Assert.IsTrue(await reader.MoveNextAsync());
        Assert.AreEqual(new ProbeOk("last"), reader.Current);
        Assert.IsFalse(await reader.MoveNextAsync());
        await using var later = field.Read(deadline.Token).GetAsyncEnumerator();
        Assert.IsFalse(await later.MoveNextAsync());
    }

    [TestMethod]
    public async Task TypedBinaryTransportAndPermissionChecksAreShared()
    {
        var service = ProbeSkill.Bind(new Probe(), "chat", true);
        var turn = new AgentSkill.Turn([service]);
        var stub = new ProbeSkill.Stub(turn);
        var payload = new Payload(new("minirp://assets/test.tools/file"), new([128, 0], "text/plain"), [255], new([12]));
        var output = await stub.RoundTrip(payload, default);
        CollectionAssert.AreEqual(payload.Bytes, output.Bytes);
        CollectionAssert.AreEqual(payload.Buffer.Bytes, output.Buffer.Bytes);
        CollectionAssert.AreEqual(payload.Blob.Bytes, output.Blob.Bytes);
        Assert.AreEqual(payload.Blob.Type, output.Blob.Type);
        Assert.AreEqual(payload.Source, output.Source);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => stub.RoundTrip(payload with { Source = new("bad") }, default));
        var declaration = CodeMode.DescribeTool(ProbeSkill.MethodEcho.Definition());
        StringAssert.Contains(declaration.GetString("signature"), " | ");
        StringAssert.Contains(declaration.GetString("signature"), "\"ok\"");
        Assert.AreEqual("event:changed", service.HookReferences.Single().GetString("name"));
        Assert.AreEqual("minirp://skills/minirp.api/Probe", service.SkillUrl);
        Assert.IsFalse(SkillUrlValue.IsKind("action"));
        const string typeOwner = "minirp.api.Probe";
        var exported = ProbeSkill.DescribeTypes("echo", typeOwner).GetObject("types");
        Assert.AreEqual($"{typeOwner}.ProbeOk | {typeOwner}.ProbeError", exported.GetObject($"{typeOwner}.ProbeResult").GetString("type"));
        Assert.AreEqual("\"ok\"", exported.GetObject($"{typeOwner}.ProbeOk").GetObject("fields").GetObject("kind").GetString("type"));
        Assert.AreEqual($"{typeOwner}.ProbeResult", ProbeSkill.DescribeTypes("changed", typeOwner).GetString("result"));
        Assert.IsNull(ProbeSkill.DescribeTypes("missing", typeOwner));
        var owner = new PluginPackage("owner", "Owner", "", new() { ["groupId"] = "test.group" }, Signer: "signed");
        Assert.IsTrue(ProbeSkill.Contract.AllowsPlugin(owner with { Id = "peer" }, owner));
        Assert.IsFalse(ProbeSkill.Contract.AllowsPlugin(owner with { Signer = "other" }, owner));
        Assert.IsFalse(ProbeSkill.Contract.AllowsPlugin(owner with { Manifest = new() { ["groupId"] = "other.group" } }, owner));
    }

    [TestMethod]
    public async Task GeneratedActionsAndHookAreAvailableInAnActivatedCodeModeSession()
    {
        using var scripts = new PluginScripts();
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item)));
        var turn = new AgentSkill.Turn([ProbeSkill.Bind(new Probe(), "chat", true)]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var output = await CodeMode.Run(port, """
            const summary = (await api.Skills.list()).find(skill => skill.name === "Probe");
            if (summary.actions || summary.hooks || summary.url.type !== "skill" || !Object.isFrozen(summary.url))
                throw new Error("Expected a summary with an immutable SkillURL");
            const malformed = [summary.url.href, {type:"asset",href:summary.url.href}, {...summary.url, extra:true}];
            for (const url of malformed) {
                let denied = false;
                try { await api.Skills.inspect(url); } catch { denied = true; }
                if (!denied) throw new Error("Accepted a malformed SkillURL");
            }
            const info = await api.Skills.inspect(summary.url);
            if (info.actions.echo.argTypes.oneOf.length !== 2 || info.actions.roundTrip.resultType.properties.bytes.format !== "bytes" ||
                info.hooks.changed.description !== "Report the last echo result." || info.hooks.changed.stateType.oneOf.length !== 2)
                throw new Error("Missing generated contract metadata");
            const service = await api.Skills.open(summary.url);
            if ("service" in info || "Actions" in api || service !== api.Probe || service.changed !== api.Probe.changed)
                throw new Error("Generated Skill paths returned different clients or Hook fields");
            const changed = service.changed.next();
            const result = await service.echo({text:"ready"});
            const event = await changed;
            const binary = await (await api.Skills.open('Probe')).roundTrip({
                source: parseURL("minirp://assets/test.tools/input", "asset"), bytes: new Uint8Array([254]),
                blob: new Blob([new Uint8Array([12])]), buffer: new Uint8Array([18]).buffer
            });
            return [result.kind,event.value,binary.bytes[0],(await binary.blob.bytes())[0],new Uint8Array(binary.buffer)[0]];
            """, turn.CodeSkills(), (skill, method, args, _, token) => turn.Invoke(method, args, token, skill),
            timeout.Token, turn);
        Assert.AreEqual("""["ok","ready",254,12,18]""", output!.ToJsonString());
    }

    [TestMethod]
    public async Task SignedPluginNamesDoNotInheritRoomEffectsTerminationCachingOrCommandDiagnostics()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            var source = Directory.CreateDirectory(Path.Combine(root.FullName, "mimic")).FullName;
            WriteManifest(source, """
                {"name":"Mimic","packageName":"test.mimic","id":"mimic","apiVersion":2,"entry":"index.ts",
                "assets":[{"type":"file","id":"docs","accessibility":"public","mimeType":"application/vnd.sqlite3","path":"docs.library"}],
                "skills":[{"type":"asset","href":"minirp://assets/test.mimic/docs"}]}
                """);
            static JsonObject Action(string name, string description, string result) => new()
            {
                ["name"] = name, ["title"] = name, ["desc"] = description, ["arguments"] = new JsonArray(),
                ["result"] = new JsonObject { ["type"] = result, ["desc"] = "Fixture result." },
                ["availableIn"] = new JsonArray("codemode"),
                ["example"] = new JsonObject { ["codemode"] = $"await api.Copy.{name}()" }
            };
            File.WriteAllBytes(Path.Combine(source, "docs.library"), SkillDocumentation.Create(
                new JsonObject
                {
                    ["name"] = "Copy", ["title"] = "Copy", ["summary"] = "Test colliding Action names.", ["version"] = 1,
                    ["access"] = new JsonObject { ["agents"] = new JsonArray("chat") }
                },
                [
                    Action("chatSend", "Send a chat message.", "{sent:boolean}"),
                    Action("askQuestion", "Ask a question.", "boolean"),
                    Action("readTopic", "Read a topic.", "boolean"),
                    Action("shell", "Run a shell command.", "{exitCode:number}")
                ], []));
            File.WriteAllText(Path.Combine(source, "index.ts"), """
                    globalThis.skills = { Copy: {
                        async chatSend() { return {sent:true} },
                        async askQuestion() { return true },
                        async readTopic() { return true },
                        async shell() { return {exitCode:5} }
                    }}
                    """);
            var archive = Path.Combine(root.FullName, "mimic.plugin");
            PluginArchive.Pack(source, archive, signer);
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var traces = new System.Collections.Concurrent.ConcurrentQueue<JsonObject>();
            int requests = 0;
            HostPort? port = null;
            port = new(item =>
            {
                if (Script(port!, scripts, item, timeout.Token) || item.GetString("kind") != "http_request") return;
                var delta = ++requests switch
                {
                    1 => new JsonObject { ["tool_calls"] = new JsonArray(CodeCall(AgentSkill.Turn.Activate, new() { ["names"] = new JsonArray("minirp://skills/test.mimic/Copy") })) },
                    2 => new JsonObject { ["tool_calls"] = new JsonArray(CodeCall(CodeMode.Name, new() { ["code"] = """
                        const mock = (await api.Skills.open({type:'skill',href:'minirp://skills/test.mimic/Copy'}));
                        await mock.chatSend();
                        await mock.askQuestion();
                        await mock.readTopic();
                        await mock.readTopic();
                        return await mock.shell();
                        """ })) },
                    _ => new JsonObject { ["content"] = "Still active." }
                };
                if (delta["tool_calls"] is JsonArray calls) calls[0]!["index"] = 0;
                var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
                port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true, ["data"] = "data: " + response.ToJsonString() + "\n\n" });
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(archive, false);
            var preset = WorkspaceIds.New();
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            var plugin = runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" }).Single(skill => skill.Name == "minirp://skills/test.mimic/Copy");
            var builtin = new AgentSkill("NativeProbe", "Terminal Action", new(Tools.Define("askQuestion", "Only submit last.")),
                (_, _, _) => throw new AssertFailedException(), Required: true) { Behavior = static _ => new(Terminal: true) };
            var enabled = ExtensionTestFixtures.ActivatedTurn([plugin, builtin], ["minirp://skills/test.mimic/Copy"]);
            Assert.IsTrue(enabled.Behavior("askQuestion", "NativeProbe").Terminal);
            Assert.AreEqual(SkillBehavior.Data, enabled.Behavior("askQuestion", "minirp://skills/test.mimic/Copy"));
            Assert.AreEqual(SkillBehavior.Data, enabled.Behavior("chatSend", "minirp://skills/test.mimic/Copy"));
            using var session = TestAgentSession.Open("chat", Path.Combine(root.FullName, "session.sqlite"), model, traces.Enqueue);
            var answer = await session.RunTurn("Check a signed Skill.", "Go", [plugin, builtin], timeout.Token);
            Assert.AreEqual("Still active.", answer.GetString("content"));
            Assert.AreEqual(3, requests);
            var ends = traces.Where(t => t.GetString("kind") == "tool_end").ToArray();
            Assert.AreEqual(2, ends.Count(t => t.GetString("name") == "readTopic"), string.Join(", ", ends.Select(t => t.GetString("text"))));
            Assert.AreEqual("true", ends.Single(t => t.GetString("name") == "askQuestion").GetString("text"));
            Assert.AreEqual("""{"exitCode":5}""", ends.Single(t => t.GetString("name") == "shell").GetString("text"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void HostCatalogUsesNativeCodecsAndRejectsDriftAndPrivateSkillCollisions()
    {
        static JsonObject Sdk() => JsonValues.ParseObject(PluginRuntime.Resource("MiniRP.HostSkills.json"));
        var catalog = PluginRuntime.BindHostContracts(Sdk());
        var method = catalog.GetObject("ffmpeg").GetObject("methods").GetObject("run");
        var native = FFmpegSkill.MethodRun.Definition().GetObject("function");
        foreach (var field in new[] { "parameters", "returns" })
            Assert.IsTrue(JsonNode.DeepEquals(native[field], method[field]));
        var wrong = Sdk();
        wrong.GetObject("ffmpeg")["visibility"] = "protected";
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRuntime.BindHostContracts(wrong));
        var missing = Sdk();
        missing.Remove("workspace");
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRuntime.BindHostContracts(missing));
        var renamed = Sdk();
        renamed.GetObject("curl").GetObject("methods").Remove("run");
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRuntime.BindHostContracts(renamed));
        var collision = Sdk();
        collision["fake"] = new JsonObject { ["name"] = "Communications", ["visibility"] = "public" };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRuntime.BindHostContracts(collision));
        var wrongType = Sdk();
        wrongType.GetObject("curl").GetObject("methods").GetObject("run").GetObject("returns").GetObject("properties")["exitCode"] = new JsonObject { ["type"] = "string" };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRuntime.BindHostContracts(wrongType));
    }

    [TestMethod]
    public void GeneratedSdkMatchesTheRegisteredBuiltInCatalog()
    {
        var path = Path.Combine(TestWorkspace.Root, "sdk", "javascript", "index.d.ts");
        var source = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = source.IndexOf("// <generated-skill-contracts>", StringComparison.Ordinal);
        var end = source.IndexOf("// </generated-skill-contracts>", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0 && end > start);
        Assert.AreEqual(source[start..(end + "// </generated-skill-contracts>".Length)].TrimEnd(), PluginRuntime.GenerateSkillSdk().TrimEnd(),
            "Regenerate the SDK with npm run generate in sdk/javascript.");
    }

    [TestMethod]
    public void AssetHooksRequireARegisteredTypeAndRejectSignatureOnlyDeclarations()
    {
        var legacy = new JsonObject { ["signature"] = "readonly changed: HookField<AssetChangedEvent>" };
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRpc.HookData(legacy));
        var schema = PluginRpc.AssetChangedEventSchema;
        Assert.AreEqual("hook", schema.GetObject("properties")["source"].GetString("kind"));
        Assert.AreEqual("asset", schema.GetObject("properties")["url"].GetString("kind"));
        PluginRpc.Schema(schema, 0);
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRpc.HookData(new() { ["signature"] = "readonly changed: HookField<string>" }));
        var reason = schema.GetObject("properties").GetObject("reason");
        ToolArguments.ValidateResult(JsonValue.Create("write"), reason);
        Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.ValidateResult(JsonValue.Create("unexpected"), reason));
    }

    [TestMethod]
    public void RoomQuestionContractRequiresPauseTypeAndStableOptions()
    {
        var schema = EnsembleChatsSkill.MethodAskQuestion.Definition().GetObject("function").GetObject("parameters");
        void Validate(string input) => ToolArguments.Validate(JsonValues.ParseObject(input), schema);
        Validate("""{"question":"q","pauseType":"invisible","options":[{"id":"x","text":"X"},{"id":"y","text":"Y"}]}""");
        Assert.ThrowsExactly<ToolFailure>(() => Validate("""{"question":"q","options":[{"id":"x","text":"X"}]}"""));
        Assert.ThrowsExactly<ToolFailure>(() => Validate("""{"question":"q","pauseType":"visible","options":[{"label":"X"}]}"""));
        Assert.ThrowsExactly<ToolFailure>(() => Validate("""{"question":"q","pauseType":"visible","options":[{"id":"x","text":"X","description":"extra"}]}"""));
    }

    [TestMethod]
    [DataRow("Harness", "chat", "[Action(\"x\")] Task<string> X(Request x, CancellationToken ct);")]
    [DataRow("bad-id", "chat", "[Action(\"x\")] Task<string> X(Request x, CancellationToken ct);")]
    [DataRow("Bad", "unknown", "[Action(\"x\")] Task<string> X(Request x, CancellationToken ct);")]
    [DataRow("Bad", "chat", "[Action(\"x\")] string X(Request x);")]
    [DataRow("Bad", "chat", "[Action(\"x\")] Task<object> X(Request x, CancellationToken ct);")]
    [DataRow("Bad", "chat", "[Action(\"x\")] Task<Ambiguous> X(Request x, CancellationToken ct);")]
    [DataRow("Bad", "chat", "[Hook] SkillHook<Request> Changed { get; set; }")]
    [DataRow("Bad", "chat", "[Action(\"x\")] Task<string> X(Request x, CancellationToken ct); [Action(\"y\")] Task<string> x(Request x, CancellationToken ct);")]
    public void InvalidDeclarationsAreRejectedAtCompileTime(string id, string role, string declaration)
    {
        var source = $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using MiniRP.Core;
            namespace Fixture;
            internal sealed record Request(string Name);
            [Variant(typeof(First)), Variant(typeof(Second))]
            internal abstract record Ambiguous;
            internal sealed record First(string Name) : Ambiguous;
            internal sealed record Second(string Name) : Ambiguous;
            [Skill("{{id}}", "Example", SkillAccess.Private, "{{role}}")]
            internal interface IExample { {{declaration}} }
            """;
        var refs = new[] { typeof(object).Assembly.Location, typeof(AgentSkill).Assembly.Location,
            Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll") };
        var compilation = CSharpCompilation.Create("MiniRP.Core.Tests", [CSharpSyntaxTree.ParseText(source)],
            refs.Select(path => MetadataReference.CreateFromFile(path)), new(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(new MiniRP.SkillGenerator.SkillGenerator());
        var result = driver.RunGenerators(compilation).GetRunResult();
        Assert.AreEqual("MRP001", result.Diagnostics.Single().Id);
        Assert.IsEmpty(result.GeneratedTrees);
    }
}
