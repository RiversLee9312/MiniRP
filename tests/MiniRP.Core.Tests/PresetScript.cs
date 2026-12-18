using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

internal static class PresetScript
{
    internal static JsonObject Edit(string change, JsonObject? input = null, string store = "preset",
        string result = "{staged: true}") => new() { ["code"] = $$$"""
        const fs = api.ContainerFS;
        const container = await api.Storage.getContainer("preset");
        const store = "{{{store}}}";
        const path = store === "template" ? "templates/chat.library" : store + ".library";
        const file = await fs.getFile(container, path);
        const url = await fs.open(file, store === "catalog" ? ["read"] : ["read","write"]);
        try {
            const read = async () => {
                await using snapshot = await api.Library.read(url);
                return await snapshot.get(store, "root");
            };
            await using db = await (store === "catalog" ? api.Library.read(url) : api.Library.transform(url));
            const doc = await db.get(store, "root");
            const input = {{{JsonValues.Serialize(input ?? new())}}};
            {{{change}}}
            if (store !== "catalog") await db.put(store, doc, "root");
            await db.finish();
            return {{{result}}};
        } finally { await fs.close(url); }
        """ };
}
