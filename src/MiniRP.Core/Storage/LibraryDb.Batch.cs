using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    internal IEnumerable<JsonObject> AllRows(string table, CancellationToken ct = default)
    {
        var options = new JsonObject { ["limit"] = 256 };
        while (true)
        {
            var rows = Scan(table, options, ct: ct);
            foreach (var row in rows) yield return row!.AsObject();
            if (rows.Count < 256) yield break;
            options["afterKey"] = rows[^1]!["key"]!.DeepClone();
            options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
        }
    }
}
