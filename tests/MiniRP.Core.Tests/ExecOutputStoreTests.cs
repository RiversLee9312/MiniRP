using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ExecOutputStoreTests
{
    [TestMethod]
    public void OversizedSegmentIsStoredAtomicallyWithTextPreviewAndReadableRange()
    {
        using var db = new MemoryDb(":memory:");
        var execId = WorkspaceIds.New();
        var blocks = new List<JsonObject>();
        for (var index = 0; index < 20; index++)
        {
            var block = new JsonObject
            {
                ["type"] = ExecOutput.LogVerbose,
                ["text"] = $"entry-{index}-" + new string('x', 800)
            };
            blocks.Add(block);
            ExecOutputStore.Append(db, execId, index, JsonValues.Serialize(block), terminal: index == 19);
        }
        var projected = ExecOutputProjector.Project(db, execId, 0, blocks, 20, finished: true);
        Assert.IsTrue(projected.GetBoolean("truncated"));
        Assert.HasCount(0, projected.GetArray("output"));
        var preview = projected.GetString("preview");
        Assert.IsFalse(string.IsNullOrEmpty(preview));
        Assert.IsFalse(preview.Contains("\"type\"", StringComparison.Ordinal));
        Assert.IsTrue(preview.Contains("entry-0", StringComparison.Ordinal));
        var assetUrl = projected.GetString("assetUrl");
        StringAssert.StartsWith(assetUrl, ExecOutputStore.AssetUrlPrefix);
        var full = ExecOutputStore.Open(db, assetUrl).Text;
        var lines = full.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(20, lines);
        Assert.IsTrue(lines[0].Contains("entry-0", StringComparison.Ordinal));
        Assert.IsTrue(lines[^1].Contains("entry-19", StringComparison.Ordinal));
        var range = ExecOutputStore.Open(db, projected.GetString("rangeUrl")).Text;
        Assert.AreEqual(full + "\n", range);
        Assert.AreEqual(20, ExecOutputStore.ReadRange(db, execId, 0, 20).Blocks.Count);
        Assert.IsTrue(ExecOutputStore.ReadRange(db, execId, 0, 20).Finished);
    }

    [TestMethod]
    public void UncommittedAndMissingOutputRangesFailExplicitly()
    {
        using var db = new MemoryDb(":memory:");
        var execId = WorkspaceIds.New();
        var block = new JsonObject { ["type"] = ExecOutput.LogVerbose, ["text"] = "only-committed" };
        ExecOutputStore.Append(db, execId, 0, JsonValues.Serialize(block), terminal: false);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            ExecOutputStore.Open(db, ExecOutputStore.RangeUrl(execId, 0, 2)));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            ExecOutputStore.Open(db, ExecOutputStore.OutputUrl(WorkspaceIds.New())));
        Assert.ThrowsExactly<IOException>(() =>
            ExecOutputStore.Append(db, execId, 2, JsonValues.Serialize(block), terminal: false));
    }

    [TestMethod]
    public void PersistenceFailureDoesNotExposeUncommittedOutputAsSuccess()
    {
        var root = Directory.CreateTempSubdirectory("minirp-exec-persist-fail-");
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var execId = WorkspaceIds.New();
            using (var writable = new MemoryDb(path))
                ExecOutputStore.Ensure(writable, execId);
            using (var readOnly = MemoryDb.ReadOnly(path))
            {
                var output = new ExecOutput(execId, readOnly);
                output.AppendLog(false, "lost-log");
                Assert.IsNotNull(output.PersistenceFailure);
                Assert.IsTrue(output.IsCompleted);
                Assert.AreEqual(0, output.Count);
                output.AppendResult(JsonValue.Create("fake-success"), false);
                Assert.AreEqual(0, output.Count);
            }
            using var check = new MemoryDb(path);
            var persisted = ExecOutputStore.ReadRange(check, execId, 0, 16);
            Assert.IsEmpty(persisted.Blocks);
            Assert.IsFalse(persisted.Finished);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void PreviewKeepsUnicodeTextElementsIntact()
    {
        var text = string.Concat(Enumerable.Repeat("x\ud83d\ude00e\u0301", 30));
        var preview = ExecOutputProjector.Preview(text, 10);
        Assert.IsTrue(preview.EndsWith("\u2026", StringComparison.Ordinal));
        Assert.IsFalse(preview.Contains('\ufffd'));
        for (var index = 0; index < preview.Length; index++)
        {
            if (!char.IsHighSurrogate(preview[index])) continue;
            Assert.IsTrue(index + 1 < preview.Length && char.IsLowSurrogate(preview[index + 1]));
            index++;
        }
        Assert.AreEqual(10, System.Globalization.StringInfo.ParseCombiningCharacters(preview[..^1]).Length);
    }
}
