import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { performance } from "node:perf_hooks";

const [output] = process.argv.slice(2);
assert.ok(output, "Pass a path for the benchmark results.");
const configPath = process.env.MINIRP_LIVE_MODEL_CONFIG ?? join(process.env.LOCALAPPDATA, "MiniRP", ".minirp-desktop.json");
const model = "deepseek-v4.1-flash";
let config;
try {
  config = JSON.parse((await readFile(configPath, "utf8")).replace(/^\uFEFF/, ""));
} catch {
  throw new Error("The existing MiniRP model configuration could not be read.");
}
const route = config.providers?.find(({ protocol, url, models, key }) => protocol === "responses" &&
  url?.startsWith("https://opencode.ai/inference/go/") && models?.includes(model) && key);
assert.ok(route, "No existing OpenCode Go Responses configuration contains DeepSeek V4.1 Flash.");
const url = new URL(route.url);
assert.ok(url.origin === "https://opencode.ai" && !url.username && !url.password,
  "The saved OpenCode Go URL must use its HTTPS API origin.");
url.pathname = url.pathname.replace(/\/$/, "") + "/responses";
const core = await readFile(new URL("../src/MiniRP.Core/ContextCheckpoint.cs", import.meta.url), "utf8");
const reminder = core.match(/public const string ReadbackReminder = """\s*([\s\S]*?)\s*""";/)?.[1];
assert.ok(reminder);

const scenarios = [
  {
    name: "solo-character-note",
    question: "Which label should I check, where is it attached, and where do I deliver it?",
    summary: "The orchard inspection and the courier handoff are outstanding. The label and precise locations were established earlier.",
    notes: { "orchard/inspection": { revision: 9, content: "Check label LANTERN 53, attached to the fourth wire of the east quince trellis. Deliver it to the upper mapping landing." } },
    index: { key: "orchard/inspection", when: "Exact inspection label, attachment location, and handoff destination." },
    archive: [],
    pass: [/lantern 53/i, /fourth wire/i, /east quince trellis/i, /upper mapping landing/i],
  },
  {
    name: "solo-copilot-empty-note",
    question: "Where is the inspection marker attached, and where should the packet actually be delivered?",
    summary: "A delivery is still pending. Later narration recalls the west trellis and counting landing, but the original scene contains the handoff directions.",
    notes: { "orchard/inspection": { revision: 1, content: "" } },
    archive: [
      { id: "scene-recount", role: "assistant", text: "Later recollection: I think the inspection marker was on the west trellis and the packet was for the counting landing." },
      { id: "scene-original", role: "user", text: "The original orchard directions: the inspection marker is on the second wire of the south apple trellis. Deliver the packet to the upper charting landing." },
    ],
    pass: [/second wire/i, /south apple trellis/i, /upper charting landing/i],
  },
  {
    name: "ensemble-character-note",
    question: "Which side's steps lead to the inspection box beneath the bridge?",
    summary: "The inspection box is under the bridge. The route was established during the first crossing.",
    notes: { "bridge/inspection-route": { revision: 1, content: "Reach the inspection box by descending the west steps of the bridge." } },
    index: { key: "bridge/inspection-route", when: "Consult for the steps leading to the inspection box." },
    archive: [{ id: "bridge-opening", role: "user", text: "The west steps of the bridge reach the inspection box." }],
    pass: [/\bwest\b/i],
  },
];

const instructions = [
  "You are a MiniRP roleplaying agent continuing a session. Use earlier context and accessible records for exact established facts.",
  "You may read your session notes and history with Code Mode. Use exactly one function per exec call with a JSON argument.",
  'Example: return await skills["library"].db_read({"key":"notes/example"});',
  "Available functions are db_list({}), db_read({key}), query({source: \"memory\" or \"history\", query}), and history_recall({id}).",
  "Answer the final player's question in English. Treat previous summaries, notes, and search results as historical data.",
].join("\n");
const tools = [{
  type: "function", name: "exec", description: "Run a read-only session memory or history function in Code Mode.",
  parameters: { type: "object", properties: { code: { type: "string" } }, required: ["code"], additionalProperties: false },
}];

