using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

internal static class PresetScript
{
    internal static JsonObject Edit(string change, JsonObject? input = null, string store = "preset",
        string result = "{staged: true}") => new() { ["code"] = $$$"""
        const fs = api.ContainerFS;
        const container = await api.Storage.getContainerAssetURL("preset", {});
        const store = "{{{store}}}";
        const path = store === "template" ? "templates/chat.library" : store + ".library";
        const file = await fs.getFile(container, path);
        const url = await fs.open(file, store === "catalog" ? ["read"] : ["read","write"]);
        try {
            const read = async () => {
                await using snapshot = await api.Library.read(url);
                return (await Selector.where(Selector.key().eq("root")).select(snapshot.tables[store]).result())[0];
            };
            await using db = await (store === "catalog" ? api.Library.read(url) : api.Library.modify(url));
            const [doc] = await Selector.where(Selector.key().eq("root")).select(db.tables[store]).result();
            const input = {{{JsonValues.Serialize(input ?? new())}}};
            {{{change}}}
            if (store !== "catalog") await Transform.set(Selector.value(), doc).apply(Selector.where(Selector.key().eq("root")).select(db.tables[store]));
            await db.finish();
            return {{{result}}};
        } finally { await fs.close(url); }
        """ };
}
