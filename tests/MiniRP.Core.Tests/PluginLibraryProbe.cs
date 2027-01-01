using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiniRP.Core.Tests;

// Observe the durable result of asynchronous hooks through the same container and library format.
internal sealed class PluginLibraryProbe(string root, string package, X509Certificate2 certificate, string id)
{
    internal const string Source = """
        async function sessionView(api, view, options = {}, edit) {
            const url = await api.Storage.getLibraryAssetURL("sessions", {view, ...options});
            await using db = edit ? await api.Library.modify(url) : await api.Library.read(url);
            const records = db.tables.records;
            const selected = Selector.where(Selector.key().eq("value")).select(records);
            const result = ["presets", "rooms", "chats", "session"].includes(view)
                ? await Selector.all().select(records).result() : (await selected.result())[0];
            if (edit) {
                Object.assign(result, edit);
                await Transform.set(Selector.value(), result).apply(selected);
            }
            await db.finish();
            return result;
        }
        async function fixtureRecord(api, {scope, key, content, expected_revision}) {
            if (api.db || api.settings) throw new Error("Legacy storage API available.");
            const container = await api.Storage.getContainerAssetURL("plugin", {});
            const file = await api.ContainerFS.getFile(container, "probe.library", {create:true});
            const url = await api.ContainerFS.open(file, ["read", "write"]);
            try {
                const view = await api.Library.read(url);
                const version = view.schema().version;
                await view.finish();
                const allow = {status:"allowed"};
                await using db = version === 0
                    ? await api.Library.init(url, {
                        version:1, access:{read:allow, modify:allow, upgrade:allow, watch:allow},
                        tables:{results:{access:{read:allow, insert:allow, update:allow, remove:allow,
                            removeAll:allow, rows:Selector.all()}, fields:{}, indexes:{}}}
                    })
                    : await api.Library.modify(url);
                const address = api.environment[scope] + "/" + key;
                const selected = Selector.where(Selector.key().eq(address)).select(db.tables.results);
                const [prior] = await selected.result();
                if (content === undefined) return prior ?? {missing:true};
                const revision = prior?.revision ?? 0;
                if (expected_revision !== undefined && expected_revision !== revision) throw new Error("Conflict.");
                const result = {content, revision: revision + 1};
                if (prior) await Transform.set(Selector.value(), result).apply(selected);
                else await Transform.insert(result, address).apply(db.tables.results);
                await db.finish();
                return address;
            } finally { await api.ContainerFS.close(url); }
        }

        """;

    internal string? Get(string key)
    {
        var owner = package + "." + certificate.GetCertHashString(HashAlgorithmName.SHA256);
        using var fs = new ContainerFS(Path.Combine(root, "plugins", "storage"));
        try
        {
            var file = fs.Get(owner, fs.Container(owner), "probe.library", false, false);
            var path = fs.Open(owner, file, ResourceAccess.Read).Path;
            // Poll via SQLite's read-only snapshot. Taking a ContainerFS lease here would
            // cause a concurrently opening fixture writer to fail instead of making progress.
            using (var snapshot = MemoryDb.ReadOnly(path))
                if (snapshot.Query("PRAGMA user_version").Single()["user_version"] == "0") return null;
            using var db = new LibraryDb(path, false);
            db.Begin(["results"], "readonly");
            return db.Get("results", id + "/" + key)?.GetString("content");
        }
        catch (IOException) { return null; } // The fixture has not created its file yet.
    }
}
