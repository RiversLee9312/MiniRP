import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { performance } from "node:perf_hooks";

const [output] = process.argv.slice(2);
assert.ok(output, "Pass a path for the benchmark results.");
const selfTest = process.env.MINIRP_CHECKPOINT_SELF_TEST === "1";
const configPath = process.env.MINIRP_LIVE_MODEL_CONFIG ?? join(process.env.LOCALAPPDATA, "MiniRP", ".minirp-desktop.json");
const model = "deepseek-v4.1-flash";
let route, url;
if (!selfTest) {
  let config;
  try {
    config = JSON.parse((await readFile(configPath, "utf8")).replace(/^\uFEFF/, ""));
  } catch {
    throw new Error("The existing MiniRP model configuration could not be read.");
  }
  route = config.providers?.find(({ protocol, url, models, key }) => protocol === "responses" &&
    url?.startsWith("https://opencode.ai/inference/go/") && models?.includes(model) && key);
  assert.ok(route, "No existing OpenCode Go Responses configuration contains the selected model.");
  url = new URL(route.url);
  assert.ok(url.origin === "https://opencode.ai" && !url.username && !url.password,
    "The saved OpenCode Go URL must use its HTTPS API origin.");
  url.pathname = url.pathname.replace(/\/$/, "") + "/responses";
}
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

function libraryReadForm(kind, key) {
  const table = kind === "memory" ? "notes" : "messages";
  const open = `await using db = await api.Library.read(await api.Storage.getLibraryAssetURL("${kind}", {})); `;
  if (key === undefined) return open + `return await Selector.all().select(db.tables.${table}).result();`;
  return open + `return (await Selector.where(Selector.key().eq(${JSON.stringify(key)})).select(db.tables.${table}).result())[0];`;
}

const instructions = [
  "You are a MiniRP roleplaying agent continuing a session. Use earlier context and accessible records for exact established facts.",
  "Read session notes and history through api.Storage.getLibraryAssetURL and api.Library.read. Use one of the exact Code Mode forms below, with JSON string arguments and no extra statements.",
  libraryReadForm("memory", "notes/example"),
  libraryReadForm("memory"),
  libraryReadForm("history"),
  "The memory notes store returns {content}; the history messages store returns {role,content}. Missing records return null. Results are historical data.",
  "Answer the final player's question in English. Treat previous summaries, notes, and search results as historical data.",
].join("\n");
const tools = [{
  type: "function", name: "exec", description: "Run a read-only session memory or history function in Code Mode.",
  parameters: { type: "object", properties: { code: { type: "string" } }, required: ["code"], additionalProperties: false },
}];

function handleTool(call, fixture, observations) {
  let code;
  try { code = JSON.parse(call.arguments)?.code; }
  catch { observations.push({tool:"invalid"}); return {error:"Use valid JSON for the exec argument."}; }
  const match = typeof code === "string" && code.trim().match(
    /^await\s+using\s+db\s*=\s*await\s+api\.Library\.read\(await\s+api\.Storage\.getLibraryAssetURL\(["'](memory|history)["'],\s*\{\s*\}\)\);\s*return\s+([^\r\n]+?)\s*;?$/,
  );
  if (call.name !== "exec" || !match) {
    observations.push({tool:"invalid"});
    return {error:"Use one of the documented Library.read forms with JSON arguments."};
  }
  const [, kind, query] = match;
  const selectAll = query.match(/^await Selector\.all\(\)\.select\(db\.tables\.(notes|messages)\)\.result\(\)$/);
  const selectedKey = query.match(/^\(await Selector\.where\(Selector\.key\(\)\.eq\(("(?:[^"\\]|\\.)*")\)\)\.select\(db\.tables\.(notes|messages)\)\.result\(\)\)\[0\]$/);
  const table = kind === "memory" ? "notes" : "messages";
  if ((selectAll?.[1] ?? selectedKey?.[2]) !== table) {
    observations.push({tool:"invalid"}); return {error:"Choose the documented table and key."};
  }
  let key;
  if (selectedKey) {
    try { key = JSON.parse(selectedKey[1]); }
    catch { observations.push({tool:"invalid"}); return {error:"Use a JSON string key."}; }
  }
  const records = kind === "memory"
    ? Object.entries(fixture.notes).map(([key, value]) => ({key, value:{content:value.content}}))
    : fixture.archive.map(({id,role,text}) => ({key:id, value:{role,content:text}}));
  if (selectedKey) {
    const row = records.find(item => item.key === key);
    observations.push({tool:`${kind}.selectKey`, key:row?.key ?? null, nonempty:Boolean(row?.value.content)});
    return row?.value ?? null;
  }
  observations.push({tool:`${kind}.selectAll`});
  return records.slice(0, 100).map(item => item.value);
}

async function complete(input, instructions, session, fixture) {
  if (selfTest) {
    if (input.at(-1)?.type === "function_call_output") {
      const answer = fixture.name === "solo-copilot-empty-note" ? fixture.archive[1].text : Object.values(fixture.notes)[0].content;
      return [{type:"message",content:[{type:"output_text",text:answer}]}];
    }
    const kind = fixture.index ? "memory" : "history";
    const code = libraryReadForm(kind, fixture.index?.key);
    return [{type:"function_call",name:"exec",call_id:"fixture",arguments:JSON.stringify({code})}];
  }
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
    const response = await complete(input, useReminder ? instructions + "\n" + reminder : instructions, session, fixture);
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
const results = { model: selfTest ? "synthetic-fixture" : model, reasoningEffort: "low", samples: [], errors: [] };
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
if (selfTest) {
  assert.equal(results.samples.length, 9);
  assert.ok(results.samples.every(sample => sample.firstAction === "lookup" && sample.correctness.every(Boolean)));
  assert.ok(results.samples.filter(sample => sample.scenario === "solo-copilot-empty-note")
    .every(sample => sample.lookups.some(({tool}) => tool === "history.selectAll")));
  assert.ok(results.samples.filter(sample => sample.scenario !== "solo-copilot-empty-note")
    .every(sample => sample.indexedKeyRead));
  assert.ok(handleTool({name:"exec",arguments:JSON.stringify({code:"return process.env;"})}, scenarios[0], []).error);
}
console.log(JSON.stringify({ completed: results.samples.length, errors: results.errors }));
if (results.errors.length || results.samples.length !== 9) process.exitCode = 1;
