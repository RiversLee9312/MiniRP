import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { createHash, randomUUID } from "node:crypto";
import { once } from "node:events";
import { copyFile, mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { dirname, join, resolve } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { connectDesktopWeb, desktopEvents } from "./desktop-web-client.mjs";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

// Both executables use the same desktop transport. PresetAgent delegates the exact
// same task through a local fixture. Only the measured PluginAgent calls the real model.
const [beforeExe, afterExe, roundsArg = "3", outputArg = "artifacts/plugin-agent-ab-results.json"] = process.argv.slice(2);
const rounds = Number(roundsArg);
assert.ok(beforeExe && afterExe && Number.isInteger(rounds) && rounds >= 1 && rounds <= 10,
  "Usage: node tests/plugin-agent-live-benchmark.mjs BEFORE_EXE AFTER_EXE [ROUNDS] [RESULT_JSON]");
const providerEnv = await loadProviderEnvironment();
const execution = "_context/execution/";
const ownedAssets = "_context/owned-asset/";
const toolAssets = "_context/tool-output/";
const draftPrefix = "_context/plugin-project-assets/";
const presetDirectory = (root, preset) => join(root, "preset_sessions", preset);
const digest = value => createHash("sha256").update(value).digest("hex");
const workerName = "Benchmark developer";
const numberOfWorkers = Number(process.env.MINIRP_PLUGIN_BENCH_CONCURRENCY ?? "2");
assert.ok(Number.isInteger(numberOfWorkers) && numberOfWorkers >= 1 && numberOfWorkers <= 6);

const rules = Array.from({ length: 14 }, (_, index) => {
  const code = "R" + String(index + 1).padStart(2, "0");
  const band = ["green", "amber", "blue"][index % 3];
  const weight = index * 7 % 19 + 2;
  return [code, { band, weight }];
});
const tasks = [
  {
    id: "labels",
    handler: "summarize",
    files: ["index.mjs", "lib/normalize.mjs", "lib/count.mjs"],
    instruction: "Build a delivery-label summarizer. Implement an Action named summarize. Read event.arguments.labels, an array of strings. Trim, uppercase, and discard empty labels. Return {counts, total}, where counts maps each normalized label to its frequency and total is the number that remain. Use index.mjs as manifest entry and split normalization and counting into lib/normalize.mjs and lib/count.mjs, with real imports. In a draft smoke test, [' a ', 'A', ''] should return {counts:{A:2}, total:2}.",
    tests: [
      [{ labels: ["  qr-7  ", "QR-7", "east", "\t", " East "] }, { counts: { "QR-7": 2, EAST: 2 }, total: 4 }],
      [{ labels: ["  ", "", "\t"] }, { counts: {}, total: 0 }],
      [{ labels: ["x9", "y8", "X9", " cafe ", "CAFE", "y8"] }, { counts: { X9: 2, Y8: 2, CAFE: 2 }, total: 6 }],
    ],
  },
  {
    id: "routing",
    handler: "classify",
    files: ["index.mjs", "lib/weights.mjs", "lib/classify.mjs"],
    reference: [
      ...rules.map(([code, { band, weight }]) => `WEIGHT ${code} ${band} ${weight}`),
      ...Array.from({ length: 75 }, (_, index) => `Archive note ${index + 1}: This station observation is historical and is not a routing rule.`),
    ].join("\n"),
    instruction: "Build a routing lookup Action named classify. The preset knowledge Asset at {reference} contains fourteen lines formatted WEIGHT code band weight, followed by unrelated notes. Start with assets grep for ^WEIGHT without an explicit limit, and use its continuation if needed. Include all fourteen weights in lib/weights.mjs. Implement lookup in lib/classify.mjs and use index.mjs as the entry, importing both modules as needed. Input event.arguments.code is a string; trim and uppercase it. Return {code, band, weight} for known codes and {code, band:'unknown', weight:0} otherwise. Use a known code from the Asset for your draft smoke test.",
    tests: [" r03 ", "R10", "r14", " Z99 "].map(code => {
      const key = code.trim().toUpperCase();
      return [{ code }, { code: key, ...(new Map(rules).get(key) ?? { band: "unknown", weight: 0 }) }];
    }),
  },
];

const selectedTasks = tasks.filter(task => !process.env.MINIRP_PLUGIN_BENCH_TASK ||
  task.id === process.env.MINIRP_PLUGIN_BENCH_TASK);
assert.ok(selectedTasks.length);
const variants = { before: resolve(beforeExe), after: resolve(afterExe) };
const binaryFingerprints = Object.fromEntries(await Promise.all(Object.entries(variants).map(async ([variant, program]) => {
  const [host, core] = await Promise.all([readFile(program), readFile(join(dirname(program), "libminirpcore.dll"))]);
  return [variant, { host: digest(host), core: digest(core) }];
})));
const output = resolve(outputArg);
await mkdir(dirname(output), { recursive: true });
const pairs = Array.from({ length: rounds }, (_, index) => selectedTasks.map((task, taskIndex) =>
  ({ round: index + 1, task, flip: (index + taskIndex) % 2 === 1 }))).flat();
const scratch = await createSmokeWorkspace("minirp-plugin-bench-");
const samples = [];
let next = 0;
await Promise.all(Array.from({ length: Math.min(numberOfWorkers, pairs.length) }, async () => {
  while (next < pairs.length) {
    const pair = pairs[next++];
    for (const variant of pair.flip ? ["after", "before"] : ["before", "after"]) {
      const sample = await trial(pair.task, pair.round, variant, variants[variant]);
      samples.push(sample);
      console.log(JSON.stringify(sample));
    }
  }
}));
samples.sort((a, b) => a.task.localeCompare(b.task) || a.round - b.round || a.variant.localeCompare(b.variant));
const report = { model: providerEnv.DEEPSEEK_MODEL ?? "deepseek-flash", rounds,
  concurrentPairs: Math.min(numberOfWorkers, pairs.length), binaryFingerprints, samples, averages: summarize(samples) };
await writeFile(output, JSON.stringify(report, null, 2) + "\n");
console.log(JSON.stringify(report.averages));
if (samples.some(sample => !sample.verified)) process.exitCode = 1;

async function trial(task, round, variant, program) {
  const sample = { task: task.id, round, variant, verified: false };
  const preset = randomUUID();
  const library = randomUUID();
  const instruction = task.instruction.replace("{reference}", `minirp://assets/minirp.knowledge/${preset}.${library}`) +
    " Preserve the draft manifest's assigned identity. Use the packaged plugin development tools, run plugin_debug on the Action, " +
    "and give a short report. This is a local draft exercise; do not publish, use external tools or ask for approval.";
  const roots = await mkdtemp(join(scratch, "trial-"));
  let phase = "live_run";
  try {
    const measured = join(roots, "measured");
    const delegated = makeDelegate(instruction);
    const result = await runHost(program, measured, preset, { delegate: delegated, task, library });
    sample.elapsedMs = result.elapsedMs;
    sample.workerStatus = result.event.status;
    const worker = result.event.plugin_agent;
    assert.match(worker, /^[0-9a-f]{12}$/, "invalid_worker");
    const workerDir = join(presetDirectory(measured, preset), "plugin_agents", worker);
    const recorded = readWorker(workerDir, result.event.plugin_run);
    Object.assign(sample, recorded.summary);
    if (recorded.summary.combinedAddAvailable !== (variant === "after")) throw new Error("wrong_variant");
    if (result.event.status !== "finished") throw new Error("live_agent_did_not_finish");
    if (!recorded.calls.some(call => call.name === "plugin_debug" && isSuccessfulDebug(call)))
      throw new Error("agent_did_not_complete_a_debug_check");

    const verification = join(roots, "verification");
    phase = "copy_draft";
    await copyDraft(measured, verification, preset, worker, task);
    const validator = makeValidator(task, `minirp://actions/local.minirp.p${worker}/hooks/${task.handler}`);
    phase = "validate_draft";
    const checked = await runHost(program, verification, preset, { delegate: makeDelegate("", worker), validator, worker, task, library });
    const checks = readWorker(join(presetDirectory(verification, preset), "plugin_agents", worker), checked.event.plugin_run);
    const results = checks.calls.filter(call => call.name === "plugin_debug");
    sample.functionalChecks = results.filter((call, index) =>
      isSuccessfulDebug(call) && canonical(JSON.parse(call.result).result) === canonical(task.tests[index]?.[1])).length;
    sample.expectedChecks = task.tests.length;
    sample.historyIntact = Boolean(recorded.historyHash && recorded.historyHash === readWorker(workerDir, result.event.plugin_run).historyHash);
    assert.equal(checked.event.status, "finished", "validator_did_not_finish");
    assert.equal(sample.functionalChecks, sample.expectedChecks, "functional_checks_failed");
    assert.ok(sample.historyIntact, "measured_history_changed");
    sample.verified = true;
  } catch (error) {
    sample.failure = /^[a-z][a-z_]{3,70}$/.test(error.message) ? error.message : error.code ?? error.name;
    sample.failurePhase = phase;
  } finally {
    await rm(roots, { recursive: true, force: true, maxRetries: 5 });
  }
  return sample;
}

function makeDelegate(instruction, worker) {
  let delegated = false;
  return tools => {
    if (delegated) return "The delegated task was delivered.";
    if (worker && tools.has("send_message")) {
      delegated = true;
      return ["send_message", { to: worker, text: "Run the independent verification of the existing draft." }];
    }
    if (tools.has("subagent_spawn")) {
      delegated = true;
      return ["subagent_spawn", { name: workerName, template: "minirp://assets/minirp.base/agent-plugin",
        message: instruction }];
    }
    return ["activate_skill", { name: "subagents" }];
  };
}

function makeValidator(task, handler) {
  let next = 0;
  return tools => {
    if (!tools.has("plugin_debug")) return ["activate_skill", { name: "plugin-dev" }];
    if (next >= task.tests.length) return "Independent draft checks completed.";
    const [input, expected] = task.tests[next++];
    return ["plugin_debug", { handler, event: { arguments: input }, expected_result_json: JSON.stringify(expected) }];
  };
}

async function runHost(program, root, preset, { delegate, validator, worker, task, library }) {
  await mkdir(join(root, "presets"), { recursive: true });
  await writeFile(join(root, "presets", preset + ".json"), JSON.stringify({ name: "Benchmark preset" }));
  if (task?.reference) {
    const folder = join(presetDirectory(root, preset), "library");
    await mkdir(folder, { recursive: true });
    await writeFile(join(folder, library + ".json"), JSON.stringify({ title: "Routing weights", category: "Fixtures", body: task.reference }));
  }
  const fixture = createServer(async (request, response) => {
    try {
      const chunks = [];
      for await (const chunk of request) chunks.push(chunk);
      const body = JSON.parse(Buffer.concat(chunks));
      const mode = body.tools?.find(tool => ["exec", "codemode"].includes(tool.function?.name));
      const catalog = mode ? JSON.parse(mode.function.description.split("\nActive functions by skill: ")[1]) : null;
      const tools = new Set(catalog ? Object.values(catalog).flat() : body.tools?.map(tool => tool.function?.name) ?? []);
      const makeStep = body.model === "bench-validator" ? validator : delegate;
      if (typeof makeStep !== "function") throw new Error("Unexpected fixture route");
      const step = !mode && tools.has("activate_skill") &&
        body.messages?.[0]?.content?.includes("- codemode:")
        ? ["activate_skill", { names: ["codemode"] }]
        : makeStep(tools);
      let delta = { content: step };
      if (Array.isArray(step)) {
        const [name, args] = step;
        let command = { name, arguments: JSON.stringify(args) };
        if (catalog && name === "activate_skill" && body.tools.some(tool => tool.function?.name === name)) {
          command = { name, arguments: JSON.stringify({ names: args.names ?? [args.name] }) };
        } else if (catalog) {
          const owner = Object.keys(catalog).find(id => catalog[id].includes(name));
          const code = name === "activate_skill"
            ? `return await activate_skill(${JSON.stringify({ names: [args.name] })});`
            : `return await skills[${JSON.stringify(owner)}][${JSON.stringify(name)}](${JSON.stringify(args)});`;
          command = { name: mode.function.name, arguments: JSON.stringify({ code }) };
        }
        delta = { tool_calls: [{ index: 0, id: randomUUID(), type: "function", function: command }] };
      }
      response.writeHead(200, { "Content-Type": "text/event-stream" });
      response.end("data: " + JSON.stringify({ choices: [{ index: 0, delta,
        finish_reason: Array.isArray(step) ? "tool_calls" : "stop" }] }) + "\n\ndata: [DONE]\n\n");
    } catch { response.writeHead(500).end(); }
  });
  fixture.listen(0, "127.0.0.1");
  await once(fixture, "listening");
  let host;
  const lifetime = new AbortController();
  try {
    await writeFile(join(root, ".minirp-desktop.json"), JSON.stringify({
      preferences: { locale: "en" },
      providers: [{ id: "bench-fixture", protocol: "openai", url: "http://127.0.0.1:" + fixture.address().port }],
      agents: {
        preset: { provider: "bench-fixture", model: "bench-delegate" },
        plugin: validator ? { provider: "bench-fixture", model: "bench-validator" } :
          { provider: "environment", model: providerEnv.DEEPSEEK_MODEL ?? "deepseek-flash" },
      },
    }));
    host = spawn(program, [root, "--web", "--no-open"], { stdio: ["ignore", "pipe", "ignore"], windowsHide: true,
      env: { ...providerEnv, MINIRP_BROWSER_DATA_DIR: join(root, "browser") } });
    host.once("exit", () => lifetime.abort(new Error("host_exited")));
    const signal = AbortSignal.any([lifetime.signal, AbortSignal.timeout(180_000)]);
    const start = performance.now();
    const request = await connectDesktopWeb(host, signal);
    const client = randomUUID();
    const send = command => request("/api/command", { client, command });
    const response = await request(`/api/events?surface=1&client=${client}`);
    let began;
    const openRequest = randomUUID();
    for await (const event of desktopEvents(response)) {
      if (event.kind === "surface") {
        await send({ op: "agent_foreground", surface: event.id, revision: 1, visible: true });
        await send({ op: "open_preset", preset, request: openRequest });
      } else if (event.kind === "preset_opened" && event.request === openRequest && event.preset === preset) {
        await send({ op: "message", agent: "preset", preset, text: "Delegate the benchmark task." });
      } else if (event.kind === "plugin_agent_status" && (worker ? event.plugin_agent === worker : event.plugin_agent_name === workerName)) {
        if (event.status === "running") began ??= performance.now();
        else return { event, elapsedMs: Math.round(performance.now() - (began ?? start)) };
      }
    }
    throw new Error("event_stream_closed");
  } finally {
    lifetime.abort();
    if (host && host.exitCode === null && host.signalCode === null) {
      const exited = once(host, "exit").catch(() => {});
      host.kill();
      await exited;
    }
    fixture.closeAllConnections();
    await new Promise(resolve => fixture.close(resolve));
  }
}

function readWorker(directory, run) {
  const db = new DatabaseSync(join(directory, "session.sqlite"), { readOnly: true });
  try {
    const entry = key => db.prepare("SELECT content FROM entries WHERE key = ?").get(key)?.content;
    const group = pattern => db.prepare("SELECT content FROM entries WHERE key GLOB ? ORDER BY rowid").all(pattern)
      .map(row => JSON.parse(row.content));
    const record = JSON.parse(entry(execution + "runs/" + run) ?? "{}");
    const attempts = group(execution + "measurements/" + run + "/*");
    const calls = group(execution + "calls/*").filter(call => call.run === run);
    const definitions = JSON.parse(entry("_context/instructions") ?? "{}").tools ?? {};
    const summary = {
      requests: attempts.length, modelReplies: attempts.filter(attempt => attempt.outcome === "completed").length,
      toolBatches: record.tool_batches ?? null, runMs: record.elapsed_ms ?? null,
      modelMs: attempts.reduce((sum, attempt) => sum + (attempt.request_ms ?? 0), 0),
      combinedAddAvailable: Boolean(definitions.plugin_file_add?.parameters?.properties?.text),
      fileAdds: calls.filter(call => call.name === "plugin_file_add").length,
      assetCreates: calls.filter(call => call.name === "create_asset").length,
      greps: calls.filter(call => call.name === "grep").length,
      failedTools: calls.filter(call => call.status === "failed").length,
    };
    for (const token of ["input_tokens", "cached_input_tokens", "output_tokens", "reasoning_tokens"]) {
      const reported = attempts.map(attempt => attempt.usage?.[token]).filter(Number.isFinite);
      summary[token] = reported.length ? reported.reduce((sum, n) => sum + n, 0) : null;
      summary[token + "_reports"] = reported.length;
    }
    const history = entry("_context/history");
    return { summary, calls, historyHash: history ? digest(history) : null };
  } finally { db.close(); }
}

async function copyDraft(measured, verification, preset, worker, task) {
  const original = new DatabaseSync(join(presetDirectory(measured, preset), "agent.sqlite"), { readOnly: true });
  try {
    const key = draftPrefix + worker;
    const draft = original.prepare("SELECT content FROM entries WHERE key = ?").get(key)?.content;
    assert.ok(draft && JSON.parse(draft).initialized, "missing_draft");
    const files = JSON.parse(draft).files;
    for (const path of ["manifest.json", ...task.files]) assert.ok(files[path], "missing_deliverable");
    const directory = presetDirectory(verification, preset);
    const workerDir = join(directory, "plugin_agents", worker);
    await mkdir(workerDir, { recursive: true });
    await mkdir(join(verification, "attachments"), { recursive: true });
    // Copy only draft files and registrations. The validator starts with empty model history.
    await copyFile(join(presetDirectory(measured, preset), "plugin_agents", worker, "worker.json"), join(workerDir, "worker.json"));
    const record = JSON.parse((await readFile(join(workerDir, "worker.json"), "utf8")).replace(/^\uFEFF/, ""));
    delete record._run;
    delete record.result;
    record.status = "idle";
    await writeFile(join(workerDir, "worker.json"), JSON.stringify(record));
    const copy = new DatabaseSync(join(directory, "agent.sqlite"));
    try {
      copy.exec("CREATE TABLE entries(key TEXT PRIMARY KEY,content TEXT NOT NULL,revision INTEGER NOT NULL,updated_at TEXT NOT NULL)");
      const insert = copy.prepare("INSERT INTO entries VALUES (?, ?, 1, ?)");
      const time = new Date().toISOString();
      insert.run(key, draft, time);
      const entry = assetKey => original.prepare("SELECT content FROM entries WHERE key = ?").get(assetKey)?.content;
      for (const url of new Set(Object.values(files))) {
        // The same host supplies built-in library Assets. runHost provisions the same synthetic preset knowledge.
        if (url.startsWith("minirp://assets/minirp.library/") || url.startsWith("minirp://assets/minirp.knowledge/")) continue;
        const id = /^minirp:\/\/assets\/minirp\.agent\/([0-9a-f-]{36})$/.exec(url)?.[1];
        assert.ok(id, "unsupported_draft_asset");
        const owned = entry(ownedAssets + id);
        const assetKey = (owned ? ownedAssets : toolAssets) + id;
        const asset = owned ?? entry(assetKey);
        assert.ok(asset, "missing_asset_registration");
        const filename = JSON.parse(asset).id;
        assert.match(filename, /^asset-owned-(?:[0-9a-f]{12}|[0-9a-f-]{36})$/, "unsupported_asset_path");
        await copyFile(join(measured, "attachments", filename), join(verification, "attachments", filename));
        insert.run(assetKey, asset, time);
      }
    } finally { copy.close(); }
  } finally { original.close(); }
}

function canonical(value) {
  if (Array.isArray(value)) return "[" + value.map(canonical).join(",") + "]";
  if (value && typeof value === "object")
    return "{" + Object.keys(value).sort().map(key => JSON.stringify(key) + ":" + canonical(value[key])).join(",") + "}";
  return JSON.stringify(value);
}

function isSuccessfulDebug(call) {
  if (call.status !== "completed") return false;
  try { return JSON.parse(call.result).ok === true; } catch { return false; }
}

function summarize(samples) {
  const paired = samples.filter(sample => sample.verified && samples.some(other =>
    other.verified && other.task === sample.task && other.round === sample.round && other.variant !== sample.variant));
  return Object.fromEntries([...new Set(samples.map(sample => sample.task)), "all"].map(task =>
    [task, Object.fromEntries(["before", "after"].map(variant => {
      const group = paired.filter(sample => sample.variant === variant && (task === "all" || sample.task === task));
      const totals = {};
      for (const key of ["requests", "modelReplies", "toolBatches", "elapsedMs", "runMs", "modelMs",
        "input_tokens", "cached_input_tokens", "output_tokens", "reasoning_tokens"]) {
        const available = group.map(sample => sample[key]).filter(Number.isFinite);
        totals[key] = available.length ? available.reduce((sum, value) => sum + value, 0) : null;
      }
      const count = group.length;
      const averages = Object.fromEntries(Object.entries(totals).map(([key, total]) =>
        [key, total === null ? null : Math.round(100 * total / group.filter(sample => Number.isFinite(sample[key])).length) / 100]));
      return [variant, { count, ...averages, cachePercent: totals.input_tokens && totals.cached_input_tokens !== null
        ? Math.round(10000 * totals.cached_input_tokens / totals.input_tokens) / 100 : null }];
    }))]));
}

async function loadProviderEnvironment() {
  const env = { ...process.env };
  const selected = new Set(["DEEPSEEK_API_KEY", "DEEPSEEK_BASE_URL", "DEEPSEEK_MODEL", "DEEPSEEK_THINKING",
    "DEEPSEEK_REASONING_EFFORT", "DEEPSEEK_MAX_OUTPUT_TOKENS", "DEEPSEEK_CONTEXT_WINDOW", "MINIRP_PROVIDER_PROTOCOL"]);
  const file = await readFile(env.MINIRP_LIVE_MODEL_ENV ?? ".env", "utf8").catch(error => {
    if (error.code !== "ENOENT") throw error;
    return "";
  });
  for (const line of file.split(/\r?\n/)) {
    const separator = line.indexOf("=");
    const key = line.slice(0, separator).trim().replace(/^\uFEFF/, "");
    if (separator > 0 && selected.has(key) && env[key] === undefined)
      env[key] = line.slice(separator + 1).trim().replace(/^(["'])(.*)\1$/, "$2");
  }
  assert.ok(env.DEEPSEEK_API_KEY || env.DEEPSEEK_BASE_URL, "Configure a live model before running the benchmark.");
  return env;
}
