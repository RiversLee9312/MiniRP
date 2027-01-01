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

public sealed partial class CopilotConversationTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task EnsembleIdleNotifiesOnlyWithCopilotAndRetriesAfterAQuietTurn(bool copilotEnabled)
    {
        const string firstNotice = "The room is idle.";
        const string followUp = "The room is still idle after the previous notification.";
        const string pauseNotice = "Room playback paused.";
        const string resumeNotice = "Room playback resumed.";
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["copilot"] = new JsonObject { ["enabled"] = copilotEnabled };
        workspace.CommitConfig(config);

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var events = new List<JsonObject>();
        static bool Has(JsonObject item, string text) => item.GetString("body").Contains(text, StringComparison.Ordinal);
        void Poll()
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") != "http_request")
                {
                    Process(engine, item, scripts, timeout.Token);
                    events.Add(item);
                }
                else if (Offers(item, "roomProgress")) CompletePreparation(engine, item);
                else events.Add(item);
            }
        }
        async Task<JsonObject> Next(string kind, Func<JsonObject, bool>? match = null)
        {
            while (true)
            {
                Poll();
                var index = events.FindIndex(item => item.GetString("kind") == kind && (match is null || match(item)));
                if (index >= 0)
                {
                    var item = events[index];
                    events.RemoveAt(index);
                    return item;
                }
                await Task.Delay(8, timeout.Token);
            }
        }
        async Task NoIdleRequest()
        {
            var until = Environment.TickCount64 + 250;
            do
            {
                Poll();
                Assert.IsFalse(events.Any(item => Has(item, firstNotice) || Has(item, followUp)));
                await Task.Delay(8, timeout.Token);
            } while (Environment.TickCount64 < until);
        }
        async Task Silence(JsonObject request)
        {
            events.RemoveAll(item => item.GetString("kind") == "generating");
            Reply(engine, request, "");
            await Next("generating", item => item.GetString("agent") == "env" && !item.GetBoolean("value"));
        }

        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Next("loaded");
        var room = loaded.GetObject("chat").GetString("id");
        void Pause(bool paused) => engine.Dispatch(new()
            { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = paused });
        if (copilotEnabled)
        {
            var copilotRequest = await Next("http_request", item => Offers(item, "updateCopilotStatus"));
            await NoIdleRequest();
            Reply(engine, copilotRequest, "");
            var first = await Next("http_request", item => Has(item, firstNotice));
            Assert.IsTrue(HasSkill(first, "WorldState"), "The notification belongs to EnvAgent.");

            // Let the first reminder finish quietly while playback is paused.
            Pause(true);
            await Next("room_pause", item => item.GetBoolean("paused"));
            Reply(engine, first, "");
        }
        else Pause(true);

        var paused = await Next("http_request", item => Has(item, pauseNotice));
        await Silence(paused);
        await NoIdleRequest();
        Pause(false);
        var resumed = await Next("http_request", item => Has(item, resumeNotice));
        Assert.IsFalse(Has(resumed, followUp), "A reminder must wait for the EnvAgent's resume turn.");
        await Silence(resumed);

        if (copilotEnabled)
        {
            var recovery = await Next("http_request", item => Has(item, followUp));
            Assert.IsTrue(HasSkill(recovery, "WorldState"));
            await Silence(recovery);
        }
        await NoIdleRequest();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CopilotExplicitPrivateAudienceNeverFallsBackToSharedScene(bool privateRoute)
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["agentic_search"] = false;
        config["copilot"] = new JsonObject { ["enabled"] = true };
        config.GetObject("ensemble")["private_chat_group"] = privateRoute
            ? new JsonObject { ["name"] = "Private fixture", ["prompt"] = "Private exchanges stay with their audience." } : null;
        workspace.CommitConfig(config);
        workspace.Chat["_copilot"] = new JsonObject { ["started"] = true };
        workspace.Save();
        var room = workspace.ChatId;

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        const string blocked = "fixture-silver-magnet";
        const string delivered = "fixture-ceramic-needle";
        var events = new List<JsonObject>();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        async Task<JsonObject> Next(string kind, Func<JsonObject, bool>? match = null)
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    switch (item.GetString("kind"))
                    {
                        case "plugin_script" or "plugin_isolate_close": Process(engine, item, scripts, timeout.Token); break;
                        case "http_request" when Offers(item, "roomProgress"): CompletePreparation(engine, item); break;
                        default: events.Add(item); break;
                    }
                }
                var index = events.FindIndex(item => item.GetString("kind") == kind && (match is null || match(item)));
                if (index >= 0)
                {
                    var item = events[index];
                    events.RemoveAt(index);
                    return item;
                }
                await Task.Delay(8, timeout.Token);
            }
        }

        var loaded = await Next("loaded");
        var shared = loaded.GetArray("ensemble_chats").First(chat => chat.GetString("private_participant").Length == 0).GetString("id");
        await Next("copilot_state", item => item.GetBoolean("enabled"));
        engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset,
            ["text"] = "Tell Ada alone. Keep the shared scene out of it." });
        Task<JsonObject> Copilot() => Next("http_request", item => Offers(item, "updateCopilotStatus"));
        JsonObject ToolResult(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").Last(item => item.GetString("role") == "tool").GetString("content"));
        void Send(JsonObject request, string text, string audience, string? to = "ada")
        {
            var args = new JsonObject { ["chat"] = shared, ["text"] = text, ["audience"] = audience };
            if (to is not null) args["to"] = to;
            ReplyTool(engine, request, CodeMode.Name, new()
            {
                ["code"] = "try { return await api.Communications.chatSend(" + JsonValues.Serialize(args) +
                    "); } catch (error) { return error.toolResult; }"
            });
        }
        var turn = await Copilot();
        var response = CopilotResponseId(turn);
        ReplyTool(engine, turn, "updateCopilotStatus", new() { ["responseId"] = response, ["text"] = "I’ll check the private route." });
        ReplyTool(engine, await Copilot(), CodeMode.Name, new() { ["code"] = """
            try { return await api.Communications.chatSend({ audience: "private", to: "ada", text: null }); }
            catch (error) { return error.toolResult; }
            """ });
        var invalid = await Copilot();
        Assert.AreEqual("invalid_arguments", ToolResult(invalid).GetString("code"));
        Send(invalid, blocked, "scene", to: null);
        var rejected = await Copilot();
        Assert.AreEqual("private_audience_required", ToolResult(rejected).GetString("code"));
        // A private route does not depend on a public scene identifier.
        var privateRequest = JsonValues.Serialize(new JsonObject { ["text"] = delivered, ["audience"] = "private", ["to"] = "ada" });
        ReplyTool(engine, rejected, CodeMode.Name, new() { ["code"] =
            "try { return await api.Communications.chatSend(" + privateRequest + "); } catch (error) { return error.toolResult; }" });
        var retry = await Copilot();
        var outcome = ToolResult(retry);
        Assert.AreEqual(privateRoute, outcome.GetBoolean("sent"));
        var ensemble = engine.Workspace.Chat.GetObject("ensemble");
        Assert.DoesNotContain(blocked, JsonValues.Serialize(ensemble));
        if (!privateRoute)
        {
            Assert.AreEqual("private_route_unavailable", outcome.GetString("code"));
            Send(retry, delivered, "scene", to: null);
            Assert.AreEqual("private_audience_required", ToolResult(await Copilot()).GetString("code"));
            Assert.DoesNotContain(delivered, JsonValues.Serialize(ensemble));
            return;
        }

        Assert.AreEqual("ada", outcome.GetString("to"));
        var reopened = new Workspace(root, seedDefaultPreset: false);
        reopened.Select(preset, room);
        var recovered = new EnsembleConversation(reopened);
        var privateChat = outcome.GetString("chat");
        Assert.AreEqual("ada", recovered.PrivateParticipant(privateChat));
        var message = recovered.Chat(privateChat).GetArray("messages").Single(item => item.GetString("content") == delivered);
        CollectionAssert.AreEqual(new[] { "ada" }, message.GetArray("_deliver_to").Select(item => JsonValues.GetText(item)).ToArray());
        Assert.IsFalse(message.GetBoolean("_deliver_env"));
        Assert.DoesNotContain(delivered, JsonValues.Serialize(recovered.Chat(shared)));
        Assert.DoesNotContain(delivered, JsonValues.Serialize(reopened.Chat.GetArray("messages")));

        string Restored(string participant)
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new Provider("fixture", "Fixture", "openai", null, "", "fixture"));
            using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
            recovered.RestoreDeliveries(participant, session);
            recovered.RestoreRoomMail(participant, session);
            return JsonValues.Serialize(new JsonArray(session.PendingSteers().Select(item => JsonValues.Clone(item.Input)).ToArray()));
        }
        StringAssert.Contains(Restored("ada"), delivered);
        Assert.DoesNotContain(delivered, Restored("bryn"));
        Assert.DoesNotContain(delivered, Restored(EnsembleConversation.EnvironmentAgent));
    }
}
