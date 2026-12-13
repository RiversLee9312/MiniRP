using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

internal static class PresetScript
{
    internal static JsonObject Edit(string change, JsonObject? input = null, string store = "preset",
        string result = "{staged: true}") => new() { ["code"] = $$$"""
        const fs = skills.containerFS;
        const container = await skills["preset-editing"].getContainer({});
        const store = "{{{store}}}";
        const path = store === "template" ? "templates/chat.library" : store + ".library";
        const file = await fs.getFile({container, path});
        const url = await fs.open({file});
        const read = async () => (await skills.library.transaction({url,store,operations:[{op:"get",key:"root"}]})).results[0];
        try {
            const doc = await read();
            const input = {{{JsonValues.Serialize(input ?? new())}}};
            {{{change}}}
            if (store !== "catalog") {
                await skills.library.transaction({url,store,mode:"readwrite", operations:[{op:"put",key:"root",value:doc}]});
            }
            return {{{result}}};
        } finally { await fs.close({url}); }
        """ };
}