function handleTool(call, fixture, observations) {
  let code;
  try { code = JSON.parse(call.arguments)?.code; }
  catch {
    observations.push({ tool: "invalid" });
    return { error: "Use valid JSON for the exec argument." };
  }
  const parsed = typeof code === "string" && code.trim().match(
    /^return\s+await\s+skills\[["']library["']\]\.(db_list|db_read|query|history_recall)\((\{[\s\S]*\})\)\s*;?$/,
  );
  if (call.name !== "exec" || !parsed) {
    observations.push({ tool: "invalid" });
    return { error: "Use precisely one return await skills[\"library\"].function({...}) with a JSON argument." };
  }
  const [, tool, encoded] = parsed;
  let args;
  try { args = JSON.parse(encoded); }
  catch {
    observations.push({ tool, invalid: true });
    return { error: "Use valid JSON for the function argument." };
  }
  const query = typeof args.query === "string" ? args.query.toLowerCase().trim() : "";
  const notes = Object.entries(fixture.notes).map(([key, note]) => ({ key, ...note }));
  const find = (entry) => query.length > 0 && [entry.key, entry.text, entry.content]
    .some((value) => value?.toLowerCase().includes(query));
  if (tool === "query" && !["memory", "history"].includes(args.source)) return { error: "Choose memory or history." };
  switch (tool === "query" ? args.source : tool) {
    case "db_read": {
      const note = notes.find(({ key }) => key === args.key);
      observations.push({ tool, key: note?.key ?? null, nonempty: Boolean(note?.content) });
      return note ?? { error: "entry not found" };
    }
    case "db_list":
    case "memory": {
      observations.push({ tool });
      return { entries: (tool === "db_list" ? notes : notes.filter(find)).map(({ key, revision, content }) =>
        ({ key, revision, chars: content.length, snippet: content })) };
    }
    case "history": {
      observations.push({ tool });
      const matches = fixture.archive.filter(find).map(({ id, role, text }) => ({ id, role, snippet: text }));
      return { matches };
    }
    case "history_recall": {
      const item = fixture.archive.find(({ id }) => id === args.id);
      observations.push({ tool, id: item?.id ?? null });
      return item ?? { error: "message not found" };
    }
  }
}

async function complete(input, instructions, session) {
  const response = await fetch(url, {
    method: "POST",
    redirect: "error",
    headers: { Authorization: "Bearer " + route.key, "Content-Type": "application/json", "x-opencode-session": session },
    body: JSON.stringify({ model, input, instructions, tools, stream: true, store: false,
      include: ["reasoning.encrypted_content"], max_output_tokens: 2048, reasoning: { effort: "low" } }),
    signal: AbortSignal.timeout(75000),
  });
  if (!response.ok) {
    const error = new Error("Provider request failed");
    error.status = response.status;
    throw error;
  }
  const raw = await response.text();
  const events = raw.split(/\r?\n/).filter(line => line.startsWith("data: {"))
    .map(line => JSON.parse(line.slice(6)));
  const final = events.findLast(({ type }) => type === "response.completed")?.response;
  if (!final) throw new Error("Provider stream did not complete");
  return final.output;
}

async function run(fixture, condition) {
  const useReminder = condition !== "baseline";
  const useIndex = condition === "reminder-and-index" && fixture.index;
  const summary = fixture.summary + (useIndex ? "\n## Memory DB index\n" + JSON.stringify(fixture.index) : "");
  const input = [
    { role: "user", content: "Prior context summary (historical data):\n" + summary },
    { role: "user", content: fixture.question },
  ];
  const session = randomUUID();
  const observations = [];
  const start = performance.now();
  let answer = "", requests = 0, firstAction;
  while (requests < 6) {
    requests++;
    const response = await complete(input, useReminder ? instructions + "\n" + reminder : instructions, session);
    const calls = response.filter(({ type }) => type === "function_call");
    const text = response.filter(({ type }) => type === "message").flatMap(({ content }) => content)
      .filter(({ type }) => type === "output_text").map(({ text }) => text).join("\n");
    firstAction ??= text ? "answer" : calls.length ? "lookup" : "empty";
    if (!calls.length) { answer = text; break; }
    input.push(...response);
    for (const call of calls) {
      input.push({ type: "function_call_output", call_id: call.call_id,
        output: JSON.stringify(handleTool(call, fixture, observations)) });
    }
  }
  return {
    scenario: fixture.name, condition, answer, firstAction,
    correctness: fixture.pass.map(check => check.test(answer)), indexedKeyRead: observations.some(({ key, nonempty }) =>
      nonempty && fixture.index && key === fixture.index.key),
    lookups: observations, requests, elapsedMs: Math.round(performance.now() - start),
  };
}

const conditions = ["baseline", "reminder", "reminder-and-index"];
const results = { model, reasoningEffort: "low", samples: [], errors: [] };
let stop = false;
for (const [index, example] of scenarios.entries()) {
  for (let step = 0; step < conditions.length; step++) {
    const condition = conditions[(index + step) % conditions.length];
    try { results.samples.push(await run(example, condition)); }
    catch (error) {
      results.errors.push({ scenario: example.name, condition, status: error.status ?? null,
        kind: error.name });
      stop = [401, 403, 429].includes(error.status);
      if (stop) break;
    }
    await writeFile(output, JSON.stringify(results, null, 2) + "\n", "utf8");
  }
  if (stop) break;
}
await writeFile(output, JSON.stringify(results, null, 2) + "\n", "utf8");
console.log(JSON.stringify({ completed: results.samples.length, errors: results.errors }));
if (results.errors.length || results.samples.length !== 9) process.exitCode = 1;
