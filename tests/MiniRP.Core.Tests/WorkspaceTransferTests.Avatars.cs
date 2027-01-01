using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceTransferTests
{
    private static JsonObject AvatarCommand(Workspace world, string scene = "") => new()
    {
        ["preset"] = world.PresetId, ["chat"] = world.ChatId, ["conversation"] = scene,
        ["avatar"] = new JsonObject
        {
            ["mime"] = "image/png",
            ["base64"] = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
        }
    };

    [TestMethod]
    [DataRow(false, "room")]
    [DataRow(true, "room")]
    [DataRow(true, "save")]
    public async Task ClearedChatAvatarsFollowOnlyTheCapturedRoomAndScene(bool ensemble, string kind)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(root.FullName);
            var preset = ensemble ? ExtensionTestFixtures.WriteEnsemblePreset(source.Root) : source.InitialPreset().Id;
            source.Select(preset, null);
            var hub = ensemble ? new EnsembleConversation(source) : null;
            var room = source.ChatId;
            var request = AvatarCommand(source);
            var changed = await ChatAvatars.Set(source, hub, request, ct);
            var avatar = changed.GetObject("avatar");
            var scene = hub?.List()[0].GetString("id") ?? "";
            var child = ensemble ? (await ChatAvatars.Set(source, hub, AvatarCommand(source, scene), ct)).GetObject("avatar") : null;
            using var catalog = new WorkspaceCatalog(source);
            Assert.IsTrue(JsonNode.DeepEquals(avatar, catalog.Page(preset, 0, 10)[0]?["avatar"]));
            Assert.IsTrue(JsonNode.DeepEquals(avatar, source.ChatEntries(preset).Single()?["avatar"]));
            if (hub is not null)
            {
                Assert.IsTrue(JsonNode.DeepEquals(child, hub.PlayerOverview()[0]?["avatar"]));
                Assert.IsNull(hub.List()[0]?["avatar"]);
                Assert.IsNull(hub.PlayerOverview()[1]?["avatar"]);
            }
            var version = ConversationVersions.Capture(source, new Dictionary<string, AgentSession>());
            source.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "first", ["version"] = version, ["content"] = "Hello"
            });
            request["avatar"] = null;
            await ChatAvatars.Set(source, hub, request, ct);
            if (ensemble)
            {
                request["conversation"] = scene;
                await ChatAvatars.Set(source, hub, request, ct);
            }
            var archive = Path.Combine(source.Root, "images.zip");
            await using var runtime = Runtime(source);
            await new WorkspaceTransfer(source, runtime, catalog: catalog).Export(kind, preset, room, "", archive, ct);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            await new WorkspaceTransfer(target, plugins).Import(kind, archive, ct);
            target.Select(preset, room);
            Assert.IsNull(ChatAvatars.Entry(target.Chat));
            var branch = ConversationVersions.Fork(target, "first", [], false, true);
            target.Select(preset, branch.Id);
            Assert.IsTrue(JsonNode.DeepEquals(avatar, ChatAvatars.Entry(target.Chat)));
            using var history = new WorkspaceCatalog(target);
            var open = AvatarCommand(target);
            var restored = ensemble ? new EnsembleConversation(target) : null;
            open["url"] = MessageAttachments.AssetUrl(avatar);
            Assert.ThrowsExactly<ArgumentException>(() => ChatAvatars.Open(history, target, restored, plugins, open));
            open["url"] = AssetUrlValue.Write(MessageAttachments.AssetUrl(avatar));
            Assert.AreEqual("image/png", ChatAvatars.Open(history, target, restored, plugins, open).GetString("mimeType"));
            if (restored is not null && child is not null)
            {
                Assert.IsTrue(JsonNode.DeepEquals(child, restored.PlayerAvatar(scene)));
                open["conversation"] = scene;
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => ChatAvatars.Open(history, target, restored, plugins, open));
                open["url"] = AssetUrlValue.Write(MessageAttachments.AssetUrl(child));
                Assert.AreEqual("image/png", ChatAvatars.Open(history, target, restored, plugins, open).GetString("mimeType"));
                open["conversation"] = "";
                open["url"] = AssetUrlValue.Write(MessageAttachments.AssetUrl(avatar));
            }
            target.Select(preset, room);
            Assert.AreEqual("image/png", ChatAvatars.Open(history, target, null, plugins, open).GetString("mimeType"));
            open["chat"] = room;
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => ChatAvatars.Open(history, target, null, plugins, open));

            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
                zip.GetEntry("attachments/" + avatar.GetString("id"))!.Delete();
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new WorkspaceTransfer(target, plugins).Import(kind, archive, ct));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ChatAvatarRejectsStaleOrUntrustedTargetsAndMalformedUploadsBeforeWriting()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(ExtensionTestFixtures.WriteEnsemblePreset(world.Root), null);
            var hub = new EnsembleConversation(world);
            var scene = hub.List()[0].GetString("id");
            var ct = TestContext.CancellationToken;
            foreach (var key in new[] { "preset", "chat", "conversation", "_plugin", "_character_origin" })
            {
                var invalid = AvatarCommand(world);
                invalid[key] = WorkspaceIds.New();
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => ChatAvatars.Set(world, hub, invalid, ct));
            }
            foreach (var data in new[] { "", "!", "dGV4dA==", new string('A', 6 * 1024 * 1024) })
            {
                var invalid = AvatarCommand(world);
                invalid.GetObject("avatar")["base64"] = data;
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => ChatAvatars.Set(world, hub, invalid, ct));
            }
            var missing = AvatarCommand(world);
            missing.Remove("avatar");
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => ChatAvatars.Set(world, hub, missing, ct));
            hub.Chat(scene).GetObject("members").Remove(hub.PlayerId);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => ChatAvatars.Set(world, hub, AvatarCommand(world, scene), ct));
            Assert.IsNull(ChatAvatars.Entry(world.Chat));
            var folder = Path.Combine(world.Root, "attachments");
            Assert.IsFalse(Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any());
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task AvatarArchiveRejectsForgedReferencesAndBrokenImageDataBeforePublication()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(root.FullName);
            var preset = ExtensionTestFixtures.WriteEnsemblePreset(source.Root);
            source.Select(preset, null);
            var hub = new EnsembleConversation(source);
            var scene = hub.List()[0].GetString("id");
            var child = hub.Chat(scene);
            var entry = (await ChatAvatars.Set(source, hub, AvatarCommand(source), ct)).GetObject("avatar");
            child[ChatAvatars.Key] = entry.DeepClone();
            var version = ConversationVersions.Capture(source, new Dictionary<string, AgentSession>());
            source.Chat.GetArray("blocks").AddNode(new JsonObject { ["version"] = version });
            var archive = Path.Combine(source.Root, "images.zip");
            await using var runtime = Runtime(source);
            var transfer = new WorkspaceTransfer(source, runtime);
            Task Export()
            {
                source.Save();
                return transfer.Export("room", preset, source.ChatId, "", archive, ct);
            }
            foreach (var malformed in new JsonNode[] { new JsonArray(), new JsonObject(),
                new JsonObject { ["id"] = entry.GetString("id"), ["mime"] = "image/webp" } })
            {
                child[ChatAvatars.Key] = malformed;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
            }
            child[ChatAvatars.Key] = entry.DeepClone();
            var directory = ConversationVersions.VersionRoot(source, version);
            foreach (var name in new[] { "avatar.json", "chats.library" })
            {
                var path = Path.Combine(directory, name);
                if (name == "chats.library")
                {
                    var manifest = path + VersionBlocks.Extension;
                    var original = File.ReadAllBytes(manifest);
                    File.WriteAllText(manifest, "null");
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
                    File.WriteAllBytes(manifest, original);
                    continue;
                }
                var originalJson = JsonValues.Serialize(ConversationVersions.Read(path));
                ConversationStorage.WriteWorld(path, "null");
                await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
                ConversationStorage.WriteWorld(path, originalJson);
            }
            await Export();
            var target = new Workspace(Path.Combine(root.FullName, "destination"), false);
            await using var plugins = Runtime(target);
            foreach (var length in new[] { 0, 32, PresetAvatars.MaxBytes + 1 })
            {
                using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
                {
                    var name = "attachments/" + entry.GetString("id");
                    zip.GetEntry(name)!.Delete();
                    using var output = zip.CreateEntry(name).Open();
                    output.Write(new byte[length]);
                }
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new WorkspaceTransfer(target, plugins).Import("room", archive, ct));
                Assert.IsFalse(RoomLibrary.Exists(Path.Combine(target.Root, "conversations", preset, source.ChatId + ".json")));
            }
            File.Delete(archive);
            File.Delete(Path.Combine(source.Root, "attachments", entry.GetString("id")));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
        }
        finally { root.Delete(true); }
    }
}
