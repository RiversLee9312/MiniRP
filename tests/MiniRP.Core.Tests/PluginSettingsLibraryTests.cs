using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginSettingsLibraryTests
{
    private static string Manifest(string id, string package, string settings) => """
        {"id":"__ID__","name":"Preferences","packageName":"__PACKAGE__","apiVersion":2,"entry":"index.js",
         "settings":__SETTINGS__,
         "actions":{"handlers":{
           "read":"read","write":"write","invalid":"invalid","raw":"raw","ordinary":"ordinary"}}}
        """.Replace("__ID__", id).Replace("__PACKAGE__", package).Replace("__SETTINGS__", settings);

    private const string Script = """
        function change(db, key, value) {
            const setting = Selector.where(Selector.key().eq(key)).select(db.tables.settings);
            return Transform.set(Selector.value(), value).apply(setting);
        }
        globalThis.handlers = {
          async read(event, api) {
            const root = await api.Storage.getContainerAssetURL("plugin", {});
            const file = await api.ContainerFS.getFile(root, "settings.library");
            const asset = await api.ContainerFS.open(file, ["read"]);
            try {
              await using db = await api.Library.read(asset);
              return {
                flag: (await Selector.where(Selector.key().eq("flag")).select(db.tables.settings).result())[0],
                mode: (await Selector.where(Selector.key().eq("mode")).select(db.tables.settings).result())[0],
                note: (await Selector.where(Selector.key().eq("note")).select(db.tables.settings).result())[0]
              };
            } finally { await api.ContainerFS.close(asset); }
          },
          async write(event, api) {
            const root = await api.Storage.getContainerAssetURL("plugin", {});
            const file = await api.ContainerFS.getFile(root, "settings.library");
            const asset = await api.ContainerFS.open(file, ["read", "write"]);
            try {
              await using db = await api.Library.modify(asset);
              await change(db, "flag", true);
              await change(db, "mode", "b");
              await change(db, "note", "from plugin");
              await db.finish();
            } finally { await api.ContainerFS.close(asset); }
            return true;
          },
          async invalid(event, api) {
            const root = await api.Storage.getContainerAssetURL("plugin", {});
            const file = await api.ContainerFS.getFile(root, "settings.library");
            const asset = await api.ContainerFS.open(file, ["read", "write"]);
            let error = "";
            try {
              await using db = event.kind === "upgrade"
                ? await api.Library.upgrade(asset)
                : await api.Library.modify(asset);
              if (event.kind === "clear") await Transform.delete().apply(db.tables.settings, {all:true});
              else if (event.kind === "wrong-type") await change(db, "flag", "yes");
              else if (event.kind === "bad-choice") await change(db, "mode", "c");
              else if (event.kind === "too-long") await change(db, "note", "x".repeat(16001));
              else if (event.kind === "unknown-key") await Transform.insert(true, "hidden").apply(db.tables.settings);
              await db.finish();
            } catch (errorCaught) {
              error = String(errorCaught?.message ?? errorCaught);
            } finally { await api.ContainerFS.close(asset); }
            return error;
          },
          async raw(event, api) {
            const root = await api.Storage.getContainerAssetURL("plugin", {});
            const file = await api.ContainerFS.getFile(root, "settings.library");
            const asset = await api.ContainerFS.open(file, ["read", "write"]);
            let writeError = "";
            let readError = "";
            let removeError = "";
            try {
              try { await api.Assets.write(asset, new Uint8Array([1, 2, 3])); }
              catch (error) { writeError = String(error?.message ?? error); }
              try {
                const data = await api.Assets.read(asset);
                readError = data.bytes ? "leaked" : "empty";
              } catch (error) { readError = String(error?.message ?? error); }
            } finally { await api.ContainerFS.close(asset); }
            try { await api.ContainerFS.remove(file); }
            catch (error) { removeError = String(error?.message ?? error); }
            return {
              writeError, readError, removeError,
              files: (await api.ContainerFS.entries(root)).map(entry => entry.name).sort()
            };
          },
          async ordinary(event, api) {
            const root = await api.Storage.getContainerAssetURL("plugin", {});
            const file = await api.ContainerFS.getFile(root, "data.bin", { create: true });
            const asset = await api.ContainerFS.open(file, ["read", "write"]);
            try {
              await api.Assets.write(asset, new Uint8Array([7, 8, 9]));
              const data = await api.Assets.read(asset);
              return data.bytes[2];
            } finally { await api.ContainerFS.close(asset); }
          }
        };
        """;

    private const string Settings = """
        [
          {"key":"flag","title":"Flag","type":"boolean","default":false},
          {"key":"mode","title":"Mode","type":"choice","options":[
            {"value":"a","title":"A"},{"value":"b","title":"B"}],"default":"a"},
          {"key":"note","title":"Note","type":"text","default":"hello"}
        ]
        """;

    private static JsonObject Setting(PluginRuntime runtime, string preset, string plugin, string key) =>
        runtime.Settings(preset).OfType<JsonObject>()
            .SelectMany(item => item.GetArray("items").OfType<JsonObject>().Prepend(item))
            .First(item => item.GetString("plugin") == plugin && item.GetString("key") == key);

    private static async Task<JsonNode?> Invoke(PluginRuntime runtime, string archive, string packageName, string root,
        string preset, string action, JsonObject input, CancellationToken ct) =>
        await runtime.Debug(archive, root, preset, "minirp://hooks/" + packageName + "/" + action, input, ct);

    [TestMethod]
    public async Task ManagedSettingsLibraryAllowsHostAndPluginTransactionsButRejectsRawAndInvalidWrites()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(folder.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var archive = Pack(folder.FullName, "prefs", signer,
                Manifest("prefs", "example.prefs", Settings), Script);
            runtime.Install(archive, inspect: false);
            var preset = WorkspaceIds.New();
            var environment = new JsonObject { ["preset"] = preset };

            Assert.IsFalse(Setting(runtime, preset, "prefs", "flag").GetBoolean("value"));
            Assert.AreEqual("a", Setting(runtime, preset, "prefs", "mode").GetString("value"));
            Assert.AreEqual("hello", Setting(runtime, preset, "prefs", "note").GetString("value"));

            var initial = await Invoke(runtime, archive, "example.prefs", folder.FullName, preset, "read", new(), timeout.Token);
            Assert.IsFalse(initial!.GetBoolean("flag"));
            Assert.AreEqual("a", initial.GetString("mode"));

            runtime.SetSetting("prefs", "flag", JsonValue.Create(true), environment);
            var updated = await Invoke(runtime, archive, "example.prefs", folder.FullName, preset, "read", new(), timeout.Token);
            Assert.IsTrue(updated!.GetBoolean("flag"));
            Assert.ThrowsExactly<ArgumentException>(() =>
                runtime.SetSetting("prefs", "mode", JsonValue.Create("c"), environment));
            Assert.ThrowsExactly<ArgumentException>(() =>
                runtime.SetSetting("prefs", "note", JsonValue.Create(new string('x', 16001)), environment));

            Assert.IsTrue((await Invoke(runtime, archive, "example.prefs", folder.FullName, preset, "write", new(), timeout.Token))!.GetValue<bool>());
            Assert.IsTrue(Setting(runtime, preset, "prefs", "flag").GetBoolean("value"));
            Assert.AreEqual("b", Setting(runtime, preset, "prefs", "mode").GetString("value"));
            Assert.AreEqual("from plugin", Setting(runtime, preset, "prefs", "note").GetString("value"));

            foreach (var kind in new[] { "wrong-type", "bad-choice", "too-long", "unknown-key", "clear", "upgrade" })
            {
                var message = (await Invoke(runtime, archive, "example.prefs", folder.FullName, preset, "invalid",
                    new() { ["kind"] = kind }, timeout.Token))!.GetValue<string>();
                Assert.IsFalse(string.IsNullOrEmpty(message), "Invalid settings write should fail: " + kind);
            }
            Assert.IsTrue(Setting(runtime, preset, "prefs", "flag").GetBoolean("value"));
            Assert.AreEqual("b", Setting(runtime, preset, "prefs", "mode").GetString("value"));
            Assert.AreEqual("from plugin", Setting(runtime, preset, "prefs", "note").GetString("value"));

            var raw = (await Invoke(runtime, archive, "example.prefs", folder.FullName, preset, "raw", new(), timeout.Token))!.AsObject();
            Assert.IsFalse(string.IsNullOrEmpty(raw.GetString("writeError")));
            Assert.AreNotEqual("leaked", raw.GetString("readError"));
            Assert.IsFalse(string.IsNullOrEmpty(raw.GetString("readError")));
            Assert.IsFalse(string.IsNullOrEmpty(raw.GetString("removeError")));
            CollectionAssert.Contains(raw.GetArray("files").Select(item => item!.GetValue<string>()).ToArray(), "settings.library");
            Assert.AreEqual("from plugin", Setting(runtime, preset, "prefs", "note").GetString("value"));

            Assert.AreEqual(9, (await Invoke(runtime, archive, "example.prefs", folder.FullName, preset, "ordinary", new(), timeout.Token))!.GetValue<int>());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task InvalidActiveSettingsLibraryIsRepairedWithRetainedBackupAndDoesNotBreakOtherPlugins()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(folder.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var package = runtime.Install(Pack(folder.FullName, "prefs", signer,
                Manifest("prefs", "example.prefs", Settings), Script), inspect: false);
            var otherSettings = """
                [{"key":"flag","title":"Other","type":"boolean","default":true}]
                """;
            runtime.Install(Pack(folder.FullName, "other", signer,
                Manifest("other", "example.other", otherSettings), "globalThis.handlers = {};"), inspect: false);
            var preset = WorkspaceIds.New();
            Assert.IsFalse(Setting(runtime, preset, "prefs", "flag").GetBoolean("value"));
            Assert.IsTrue(Setting(runtime, preset, "other", "flag").GetBoolean("value"));

            using var fs = new ContainerFS(Path.Combine(folder.FullName, "plugins", "storage"));
            var file = fs.Get(package.StorageKey, fs.Container(package.StorageKey), "settings.library", false, false);
            var path = fs.Open(package.StorageKey, file, ResourceAccess.Read).Path;
            using (var raw = new LibraryDb(path, true))
            {
                raw.Begin(["settings"], "readwrite");
                raw.Put("settings", "flag", JsonValue.Create("broken"));
                raw.Put("settings", "hidden", JsonValue.Create(true));
                raw.Commit();
            }
            Assert.IsFalse(Setting(runtime, preset, "prefs", "flag").GetBoolean("value"));
            Assert.AreEqual("a", Setting(runtime, preset, "prefs", "mode").GetString("value"));
            Assert.IsTrue(Setting(runtime, preset, "other", "flag").GetBoolean("value"));
            var backup = Path.Combine(folder.FullName, "plugins", "data", package.StorageKey, "settings.library.before-repair");
            Assert.IsTrue(File.Exists(backup));
            using (var preserved = new LibraryDb(backup, false))
            {
                preserved.Begin(["settings"], "readonly");
                Assert.AreEqual("broken", preserved.Get("settings", "flag")!.GetValue<string>());
                Assert.IsTrue(preserved.Get("settings", "hidden")!.GetValue<bool>());
                preserved.Commit();
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task InvalidLegacySettingsMigrateToDefaultsAndRemainReadableInTheirOriginalJournal()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(folder.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var package = runtime.Install(Pack(folder.FullName, "prefs", signer,
                Manifest("prefs", "example.prefs", Settings), Script), inspect: false);
            var legacy = Path.Combine(folder.FullName, "plugins", "data", package.StorageKey, "settings.sqlite");
            using (var old = new MemoryDb(legacy))
            {
                old.Write("setting/flag", "true", internalWrite: true);
                old.Write("setting/mode", "\"missing-option\"", internalWrite: true);
                old.Write("setting/note", "not json", internalWrite: true);
            }
            var preset = WorkspaceIds.New();
            Assert.IsTrue(Setting(runtime, preset, "prefs", "flag").GetBoolean("value"));
            Assert.AreEqual("a", Setting(runtime, preset, "prefs", "mode").GetString("value"));
            Assert.AreEqual("hello", Setting(runtime, preset, "prefs", "note").GetString("value"));
            using var preserved = MemoryDb.ReadOnly(legacy);
            Assert.AreEqual("\"missing-option\"", preserved.Get("setting/mode"));
            Assert.AreEqual("not json", preserved.Get("setting/note"));
        }
        finally { folder.Delete(true); }
    }
}
