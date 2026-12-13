import assert from "node:assert/strict";

export function catalog(request) {
  const description = request.tools?.find(tool => tool.function.name === "exec")?.function.description ?? "";
  return JSON.parse(description.split("\nActive functions by skill: ")[1] ?? "{}");
}

export function codeCall(active, name, args, id) {
  const owners = Object.keys(active).filter(skill => active[skill].includes(name));
  assert.equal(owners.length, 1, `Expected exactly one active Skill offering ${name}.`);
  const code = `return await skills[${JSON.stringify(owners[0])}][${JSON.stringify(name)}](${JSON.stringify(args)});`;
  return { tool_calls: [{ index: 0, id, type: "function",
    function: { name: "exec", arguments: JSON.stringify({ code }) } }] };
}
