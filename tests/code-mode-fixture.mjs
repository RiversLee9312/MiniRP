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
  return `
    const url = await api.Storage.getLibrary("${store}");
    const db = await api.Library.openDB(url);
    try {
      const tx = db.transaction("${store}", "${write ? "readwrite" : "readonly"}");
      const doc = await tx.store.get("root");
      ${operation}
      ${write ? "await tx.store.put(doc,'root');" : ""}
      await tx.done;
      return ${write ? "{updated:true}" : "doc.chats"};
    } finally { await db.close(); }
  `;
}

export function execCall(code, id) {
  return { tool_calls: [{ index: 0, id, type: "function",
    function: { name: "exec", arguments: JSON.stringify({ code }) } }] };
}
