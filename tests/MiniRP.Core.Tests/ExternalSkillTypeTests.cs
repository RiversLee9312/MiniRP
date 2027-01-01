using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;
using static MiniRP.Core.Tests.SkillContractFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ExternalSkillTypeTests
{
    private const string ProviderPackage = "proof.provider";
    private const string ConsumerPackage = "proof.consumer";
    private const string Report = ProviderPackage + ".Reports.Report";
    private const string Amount = ProviderPackage + ".Fields.Amount";
    private const string Wrapper = "proof.wrapper.Wrappers.Envelope";
    private const string Group = "proof.team";

    [TestMethod]
    public async Task AuthenticatedTypeOnlyProofCompilesArgumentsResultsAndHooksWithoutInstallingProvider()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var providerSigner = Certificate();
            using var consumerSigner = Certificate();
            var provider = PublishProvider(root.FullName, "provider", providerSigner);
            var consumer = PublishConsumer(root.FullName, "consumer", consumerSigner, provider, Pin(provider, Report));
            Assert.AreEqual(ConsumerPackage, PluginArchive.Verify(consumer).PackageName);

            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var package = runtime.Install(consumer, false);
            var preset = WorkspaceIds.New();
            runtime.RequireScope(package.Id, preset);
            Assert.IsFalse(runtime.List().Any(item => item.GetString("packageName") == ProviderPackage));

            var contract = package.Manifest.GetObject("actions").GetObject("contracts").GetObject("Consumer");
            var action = contract.GetObject("methods").GetObject("echo");
            var parameters = action.GetObject("parameters");
            var result = action.GetObject("returns");
            var hook = PluginRpc.HookData(contract.GetObject("hooks").GetObject("reportReady"));
            Assert.IsTrue(JsonNode.DeepEquals(result, parameters.GetObject("properties").GetObject("payload")));
            Assert.IsTrue(JsonNode.DeepEquals(result, hook));
            Assert.AreEqual("number", result.GetObject("properties").GetObject("amount").GetString("type"));
            var good = JsonValues.ParseObject("""{"amount":12,"note":"ready"}""");
            ToolArguments.ValidateResult(good, hook);
            var bad = JsonValues.ParseObject("""{"amount":false,"note":"ready"}""");
            Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.ValidateResult(bad, hook));

            var turn = ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" }),
                ["minirp://skills/proof.consumer/Consumer"]);
            var echoed = await CodeMode.Run(port, """
                const consumer = await api.Skills.open("Consumer");
                const accepted = await consumer.echo({payload: {amount: 12, note: "ready"}});
                for (const [payload, field] of [
                    [{amount: false, note: "ready"}, "payload.amount"],
                    [{amount: 12, note: "invalid-result"}, "result.amount"]
                ]) {
                    let rejected = false;
                    try { await consumer.echo({payload}); }
                    catch (error) { rejected = error.message.includes(field); }
                    if (!rejected) throw new Error("Expected validation of " + field);
                }
                return accepted;
                """, turn.CodeSkills(), (skill, method, input, _, token) => turn.Invoke(method, input, token, skill), default, turn);
            Assert.IsTrue(JsonNode.DeepEquals(good, echoed));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void ProviderCallerPolicyIsCheckedUsingTheAuthenticatedConsumerIdentity()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var trusted = Certificate();
            using var outsider = Certificate();
            var privateProvider = PublishProvider(root.FullName, "private-provider", trusted, visibility: "private", group: Group);
            var protectedProvider = PublishProvider(root.FullName, "protected-provider", trusted, visibility: "protected", group: Group);

            AssertPackFailure(() => PublishConsumer(root.FullName, "private-consumer", trusted, privateProvider,
                Pin(privateProvider, Report), group: Group), "forbids type imports");
            AssertPackFailure(() => PublishConsumer(root.FullName, "different-group", trusted, protectedProvider,
                Pin(protectedProvider, Report), group: "proof.other"), "forbids type imports");
            AssertPackFailure(() => PublishConsumer(root.FullName, "different-signer", outsider, protectedProvider,
                Pin(protectedProvider, Report), group: Group), "forbids type imports");
            var allowed = PublishConsumer(root.FullName, "same-group", trusted, protectedProvider,
                Pin(protectedProvider, Report), group: Group);
            Assert.AreEqual(ConsumerPackage, PluginArchive.Verify(allowed).PackageName);
            Assert.IsFalse(File.Exists(Path.Combine(root.FullName, "different-signer.plugin")));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void RejectsSubstitutedOrUnsignedProofsEvenInsideAnAuthenticConsumer()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var trusted = Certificate();
            using var outsider = Certificate();
            var provider = PublishProvider(root.FullName, "provider", trusted);
            var consumer = PublishConsumer(root.FullName, "consumer", trusted, provider, Pin(provider, Report));
            var differentSigner = PublishProvider(root.FullName, "other-signer", outsider);
            var differentVersion = PublishProvider(root.FullName, "other-version", trusted, version: 2);
            var differentDigest = PublishProvider(root.FullName, "other-digest", trusted, note: "Different report description.");
            foreach (var (name, replacement) in new[]
            {
                ("signer", differentSigner), ("version", differentVersion), ("digest", differentDigest)
            })
            {
                var candidate = Path.Combine(root.FullName, name + ".plugin");
                File.Copy(consumer, candidate);
                EditSigned(candidate, trusted, zip =>
                {
                    zip.GetEntry(ProofPath(ProviderPackage))!.Delete();
                    zip.CreateEntryFromFile(replacement, ProofPath(ProviderPackage));
                });
                AssertPackFailure(() => PluginArchive.Verify(candidate), "does not match the pinned");
                AssertPackFailure(() => PublishConsumer(root.FullName, "pack-" + name, trusted, replacement,
                    Pin(provider, Report)), "does not match the pinned");
            }

            var unsigned = Path.Combine(root.FullName, "unsigned.plugin");
            File.Copy(provider, unsigned);
            using (var zip = ZipFile.Open(unsigned, ZipArchiveMode.Update)) zip.GetEntry(PluginSignature.EntryName)!.Delete();
            File.Copy(consumer, Path.Combine(root.FullName, "untrusted.plugin"));
            EditSigned(Path.Combine(root.FullName, "untrusted.plugin"), trusted, zip =>
            {
                zip.GetEntry(ProofPath(ProviderPackage))!.Delete();
                zip.CreateEntryFromFile(unsigned, ProofPath(ProviderPackage));
            });
            AssertPackFailure(() => PluginArchive.Verify(Path.Combine(root.FullName, "untrusted.plugin")), "must be signed");
            AssertPackFailure(() => PublishConsumer(root.FullName, "pack-unsigned", trusted, unsigned, Pin(provider, Report)), "must be signed");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void ReservedProofPathsCanNeitherExecuteNorBecomeAssets()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            var provider = PublishProvider(root.FullName, "provider", signer);
            var consumer = PublishConsumer(root.FullName, "consumer", signer, provider, Pin(provider, Report));
            var directory = Path.Combine(root.FullName, "consumer");
            var module = Path.Combine(directory, "type-dependencies", "entry.mjs");
            File.WriteAllText(module, "throw new Error('This file must not become a module.');");
            AssertPackFailure(() => PluginArchive.Pack(directory, Path.Combine(root.FullName, "invalid.plugin"), signer),
                "type-dependencies/<packageName>.plugin");
            EditSigned(consumer, signer, zip => zip.CreateEntryFromFile(module, "type-dependencies/entry.mjs"));
            AssertPackFailure(() => PluginArchive.Verify(consumer), "type-dependencies/<packageName>.plugin");
            File.Delete(module);

            var asset = new JsonObject
            {
                ["id"] = "provider", ["type"] = "file", ["accessibility"] = "public",
                ["path"] = ProofPath(ProviderPackage), ["mimeType"] = "application/zip"
            };
            AssertPackFailure(() => PublishConsumer(root.FullName, "asset-consumer", signer, provider,
                Pin(provider, Report), extraAsset: asset), "signed archive file");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void TransitiveTypeProofResolvesInTheProviderAndDoesNotReexportImportedIdentifiers()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var providerSigner = Certificate();
            using var wrapperSigner = Certificate();
            using var callerSigner = Certificate();
            var provider = PublishProvider(root.FullName, "provider", providerSigner);
            var wrapperSkill = SkillDocumentation.Create(Metadata("Wrappers", "Wrap reports.", Access("public")),
                [], [], [Alias(Wrapper, "{ report: " + Report + " }")], [Pin(provider, Report)]);
            var wrapper = Publish(root.FullName, "wrapper", "wrapper", "proof.wrapper", wrapperSigner,
                [("wrappers", wrapperSkill)], proof: (provider, ProviderPackage));
            AssertPackFailure(() => PluginArchive.IdentifyType(wrapper, Report), "directly export");
            var consumer = PublishConsumer(root.FullName, "wrapped-consumer", callerSigner, wrapper, Pin(wrapper, Wrapper));
            using var input = File.OpenRead(consumer);
            var package = PluginPackage.Read(input);
            var result = package.Manifest.GetObject("actions").GetObject("contracts").GetObject("Consumer")
                .GetObject("methods").GetObject("echo").GetObject("returns");
            Assert.AreEqual("number", result.GetObject("properties").GetObject("report")
                .GetObject("properties").GetObject("amount").GetString("type"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task DeclaredRuntimePeerMustMatchThePinAndCurrentPresetGrant()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            var provider = PublishProvider(root.FullName, "provider", signer);
            var consumer = PublishConsumer(root.FullName, "consumer", signer, provider, Pin(provider, Report), runtimePeer: true);
            var reportImage = File.ReadAllBytes(Path.Combine(root.FullName, "provider", "reports.library"));
            var changed = PublishProvider(root.FullName, "changed-provider", signer, amountType: "boolean", reportImage: reportImage);
            var originalPin = PluginArchive.IdentifyType(provider, Report);
            var changedPin = PluginArchive.IdentifyType(changed, Report);
            Assert.AreEqual(originalPin.Version, changedPin.Version);
            Assert.AreNotEqual(originalPin.Digest, changedPin.Digest);
            AssertPackFailure(() => PublishConsumer(root.FullName, "invalid-closure", signer, changed, Pin(provider, Report)),
                "does not match the pinned");

            var codeOnly = Path.Combine(root.FullName, "code-only.plugin");
            File.Copy(provider, codeOnly);
            EditSigned(codeOnly, signer, zip =>
            {
                zip.GetEntry("index.js")!.Delete();
                using var writer = new StreamWriter(zip.CreateEntry("index.js").Open());
                writer.Write("globalThis.skills = {};");
            });
            Assert.AreEqual(originalPin, PluginArchive.IdentifyType(codeOnly, Report));

            await using var runtime = NewRuntime(root.FullName);
            runtime.Load();
            var preset = WorkspaceIds.New();
            runtime.Install(consumer, false);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireScope("consumer", preset));
            runtime.Install(provider, false);
            runtime.RequireScope("consumer", preset);
            runtime.SetScope("provider", PluginScope.Include(WorkspaceIds.New()));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireScope("consumer", preset));
            runtime.SetScope("provider", PluginScope.Include(preset));
            runtime.RequireScope("consumer", preset);
            runtime.Install(codeOnly, false);
            runtime.RequireScope("consumer", preset);
            runtime.Install(changed, false);
            runtime.RequireScope("provider", preset);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireScope("consumer", preset));
            runtime.Install(provider, false);
            runtime.RequireScope("consumer", preset);
        }
        finally { root.Delete(true); }
    }

    private static PluginRuntime NewRuntime(string root) => new(root, new HostPort(_ => { }),
        _ => { }, (_, _, _, _, _) => throw new AssertFailedException());

    private static string PublishProvider(string root, string folder, X509Certificate2 signer, int version = 1,
        string note = "A signed report.", string visibility = "public", string? group = null,
        string amountType = "number", byte[]? reportImage = null)
    {
        var meta = Metadata("Reports", note, Access(visibility));
        meta["version"] = version;
        var reports = reportImage ?? SkillDocumentation.Create(meta, [], [], [Alias(Report, "{ amount: " + Amount + "; note: string }")], [Import(Amount)]);
        var fields = SkillDocumentation.Create(Metadata("Fields", "Report fields."), [], [], [Alias(Amount, amountType)]);
        return Publish(root, folder, "provider", ProviderPackage, signer, [("reports", reports), ("fields", fields)], group: group);
    }

    private static string PublishConsumer(string root, string folder, X509Certificate2 signer, string proof, JsonObject pin,
        string? group = null, bool runtimePeer = false, JsonObject? extraAsset = null)
    {
        var type = pin.GetString("id");
        var package = TypeIdentifier.Parse(type).Package;
        var skill = SkillDocumentation.Create(Metadata("Consumer", "Echo reports."),
            [ActionRow("echo", "Echo a report.", type, ("payload", type))], [HookRow("reportReady", "Report ready.", type)],
            importedTypes: [pin]);
        return Publish(root, folder, "consumer", ConsumerPackage, signer, [("consumer", skill)],
            (proof, package), group, runtimePeer ? package : null, extraAsset);
    }

    private static string Publish(string root, string folder, string id, string package, X509Certificate2 signer,
        (string Asset, byte[] Bytes)[] skills, (string Path, string Package)? proof = null,
        string? group = null, string? runtimePeer = null, JsonObject? extraAsset = null)
    {
        var manifest = new JsonObject
        {
            ["id"] = id, ["name"] = id, ["packageName"] = package, ["apiVersion"] = 2, ["entry"] = "index.js",
            ["assets"] = new JsonArray(), ["skills"] = new JsonArray()
        };
        if (group is not null) manifest["groupId"] = group;
        if (runtimePeer is not null) manifest["dependencies"] = new JsonArray(runtimePeer);
        foreach (var (asset, _) in skills)
        {
            manifest.GetArray("skills").Add(AssetUrlValue.Write($"minirp://assets/{package}/{asset}"));
            manifest.GetArray("assets").Add(new JsonObject
            {
                ["id"] = asset, ["type"] = "file", ["accessibility"] = "public",
                ["path"] = asset + ".library", ["mimeType"] = "application/vnd.sqlite3"
            });
        }
        if (extraAsset is not null) manifest.GetArray("assets").Add(extraAsset);
        return Pack(root, folder, signer, manifest.ToJsonString(), """
            globalThis.skills = { Consumer: {
                async echo({payload}) {
                    return payload.note === "invalid-result" ? {...payload, amount: false} : payload;
                }
            } };
            """, directory =>
            {
                foreach (var (asset, bytes) in skills) File.WriteAllBytes(Path.Combine(directory, asset + ".library"), bytes);
                if (proof is not { } supplied) return;
                Directory.CreateDirectory(Path.Combine(directory, "type-dependencies"));
                File.Copy(supplied.Path, Path.Combine(directory, ProofPath(supplied.Package)));
            });
    }

    private static string ProofPath(string package) => "type-dependencies/" + package + ".plugin";

    private static JsonObject Access(string visibility) => new() { ["visibility"] = visibility, ["plugins"] = new JsonArray("*") };

    private static JsonObject Pin(string path, string id)
    {
        var pin = PluginArchive.IdentifyType(path, id);
        return new() { ["id"] = pin.Id, ["signer"] = pin.Signer, ["version"] = pin.Version, ["digest"] = pin.Digest };
    }

    private static void AssertPackFailure(Action attempt, string message)
    {
        var failure = Assert.ThrowsExactly<InvalidDataException>(attempt);
        StringAssert.Contains(failure.Message, message);
    }

    private static void EditSigned(string path, X509Certificate2 signer, Action<ZipArchive> edit)
    {
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update)) edit(archive);
        byte[] payload;
        using (var archive = ZipFile.OpenRead(path)) payload = PluginSignature.Payload(archive).Bytes;
        using var output = ZipFile.Open(path, ZipArchiveMode.Update);
        output.GetEntry(PluginSignature.EntryName)!.Delete();
        using var signature = output.CreateEntry(PluginSignature.EntryName).Open();
        signature.Write(PluginSignature.Sign(payload, signer));
    }
}
