using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator
{
    internal AgentSkill Communication(string preset, Action<JsonObject> emit) =>
        SessionCommunication(PresetDatabase(preset), preset, "PresetAgent", emit);

    internal AgentSkill SessionCommunication(string database, string preset, string parentAddress, Action<JsonObject> emit) =>
        AgentSkill.MailSkill("Contact a subagent in this session.",
            "Use the worker ID from the subagent task State or subagentList as the address.",
            (mail, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (!TrySendToSubagent(database, preset, parentAddress, mail.To,
                        EnsembleConversation.RequireText(mail.Text), emit, out var receipt, token))
                    throw new ArgumentException("There is no subagent with that ID in this session.");
                return receipt;
            });

    internal bool TrySendToSubagent(string parentDatabase, string preset, string parentAddress, string recipient,
        string text, Action<JsonObject>? emit, out MailReceipt receipt, CancellationToken token = default)
    {
        receipt = null!;
        token.ThrowIfCancellationRequested();
        if (!IsStoredWorkerId(recipient)) return false;
        var fullParent = Canonical(parentDatabase);
        var presetRoot = IsPresetDatabase(fullParent, preset);
        var store = StoreFor(preset, fullParent, presetRoot);
        var file = Path.Combine(store.Directory, recipient, "worker.json");
        if (!File.Exists(file)) return false;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var state = Read(store, recipient);
            if (IsReadOnlyWorker(state))
                throw new UnauthorizedAccessException("Legacy plugin workers are read-only history.");
            if (!OwnsProfile(store, state)) return false;
            if (state.GetString("status") == "archived")
                throw new InvalidOperationException("Resume this archived agent first.");
            var parent = ParentFromState(store, state);
            return Deliver(parent, store, state, recipient, text, parentAddress, emit, token, out receipt);
        }
    }

    private bool Deliver(ParentInfo parent, WorkerStore store, JsonObject state, string id, string text, string sender,
        Action<JsonObject>? emit, CancellationToken token, out MailReceipt receipt)
    {
        receipt = null!;
        token.ThrowIfCancellationRequested();
        var database = WorkerDatabase(store, id);
        string? startedRun = null;
        JsonObject delivered;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            running.TryGetValue((parent.Database, id), out var current);
            var workerDatabase = database;
            delivered = Engine.DeliverAgentMessage(sender, id, text, (_, delivery, input) =>
            {
                using var db = new MemoryDb(workerDatabase);
                AgentSession.StoreSteer(db, delivery, input);
                if (current is not null) current.Inbox.SignalInput();
                return true;
            });
            if (current is null)
            {
                var storeForParent = StoreFor(parent.Preset, parent.Database, parent.PresetRoot);
                Start(parent, storeForParent, id, state, "Process the message in your inbox.", null, emit ?? (_ => { }),
                    token, database);
                startedRun = state.GetString("_run");
            }
        }
        receipt = new MailReceipt(delivered.GetBoolean("accepted"), delivered.GetString("id"), delivered.GetString("to"), startedRun);
        return true;
    }

    private IEnumerable<AgentSkill> WorkerSkills(Worker worker, Action<JsonObject> childTrace)
    {
        yield return AgentSkill.MailSkill("Send messages to your delegating agent or your subagents.",
            $"Your delegating agent's address is {worker.Parent.Address}. Use worker IDs for your own subagents.",
            (mail, token) =>
            {
                token.ThrowIfCancellationRequested();
                var text = EnsembleConversation.RequireText(mail.Text);
                if (mail.To == worker.Parent.Address)
                {
                    var receipt = Engine.DeliverAgentMessage(worker.Id, worker.Parent.Address, text, (_, delivery, input) =>
                    {
                        lock (gate)
                        {
                            using var db = new MemoryDb(worker.Parent.Database);
                            input["_subagent_run"] = worker.Run;
                            AgentSession.StoreSteer(db, delivery, input);
                            SignalRunningLocked(worker.Parent.Database);
                        }
                        notificationQueued(worker.Parent.Preset);
                        return true;
                    });
                    return new MailReceipt(receipt.GetBoolean("accepted"), receipt.GetString("id"),
                        receipt.GetString("to"));
                }
                if (TrySendToSubagent(worker.Database, worker.Parent.Preset, worker.Id, mail.To, text,
                        childTrace, out var sent, token))
                    return sent;
                throw new UnauthorizedAccessException("Choose your delegating agent or one of your subagents.");
            }, $"Your delegating agent's address is {worker.Parent.Address}.");
    }
}
