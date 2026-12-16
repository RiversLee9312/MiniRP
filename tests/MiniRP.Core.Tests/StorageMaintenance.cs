namespace MiniRP.Core.Tests;

internal static class StorageMaintenance
{
    public static async Task Run(string root, CancellationToken ct)
    {
        var failures = await ConversationStorage.MigrateAsync(root, static (_, _) => { }, ct);
        Assert.AreEqual(0, failures);
        await ConversationStorage.MaintainAsync(root, ct);
    }
}
