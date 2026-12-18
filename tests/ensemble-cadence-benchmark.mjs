import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { catalog, codeCall, execCall, libraryScript } from "./code-mode-fixture.mjs";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

const [baseline, candidate, repeats = "3", inputInterval, providerDelay = "80"] = process.argv.slice(2);
assert.ok(baseline && candidate, "Pass the release and candidate desktop entry points.");
const iterations = Number(repeats);
assert.ok(Number.isInteger(iterations) && iterations >= 1 && iterations <= 10);
const cadences = inputInterval === undefined ? [300, 30] : [Number(inputInterval)];
assert.ok(cadences.every(value => Number.isInteger(value) && value > 0), "Pass a positive input interval in milliseconds.");
const providerMs = Number(providerDelay);
assert.ok(Number.isInteger(providerMs) && providerMs > 0 && providerMs <= 30000, "Pass a provider delay between 1 and 30000 milliseconds.");
const inputCount = 12;

for (const cadence of cadences) {
  const results = { baseline: [], candidate: [] };
  for (let iteration = 0; iteration < iterations; iteration++) {
    const versions = iteration % 2 ? ["candidate", "baseline"] : ["baseline", "candidate"];
    for (const version of versions)
      results[version].push(await run(version === "baseline" ? baseline : candidate, cadence));
  }
  console.log(JSON.stringify({ cadenceMs: cadence, providerMs, inputsPerRun: inputCount, iterations,
    baseline: summarize(results.baseline), candidate: summarize(results.candidate) }));
}

