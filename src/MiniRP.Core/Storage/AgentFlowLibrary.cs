using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record FlowNotificationRecord(string Id, JsonObject Source, string Mode, string? Revision,
    string? Status, JsonNode? Value);

// A host-managed, read-only projection of delivered Flow notifications. The
// authoritative subscription cursor and the original source value stay in
// their owning logs; this Library only exposes authorized immutable copies for
// the notification IDs this session received.
internal static class AgentFlowLibrary
{
    internal const string Url = "minirp://assets/minirp.session/flows";
    internal const string NotificationsStore = "notifications";
    internal const string ValuesStore = "values";
    private const string ReaderRole = "reader";

    private static readonly LibraryPolicy ValuePolicy = CreatePolicy();

    internal static bool IsKind(string kind) => kind is "flows" or "flow" or "notifications" or "inbox";

    internal static AgentLibraryBridge.Resource Resource(
        Func<(FlowNotificationRecord[] Records, Action Validate)> build)
    {
        Action? validate = null;
        return new([], Authorize: write =>
        {
            if (write) throw new UnauthorizedAccessException("Flow notification values are read-only.");
            validate?.Invoke();
        }, Connect: () =>
        {
            var (records, check) = build();
            validate = check;
            return Build(records);
        }, Policy: ValuePolicy, Role: ReaderRole);
    }

    internal static AgentLibraryBridge.Resource Empty() => Resource(() => ([], () => { }));

    private static LibraryDb Build(IReadOnlyList<FlowNotificationRecord> records)
    {
        var library = new LibraryDb(":memory:", true);
        try
        {
            library.LimitProjectionSize();
            library.Begin([], "versionchange", 1);
            library.CreateStore(NotificationsStore, new());
            library.CreateStore(ValuesStore, new());
            foreach (var record in records)
            {
                var notification = new JsonObject
                {
                    ["id"] = record.Id,
                    ["source"] = record.Source.DeepClone(),
                    ["mode"] = record.Mode,
                    ["value"] = record.Value?.DeepClone()
                };
                if (record.Revision is not null) notification["revision"] = record.Revision;
                if (record.Status is not null) notification["status"] = record.Status;
                library.Put(NotificationsStore, record.Id, notification);
                library.Put(ValuesStore, record.Id, record.Value?.DeepClone());
            }
            library.Commit();
            library.SealReadOnly();
            return library;
        }
        catch
        {
            library.Dispose();
            throw;
        }
    }

    private static LibraryPolicy CreatePolicy()
    {
        var access = new LibraryAccessRule(["*"], []);
        var any = new JsonObject { ["description"] = "An authorized original Flow value." };
        var notification = new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("id", "value"),
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 512 },
                ["source"] = new JsonObject { ["type"] = "object" },
                ["mode"] = new JsonObject { ["type"] = "string" },
                ["revision"] = new JsonObject { ["type"] = "string" },
                ["status"] = new JsonObject { ["type"] = "string" },
                ["value"] = any.DeepClone()
            }
        };
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>(StringComparer.Ordinal)
        {
            [NotificationsStore] = new(notification, access),
            [ValuesStore] = new(any, access)
        });
    }
}
