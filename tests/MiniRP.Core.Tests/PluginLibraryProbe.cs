using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiniRP.Core.Tests;

// Observe the durable result of asynchronous hooks through the same container and library format.
internal sealed class PluginLibraryProbe(string root, string package, X509Certificate2 certificate, string id)
{
    internal const string Source = """
        async function sessionView(api, view, options = {}, edit) {
            const url = await api.Storage.getLibrary("sessions", {view, ...options});
            await using db = edit ? await api.Library.transform(url) : await api.Library.read(url);
            const store = db.store("records");
            const result = ["presets", "rooms", "chats", "session"].includes(view)
                ? await store.getAll() : await store.get("value");
            if (edit) { Object.assign(result, edit); await store.put(result, "value"); }
            await db.finish();
            return result;
        }
        async function fixtureRecord(api, {scope, key, content, expected_revision}) {
            if (api.db || api.settings) throw new Error("Legacy storage API available.");
            const container = await api.Storage.getContainer("plugin");
            const file = await api.ContainerFS.getFile(container, "probe.library", {create:true});
            const url = await api.ContainerFS.open(file, ["read", "write"]);
            try {
                await using db = await api.Library.transform(url);
                if (db.version === 0) await (await db.upgrade(1)).createStore("results");
                const address = api.environment[scope] + "/" + key;
                const prior = await db.get("results", address);
                if (content === undefined) return prior ?? {missing:true};
                const revision = prior?.revision ?? 0;
                if (expected_revision !== undefined && expected_revision !== revision) throw new Error("Conflict.");
                const result = await db.put("results", {content, revision: revision + 1}, address);
                await db.finish();
                return result;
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
