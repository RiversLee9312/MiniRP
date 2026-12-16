using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RoomMigrationTests
{
    private DirectoryInfo root = null!;
    private readonly string preset = WorkspaceIds.New();
    private readonly string room = WorkspaceIds.New();
    private string DirectoryPath => Path.Combine(root.FullName, "conversations", preset, room);
    private string Source => DirectoryPath + ".json";
    private string Target => DirectoryPath + ".library";

    [TestInitialize]
    public void Initialize()
    {
        root = Directory.CreateTempSubdirectory();
        Directory.CreateDirectory(DirectoryPath);
    }

    [TestCleanup]
    public void Cleanup() => root.Delete(recursive: true);

    private void Migrate(CancellationToken token = default) =>
        Workspace.MigrateRoom(root.FullName, preset, room, token);

    [TestMethod]
    public void MigrationPreservesHistoryWithoutLoadingPresetOrRestoringJournal()
    {
        var journal = Path.Combine(DirectoryPath, RunTraceJournal.FileName);
        File.WriteAllText(journal, "incomplete trace");
        var document = new JsonObject { ["id"] = room, ["mode"] = "ensemble", ["messages"] = new JsonArray() };
        var blocks = new JsonArray();
        for (var i = 0; i <= RoomLibrary.PageSize; i++)
            blocks.Add(new JsonObject { ["id"] = i.ToString(), ["content"] = "text" });
        document["blocks"] = blocks;
        var source = document.ToJsonString();
        File.WriteAllText(Source, source);
        File.SetLastWriteTimeUtc(Source, DateTime.UtcNow.AddDays(-14));
        var modified = File.GetLastWriteTimeUtc(Source);
        Migrate();
        Assert.IsFalse(File.Exists(Source));
        Assert.AreEqual(source, File.ReadAllText(Path.Combine(DirectoryPath, "migration", "room-v1.json")));
        Assert.AreEqual(modified, File.GetLastWriteTimeUtc(Target));
        Assert.AreEqual("incomplete trace", File.ReadAllText(journal));
        Assert.IsTrue(JsonNode.DeepEquals(document, RoomLibrary.Read(Target)));

        File.WriteAllText(Source, "{}");
        Migrate();
        Assert.IsTrue(JsonNode.DeepEquals(document, RoomLibrary.Read(Target)));
    }

    [TestMethod]
    public void PythonImportKeepsOriginalBackupAndCanBeOpenedAfterRestart()
    {
        Directory.CreateDirectory(Path.Combine(root.FullName, "presets"));
        PresetLibrary.Write(root.FullName, preset, Workspace.Default());
        var original = Path.Combine(DirectoryPath, "migration", "python-v1.json");
        AtomicFile.Write(original, """{"id":"before-id-migration"}""");
        AtomicFile.Write(Path.Combine(root.FullName, "world_state.json"),
            new JsonObject { ["presets"] = new JsonObject { [preset] = new JsonObject { ["phase"] = "prior" } } }.ToJsonString());
        File.WriteAllText(Source, """{"chat":{"history":[{"role":"user","content":"hello"}]}}""");
        Migrate();
        Assert.AreEqual("""{"id":"before-id-migration"}""", File.ReadAllText(original));
        var reopened = new Workspace(root.FullName, seedDefaultPreset: false);
        reopened.Select(preset, room);
        Assert.IsTrue(reopened.HistoryDeferred);
        Assert.AreEqual("prior", reopened.State.GetString("phase"));
        Assert.AreEqual("hello", reopened.Chat.GetArray("messages")[0].GetString("content"));
        Assert.AreEqual("user", reopened.Chat.GetArray("blocks")[0].GetString("kind"));
    }

    [TestMethod]
    public void CancellationAndInvalidHistoryLeaveSourceAvailableForRetry()
    {
        const string damaged = """{"chat":{},"messages":"invalid"}""";
        File.WriteAllText(Source, damaged);
        Assert.ThrowsExactly<OperationCanceledException>(() => Migrate(new CancellationToken(canceled: true)));
        Assert.ThrowsExactly<InvalidDataException>(() => Migrate());
        Assert.IsFalse(File.Exists(Target));
        Assert.AreEqual(damaged, File.ReadAllText(Source));
        File.WriteAllText(Source, "{}");
        Migrate();
        Assert.IsTrue(File.Exists(Target));
        Assert.IsFalse(File.Exists(Source));
    }
}
