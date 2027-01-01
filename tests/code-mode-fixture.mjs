import assert from "node:assert/strict";

export function catalog(request) {
  const description = request.tools?.find(tool => tool.function.name === "exec")?.function.description ?? "";
  return JSON.parse(description.split("\nActive functions by skill: ")[1] ?? "{}");
}

export function codeCall(active, name, args, id) {
  const owners = Object.keys(active).filter(skill => active[skill].includes(name));
  assert.equal(owners.length, 1, `Expected exactly one active Skill offering ${name}.`);
  const code = `return await (await api.Skills.open(${JSON.stringify(owners[0])}))[${JSON.stringify(name)}](${JSON.stringify(args)});`;
  return execCall(code, id);
}

export function libraryScript(store, operation, write = true) {
  const scope = store === "chats" ? { view: write ? "manage" : "directory" } : {};
  return `
    const url = await api.Storage.getLibraryAssetURL("${store}", ${JSON.stringify(scope)});
    await using db = await api.Library.${write ? "modify" : "read"}(url);
    const root = Selector.where(Selector.key().eq("root")).select(db.tables["${store}"]);
    const [doc] = await root.result();
    ${operation}
    ${write ? `await Transform.set(Selector.value(), doc).apply(root); await db.finish();` : ""}
    return ${write ? "{updated:true}" : "doc.chats"};
  `;
}

export function execCall(code, id) {
  return { tool_calls: [{ index: 0, id, type: "function",
    function: { name: "exec", arguments: JSON.stringify({ code }) } }] };
}