async function run(program, cadence) {
  const workspace = await createSmokeWorkspace("minirp-cadence-", {cleanupOnExit: false});
  const preset = randomUUID();
  const id = randomUUID();
  const input = new Map();
  const events = [];
  let openingRequests = 0;
  let openingProbes = 0;
  let peakBacklog = 0;
  let modelError;
  const silence = number => number % 4 === 0;
  const provider = createServer(async (request, response) => {
    try {
      const body = JSON.parse(Buffer.concat(await Array.fromAsync(request)).toString("utf8"));
      const messages = body.messages;
      const active = catalog(body);
      const tools = Object.values(active).flat();
      const dialogue = messages.map(message => message.content ?? "").join("\n");
      const history = new Map(messages.flatMap(message => (message.tool_calls ?? []).map(call => [call.id, call])));
      const last = messages.at(-1);
      const lastCall = history.get(last.tool_call_id)?.id ?? "";
      const isActor = dialogue.includes("Your character is Ada");
      const opening = tools.includes("roomProgress");
      const close = () => response.end("data: [DONE]\n\n");
      let delta = {};
      let samples = [];
      if (opening) {
        openingRequests++;
        const roomName = isActor ? "Bridge" : "Lab";
        const destination = dialogue.match(new RegExp(roomName + " \\(([0-9a-f-]{36})\\)"))?.[1];
        if (lastCall.startsWith("openingPost")) delta = codeCall(active, "roomProgress", {percent: 100}, "openingDone");
        else if (lastCall === "openingDirectory") {
          const directory = JSON.parse(last.content);
          const scene = (directory.chats ?? directory).find(item => item.name === roomName);
          delta = codeCall(active, "chatSend", {chat: scene.id, text: "Opening acknowledged."}, "openingPost");
        } else if (destination) delta = codeCall(active, "chatSend", {chat: destination, text: "Opening acknowledged."}, "openingPost");
        else {
          openingProbes++;
          const code = dialogue.includes("api.Library.read") ? libraryScript("chats", "", false) : `
            const db = await api.Library.openDB(await api.Storage.getLibrary("chats"));
            try { return (await db.get("chats", "root")).chats; } finally { await db.close(); }
          `;
          delta = execCall(code, "openingDirectory");
        }
      } else if (isActor) {
        const numbers = [...new Set([...dialogue.matchAll(/beat-(\d+):/g)].map(match => Number(match[1])))];
        samples = numbers.map(number => input.get(number)).filter(sample => sample && sample.dispatched === undefined);
        for (const sample of samples) sample.dispatched = performance.now();
        const destination = [...dialogue.matchAll(/The triggering chat is Bridge \(([0-9a-f-]{36})\)/g)].at(-1)?.[1];
        const replies = samples.filter(sample => !silence(sample.number));
        if (destination && replies.length && tools.includes("chatSend"))
          delta = codeCall(active, "chatSend", {chat: destination,
            text: replies.map(sample => `ack-${sample.number}:`).join(" ")}, `acknowledge-${replies[0].number}`);
      }
      await delay(providerMs);
      const first = performance.now();
      for (const sample of samples) sample.firstToken = first;
      response.writeHead(200, {"Content-Type": "text/event-stream"});
      response.write("data: " + JSON.stringify({ choices: [{ delta,
        finish_reason: delta.tool_calls ? "tool_calls" : "stop" }] }) + "\n\n");
      close();
    } catch (error) { modelError = error; response.writeHead(500).end(); }
  });
  provider.listen(0, "127.0.0.1");
  await once(provider, "listening");

  await mkdir(join(workspace, "presets"), { recursive: true });
  await writeFile(join(workspace, "presets", preset + ".json"), JSON.stringify({
    name: "Benchmark station", chat_mode: "ensemble", agentic_search: false,
    chat_agent: { greeting_system_message: "Give a short station greeting." },
    ensemble: { agents: [{ id: "ada", name: "Ada" }, { id: "bryn", name: "Bryn" }], loading_messages: [],
      chats: [{ id, name: "Bridge", members: ["ada"] }, { id: randomUUID(), name: "Lab", members: ["bryn"] }] },
  }));
  await writeFile(join(workspace, ".minirp-desktop.json"), JSON.stringify({preferences: {locale: "en", readingSpeed: 80}}));
  const host = spawn(resolve(program), ["--web", "--no-open", workspace], { stdio: ["ignore", "pipe", "ignore"],
    env: { ...process.env, DEEPSEEK_BASE_URL: `http://127.0.0.1:${provider.address().port}/v1`,
      DEEPSEEK_API_KEY: "fixture", DEEPSEEK_MODEL: "fixture", MINIRP_PROVIDER_PROTOCOL: "openai",
      MINIRP_BROWSER_DATA_DIR: join(workspace, "browser") } });
  const exit = once(host, "exit");
  const abort = new AbortController();
  let stream;
  try {
    const connect = new URL(await waitForHost(host));
    const requestAccess = await fetch(connect, {redirect: "manual"});
    assert.equal(requestAccess.status, 302);
    const client = randomUUID();
    const headers = {Cookie: requestAccess.headers.get("set-cookie").split(";")[0], "X-MiniRP-Client": client};
    const command = async args => {
      const result = await fetch(new URL("/api/command", connect), {method: "POST", headers: {...headers, "Content-Type": "application/json"}, body: JSON.stringify(args)});
      assert.equal(result.status, 200, `Failed ${args.op}`);
    };
    let surface;
    stream = fetch(new URL(`/api/events?surface=1&client=${client}`, connect), {headers, signal: abort.signal}).then(async response => {
      assert.equal(response.status, 200);
      let lines = "";
      for await (const chunk of response.body.pipeThrough(new TextDecoderStream())) {
        lines += chunk;
        for (let end; (end = lines.indexOf("\n\n")) !== -1;) {
          const line = lines.slice(0, end);
          lines = lines.slice(end + 2);
          if (line.startsWith("event: surface\ndata: ")) {
            surface = line.slice("event: surface\ndata: ".length);
            continue;
          }
          if (!line.startsWith("data: ")) continue;
          for (const event of JSON.parse(line.slice(6))) {
            events.push({ event, at: performance.now() });
            if (event.kind === "error") throw new Error(event.message || event.code || "Workspace error.");
            if (event.kind !== "ensemble_message" || event.item.participant !== "ada") continue;
            for (const match of event.item.content.matchAll(/ack-(\d+):/g)) {
              const sample = input.get(Number(match[1]));
              if (sample && sample.answered === undefined) sample.answered = performance.now();
            }
          }
        }
      }
    }).catch(error => { if (!abort.signal.aborted) modelError = error; });
    await until(() => surface && events.length);
    await command({op: "agent_foreground", surface, visible: true, revision: 1});
    const preparing = performance.now();
    await command({op: "select_chat", preset});
    const loaded = await until(() => events.find(({event, at}) => at >= preparing && event.kind === "loaded" && event.ensemble_chats?.length), Math.max(12000, providerMs * 8 + 5000));
    const room = loaded.event.chat.id;
    const scene = loaded.event.ensemble_chats.find(chat => chat.name === "Bridge").id;
    const start = performance.now();
    for (let number = 1; number <= inputCount; number++) {
      await delay(Math.max(0, start + (number - 1) * cadence - performance.now()));
      input.set(number, {number, queued: performance.now()});
      peakBacklog = Math.max(peakBacklog, [...input.values()].filter(sample => sample.dispatched === undefined).length);
      await command({op: "message", chat: room, conversation: scene, text: `beat-${number}: report this cue.`});
    }
    const samples = [...input.values()];
    await until(() => samples.every(sample => sample.firstToken !== undefined && (silence(sample.number) || sample.answered !== undefined)), Math.max(3000, providerMs * (inputCount + 2) * 2 + 3000), false);
    return { openingMs: loaded.at - preparing, openingRequests,
      openingProbes, peakBacklog, samples: samples.map((sample, index) => ({
        dispatchMs: sample.dispatched === undefined ? null : sample.dispatched - sample.queued,
        firstTokenMs: sample.firstToken === undefined ? null : sample.firstToken - sample.dispatched,
        replyMs: sample.answered === undefined ? null : sample.answered - sample.queued,
        firstTokenToReplyMs: sample.answered === undefined || sample.firstToken === undefined ? null : sample.answered - sample.firstToken,
        repliedBeforeNextCue: silence(sample.number) || index === samples.length - 1 ? null :
          sample.answered !== undefined && sample.answered < samples[index + 1].queued,
        silent: silence(sample.number), processed: sample.firstToken !== undefined,
      })) };
  } finally {
    abort.abort();
    provider.closeAllConnections();
    provider.close();
    host.kill();
    await Promise.race([exit, delay(3000, undefined, {ref: false})]);
    await stream;
    await rm(workspace, {recursive: true, force: true, maxRetries: 2}).catch(() => {
      console.warn("Could not remove the temporary benchmark workspace.");
    });
  }

  async function until(predicate, timeout = 12000, required = true) {
    const end = performance.now() + timeout;
    while (performance.now() < end) {
      if (modelError) throw modelError;
      const result = predicate();
      if (result) return result;
      await delay(10);
    }
    if (required) throw new Error("Timed out waiting for room readiness. Observed event kinds: " + [...new Set(events.map(item => item.event.kind))].join(", "));
  }
}

