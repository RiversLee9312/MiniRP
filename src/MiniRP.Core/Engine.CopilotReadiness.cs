using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private sealed partial class RoomCopilot
    {
        private JsonObject? Readiness => state["readiness"] as JsonObject;

        private bool CanConfirmReadiness(string id) => ensemble is null ? id == "chat" :
            id != ensemble.PlayerId && ensemble.HasAgent(id) && ensemble.IsEnabled(id);

        private string[] PendingCharacters() => Readiness is { } readiness
            ? readiness.GetArray("pending").Select(member => JsonValues.GetText(member))
                .Where(CanConfirmReadiness).Distinct(StringComparer.Ordinal).ToArray()
            : [];

        private bool WaitingForCharacters => PendingCharacters().Length > 0;
        private string[] StalledCharacters() => Readiness.GetArray("stalled").Select(value => JsonValues.GetText(value))
            .Intersect(PendingCharacters(), StringComparer.Ordinal).ToArray();
        private bool ReadinessStalled => StalledCharacters().Length > 0;

        private static string ReadinessDelivery(string id) => "copilot-ready-" + id;
        private static bool IsReadinessDelivery(string candidate, string delivery) =>
            candidate == delivery || candidate.StartsWith(delivery + "-", StringComparison.Ordinal);

        private void RequestCharacterReadiness(string id)
        {
            string[] characters = ensemble is null ? ["chat"] : ensemble.Agents.Select(agent => agent.GetString("id"))
                .Where(CanConfirmReadiness).Distinct(StringComparer.Ordinal).ToArray();
            if (characters.Length == 0) return;
            state["readiness"] = new JsonObject { ["id"] = id, ["pending"] = new JsonArray(characters.Select(character => (JsonNode?)JsonValue.Create(character)).ToArray()) };
            var input = ReadinessNotice(id);
            if (ensemble is null)
            {
                world.Save();
                engine.QueueRoomAgent("chat", ReadinessDelivery(id), input);
            }
            else
            {
                var mail = EnsembleConversation.RoomMail(ReadinessDelivery(id), input, characters);
                ensemble.SaveRoomMail(mail);
                engine.DeliverRoomMail(mail);
            }
        }

        private static JsonObject ReadinessNotice(string id) => new()
        {
            ["role"] = "system", ["_harness_hidden"] = true,
            ["content"] = $"The player character has yielded. Process the scene and any relevant inbox messages. " +
                "Decide for yourself whether to speak. If you want others to see a reply, post it with chat_send first. " +
                $"When you are ready for the player character to continue, call ready_for_copilot with barrier_id {id}, even if you chose silence."
        };

        private void RestoreReadiness()
        {
            if (ReconcileReadiness()) world.Save();
            if (Readiness is not { } readiness) return;
            var id = readiness.GetString("id");
            foreach (var character in PendingCharacters())
            {
                var receiver = ensemble is null ? engine.sessions["chat"] : engine.LoadedCharacterSession(character, "chat");
                if (receiver is null) continue;
                var delivery = ReadinessDelivery(id);
                if (receiver.PendingSteers().Any(steer => IsReadinessDelivery(steer.Id, delivery))) continue;
                if (receiver.Db.Get("_inbox/" + delivery) is null)
                    receiver.QueueSteer(delivery, ReadinessNotice(id));
                else
                    receiver.QueueSteer(delivery + "-reopen-" + WorkspaceIds.New(), ReadinessNotice(id));
            }
            if (ensemble is null) Volatile.Read(ref engine.roomAgentMail)?.Wake("chat");
            else Volatile.Read(ref engine.roomActivity)?.WakeAll();
        }

        public bool RemindReadiness(Workspace owner, string character, AgentSession receiver)
        {
            lock (world.RoomGate)
            {
                if (closed || !ReferenceEquals(owner, world) || !PendingCharacters().Contains(character, StringComparer.Ordinal)) return false;
                var id = Readiness.GetString("id");
                var delivery = ReadinessDelivery(id);
                var attempt = Readiness.GetInt32("attempt");
                var reminder = delivery + "-reminder-" + attempt;
                if (receiver.PendingSteers().Any(steer => IsReadinessDelivery(steer.Id, delivery))) return false;
                if (receiver.Db.Get("_inbox/" + reminder) is null)
                {
                    receiver.QueueSteer(reminder, ReadinessNotice(id));
                    return true;
                }
                MarkReadinessStalled(owner, character);
                return false;
            }
        }

        public void MarkReadinessStalled(Workspace owner, string character)
        {
            lock (world.RoomGate)
            {
                if (closed || !ReferenceEquals(owner, world) || Readiness is not { } readiness ||
                    !PendingCharacters().Contains(character, StringComparer.Ordinal)) return;
                var stalled = readiness.GetArray("stalled");
                if (stalled.Any(value => JsonValues.GetText(value) == character)) return;
                if (stalled.Parent is null) readiness["stalled"] = stalled;
                stalled.AddNode(character);
                world.Save();
                EmitState();
            }
        }

        public void RetryReadiness()
        {
            lock (world.RoomGate)
            {
                if (closed || Readiness is not { } readiness || !ReadinessStalled) return;
                var id = readiness.GetString("id");
                var recipients = StalledCharacters();
                var attempt = readiness.GetInt32("attempt") + 1;
                readiness["attempt"] = attempt;
                readiness.Remove("stalled");
                var delivery = ReadinessDelivery(id) + "-retry-" + attempt;
                var input = ReadinessNotice(id);
                if (ensemble is null)
                {
                    world.Save();
                    engine.QueueRoomAgent("chat", delivery, input);
                }
                else
                {
                    var mail = EnsembleConversation.RoomMail(delivery, input, recipients);
                    ensemble.SaveRoomMail(mail);
                    engine.DeliverRoomMail(mail);
                }
                EmitState();
            }
        }

        public AgentSkill? ReadinessSkill(Workspace owner, string character)
        {
            lock (world.RoomGate)
            {
                if (closed || !ReferenceEquals(owner, world) || !PendingCharacters().Contains(character, StringComparer.Ordinal)) return null;
                var id = Readiness.GetString("id");
                return new("copilot-readiness", "Confirm that your character is ready for the player character to continue.",
                    new JsonArray(Tools.Define("ready_for_copilot", $"After optional in-story actions, confirm readiness for barrier_id {id}. " +
                        "Call even if your character chose silence.", new() { ["barrier_id"] = Tools.String() }, "barrier_id")),
                    (_, args, token) =>
                    {
                        lock (world.RoomGate)
                        {
                            token.ThrowIfCancellationRequested();
                            if (closed || Readiness is not { } current || current.GetString("id") != id || args.GetString("barrier_id") != id ||
                                !PendingCharacters().Contains(character, StringComparer.Ordinal))
                                throw new InvalidOperationException("The Copilot readiness request has changed.");
                            current["pending"] = new JsonArray(PendingCharacters().Where(member => member != character)
                                .Select(member => (JsonNode?)JsonValue.Create(member)).ToArray());
                            ReconcileReadiness();
                            world.Save();
                            return Task.FromResult<JsonNode?>(new JsonObject { ["ready"] = true });
                        }
                    }, Required: true);
            }
        }

        public void CharacterAvailabilityChanged(Workspace owner)
        {
            lock (world.RoomGate)
            {
                if (closed || !ReferenceEquals(owner, world)) return;
                if (ReconcileReadiness()) world.Save();
            }
        }

        private bool ReconcileReadiness()
        {
            if (Readiness is not { } readiness) return false;
            var recorded = readiness.GetArray("pending");
            var pending = PendingCharacters();
            var pruned = pending.Length != recorded.Count;
            if (pruned)
            {
                var delivery = ReadinessDelivery(readiness.GetString("id"));
                foreach (var removed in recorded.Select(item => JsonValues.GetText(item))
                    .Where(id => !pending.Contains(id, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal))
                {
                    if (ensemble is null || engine.LoadedCharacterSession(removed, "chat") is not { } receiver) continue;
                    // Record the original delivery as consumed so reopening cannot replay a withdrawn request.
                    receiver.DiscardSteer(delivery);
                    foreach (var (id, _) in receiver.PendingSteers().Where(steer => IsReadinessDelivery(steer.Id, delivery)))
                        receiver.DiscardSteer(id);
                }
                readiness["pending"] = new JsonArray(pending.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
            }
            if (pending.Length > 0) return pruned;

            state.Remove("readiness");
            if (PromoteQueuedResponse()) world.Pacing.Changed();
            else if (!AwaitingStatus && !session.PendingSteers().Any())
                session.QueueSteer("copilot-ready-complete-" + readiness.GetString("id"), new()
                {
                    ["role"] = "system", ["_harness_hidden"] = true,
                    ["content"] = "The character handoff is complete. Continue if appropriate. Use your inbox and the scene to determine what happened."
                }, signal: false);
            EmitState();
            Wake();
            return true;
        }

        private bool PromoteQueuedResponse()
        {
            if (AwaitingStatus || world.Chat.GetBoolean(GreetingPending) || QueuedResponseId is not { Length: > 0 } id) return false;
            ActivateResponse(id);
            return true;
        }
    }
}
