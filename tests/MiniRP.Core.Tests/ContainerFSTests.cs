namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ContainerFSTests
{
    [TestMethod]
    public void GrantChainRechecksOriginalPresetAndAllSignersOnEveryUse()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(dir.FullName);
            var available = new HashSet<string> { "owner", "relay", "reader" };
            var scope = new ContainerFS.GrantContext(WorkspaceIds.New(), available.Contains);
            var file = fs.Get("owner", fs.Container("owner"), "notes", false, true);
            const ResourceAccess rights = ResourceAccess.Read | ResourceAccess.Ownership;
            var first = fs.Grant("owner", fs.Open("owner", file, rights), "relay", rights, scope);
            var second = fs.Grant("relay", fs.Resolve("relay", first, scope), "reader", ResourceAccess.Read, scope);
            var handle = fs.Resolve("reader", second, scope);
            Assert.IsTrue(fs.Use("reader", handle, ResourceAccess.Read, () => true));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Resolve("reader", second, scope with { Preset = WorkspaceIds.New() }));
            foreach (var signer in new[] { "relay", "owner", "reader" })
            {
                available.Remove(signer);
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Use("reader", handle, ResourceAccess.Read, () => true));
                available.Add(signer);
            }
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void DelegationRechecksStoredRightsAndRejectsMalformedOrUnscopedLegacyRows()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "containers.library");
            const ResourceAccess all = ResourceAccess.Read | ResourceAccess.Write | ResourceAccess.Ownership;
            var scope = new ContainerFS.GrantContext(WorkspaceIds.New(), _ => true);
            string parent, child;
            using (var fs = new ContainerFS(dir.FullName))
            {
                var file = fs.Get("owner", fs.Container("owner"), "notes", false, true);
                var source = fs.Open("owner", file, all);
                parent = fs.Grant("owner", source, "relay", all, scope);
                child = fs.Grant("relay", fs.Resolve("relay", parent, scope), "reader", ResourceAccess.Read, scope);
                var opened = fs.Resolve("reader", child, scope);
                using var db = MemoryDb.OpenScratch(path);
                foreach (var invalid in new object[] { (int)ResourceAccess.Read, (int)ResourceAccess.Ownership, 0, -1, 15, "invalid" })
                {
                    db.Execute("UPDATE grants SET rights=? WHERE recipient='relay'", invalid);
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Use("reader", opened, ResourceAccess.Read, () => true));
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Resolve("reader", child, scope));
                }
                db.Execute("UPDATE grants SET rights=? WHERE recipient='relay'", (int)all);
                db.Execute("UPDATE grants SET rights=? WHERE recipient='reader'", (int)ResourceAccess.Write);
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Use("reader", opened, ResourceAccess.Read, () => true));
                db.Execute("UPDATE grants SET rights=? WHERE recipient='reader'", (int)ResourceAccess.Read);
                Assert.IsTrue(fs.Use("reader", opened, ResourceAccess.Read, () => true));
            }
            using (var db = MemoryDb.OpenScratch(path))
                db.Execute("ALTER TABLE grants DROP COLUMN preset");
            for (var reopen = 0; reopen < 2; reopen++)
            {
                using var fs = new ContainerFS(dir.FullName);
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Resolve("reader", child, scope));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Resolve("relay", parent));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Resolve("relay", parent, scope with { Preset = "legacy" }));
            }
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void FailedAndInterruptedRemovalsPreserveLiveFilesAndGrants()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string grant, file, path;
            using (var fs = new ContainerFS(dir.FullName))
            {
                file = fs.Get("a", fs.Container("a"), "fixture", false, true);
                var handle = fs.Open("a", file, ResourceAccess.Read | ResourceAccess.Ownership);
                grant = fs.Grant("a", handle, "b", ResourceAccess.Read);
                path = handle.Path;
                File.WriteAllText(path, "retained");
                if (OperatingSystem.IsWindows())
                {
                    using var blocker = File.OpenRead(path);
                    Assert.ThrowsExactly<IOException>(() => fs.Change("a", file, null));
                    Assert.AreEqual(path, fs.Resolve("b", grant).Path);
                }
                File.Move(path, path + ".removing");
            }
            using (var fs = new ContainerFS(dir.FullName))
            {
                Assert.AreEqual("retained", File.ReadAllText(fs.Resolve("b", grant).Path));
                fs.Change("a", file, null);
                File.WriteAllText(path + ".removing", "committed");
            }
            using var reopened = new ContainerFS(dir.FullName);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.Resolve("b", grant));
            Assert.IsFalse(File.Exists(path + ".removing"));
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void GrantsAreBoundToFilesAndRecipientsAndCannotAmplifyAccess()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(dir.FullName);
            var volume = fs.Container("a");
            var file = fs.Get("a", volume, "data.library", false, true);
            const ResourceAccess all = ResourceAccess.Read | ResourceAccess.Write | ResourceAccess.Ownership;
            var owner = fs.Open("a", file, all);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Get("b", volume, "data.library", false, false));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Open("b", file, all));
            Assert.ThrowsExactly<ArgumentException>(() => fs.Get("a", volume, "../file", false, true));
            var admin = fs.Resolve("b", fs.Grant("a", owner, "b", ResourceAccess.Ownership));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Use("b", admin, ResourceAccess.Read, () => true));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Grant("b", admin, "c", ResourceAccess.Read));
            var link = fs.Grant("a", owner, "b", ResourceAccess.Read | ResourceAccess.Ownership);
            var delegateHandle = fs.Resolve("b", link);
            var child = fs.Grant("b", delegateHandle, "c", ResourceAccess.Read);
            var read = fs.Resolve("c", child);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Resolve("d", child));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Grant("c", read, "d", ResourceAccess.Read));
            using (new FileLease(read.Path, false))
            using (new FileLease(owner.Path, false))
            {
                Assert.ThrowsExactly<IOException>(() => new FileLease(owner.Path, true));
                Assert.ThrowsExactly<IOException>(() => fs.Change("a", file, null));
            }
            using (new FileLease(owner.Path, true))
                Assert.ThrowsExactly<IOException>(() => new FileLease(read.Path, false));
            fs.Revoke("a", owner, link);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Use("c", read, ResourceAccess.Read, () => true));
            fs.Change("a", file, null);
            Assert.AreNotEqual(file, fs.Get("a", volume, "data.library", false, true));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => fs.Use("a", owner, ResourceAccess.Write, () => true));
        }
        finally { dir.Delete(true); }
    }
}