function waitForHost(host) {
  return new Promise((resolve, reject) => {
    let output = "";
    const exit = () => finish(new Error("The desktop entry point exited before opening WebUI."));
    const timeout = setTimeout(() => finish(new Error("The desktop entry point did not start.")), 20000);
    const read = chunk => {
      output += chunk.toString();
      const address = output.match(/MiniRP WebUI: (\S+)/)?.[1];
      if (address) finish(null, address);
    };
    function finish(error, address) {
      clearTimeout(timeout);
      host.stdout.off("data", read);
      host.stdout.resume();
      host.off("exit", exit);
      host.off("error", finish);
      if (error) reject(error);
      else resolve(address);
    }
    host.stdout.on("data", read);
    host.once("exit", exit);
    host.once("error", finish);
  });
}

function summarize(runs) {
  const stats = values => {
    const sorted = values.filter(value => value !== null).sort((a, b) => a - b);
    const percentile = p => sorted.length ? Math.round(sorted[Math.ceil(p * sorted.length) - 1]) : null;
    return { samples: sorted.length, p50: percentile(0.5), p90: percentile(0.9) };
  };
  const samples = runs.flatMap(run => run.samples);
  const deadlineReplies = samples.filter(sample => sample.repliedBeforeNextCue !== null);
  return { openingMs: stats(runs.map(run => run.openingMs)), openingRequests: stats(runs.map(run => run.openingRequests)),
    openingProbes: stats(runs.map(run => run.openingProbes)), peakBacklog: stats(runs.map(run => run.peakBacklog)),
    queuedToModelMs: stats(samples.map(sample => sample.dispatchMs)), providerFirstTokenMs: stats(samples.map(sample => sample.firstTokenMs)),
    cueToReplyMs: stats(samples.map(sample => sample.replyMs)), firstTokenToReplyMs: stats(samples.map(sample => sample.firstTokenToReplyMs)),
    repliedBeforeNextCue: { eligible: deadlineReplies.length, matched: deadlineReplies.filter(sample => sample.repliedBeforeNextCue).length },
    intentionalSilence: samples.filter(sample => sample.silent && sample.processed).length,
    neverDispatched: samples.filter(sample => !sample.processed).length,
    missedReplies: samples.filter(sample => sample.processed && !sample.silent && sample.replyMs === null).length };
}
