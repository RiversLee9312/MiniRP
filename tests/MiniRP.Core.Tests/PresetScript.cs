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
        const db = await api.Library.openDB(url);
        const read = async () => { const tx = db.transaction(store); const value = await tx.store.get("root"); await tx.done; return value; };
        let failed = false;
        try {
            const doc = await read();
            const input = {{{JsonValues.Serialize(input ?? new())}}};
            {{{change}}}
            if (store !== "catalog") {
                const tx = db.transaction(store,"readwrite"); await tx.store.put(doc,"root"); await tx.done;
            }
            return {{{result}}};
        } catch (error) { failed = true; throw error; }
        finally { try { await db.close(); } catch (error) { if (!failed) throw error; } await fs.close(url); }
        """ };
}
