import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, readFile, readdir, rm, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { setTimeout as delay } from "node:timers/promises";
import { chromium } from "playwright";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

// Run against a packaged desktop entry point. Model settings are supplied in the process
// environment or read from an existing .env below, and are never written to the fixture.
const [program, count = "20", peers = "3"] = process.argv.slice(2);
const countOf = (value, min) => {
  const count = Number(value);
  assert.ok(Number.isInteger(count) && count >= min && count <= 40);
  return count;
};
const privateCount = countOf(count, 1);
const peerCount = countOf(peers, 0);
const historyLines = Number(process.env.MINIRP_BENCH_HISTORY_LINES ?? "0");
assert.ok(Number.isInteger(historyLines) && historyLines >= 0 && historyLines <= 4000);
assert.ok(program, "Pass the path to the packaged desktop entry point.");
const env = { ...process.env };
const settings = new Set(["DEEPSEEK_API_KEY", "DEEPSEEK_BASE_URL", "DEEPSEEK_MODEL", "DEEPSEEK_THINKING",
  "DEEPSEEK_REASONING_EFFORT", "DEEPSEEK_MAX_OUTPUT_TOKENS", "DEEPSEEK_CONTEXT_WINDOW", "MINIRP_PROVIDER_PROTOCOL",
  "MINIRP_COPILOT_REASONING_EFFORT"]);
const settingsFile = env.MINIRP_LIVE_MODEL_ENV ?? ".env";
const contents = await readFile(settingsFile, "utf8").catch(error => {
  if (error.code !== "ENOENT") throw error;
  return "";
});
for (const line of contents.split(/\r?\n/)) {
  const separator = line.indexOf("=");
  const key = line.slice(0, separator).trim().replace(/^\uFEFF/, "");
  if (separator > 0 && settings.has(key) && env[key] === undefined)
    env[key] = line.slice(separator + 1).trim().replace(/^(["'])(.*)\1$/, "$2");
}
assert.ok(env.DEEPSEEK_API_KEY || env.DEEPSEEK_BASE_URL, "Configure a real model before running the live benchmark.");

const scenario = "这里是雾港的海事站。地图在北墙蓝柜，急救包在东侧长凳下，备用钥匙在值班台。水位正在上涨，涨水前从西门撤离。艾达负责信标，信标是琥珀色，备用电池有三块。值班日志的封面是绿色，警铃测试定在五点。";
const questions = [
  ["地图在哪？", /蓝柜|北墙/], ["急救包放哪儿了？", /长凳|东侧/], ["备用钥匙去哪找？", /值班台/],
  ["如果要撤离，走哪个门？", /西门/], ["信标谁负责？", /艾达/], ["信标是什么颜色？", /琥珀/],
  ["还有几块备用电池？", /三|3/], ["值班日志的封面是什么颜色？", /绿/], ["警铃几点测试？", /五|5/],
  ["水位现在是什么趋势？", /涨|升/], ["我站在值班台旁边，手边能找到哪样备用品？", /钥匙/],
  ["蓝柜在哪面墙？", /北/], ["谁能确认信标状态？", /艾达/], ["现在我该先记住哪个出口？", /西门/],
  ["长凳底下那件应急物资是什么？", /急救/], ["值班日志是什么颜色，什么时候测警铃？", /(?=.*绿)(?=.*[五5])/s],
  ["请简单复述备用电池的数量和信标颜色。", /(?=.*[三3])(?=.*琥珀)/s],
  ["北墙有什么东西可以帮我认路？", /地图/], ["五点安排了什么？", /警铃/], ["我们现在在哪儿？", /雾港|海事站/],
];
const workspace = await createSmokeWorkspace("minirp-live-copilot-");
const [preset, room, scene, message] = Array.from({ length: 4 }, randomUUID);
const sceneName = "Signal station";
const agents = [{ id: "ada", name: "艾达",
  prompt: "你是艾达，只在玩家角色公开发言并直接问你事实时用 chat_send 简短答复。回答请用中文。收到角色准备确认请求时调用 ready_for_copilot。没有公开的提问就保持安静并确认就绪。信标是琥珀色，备用电池三块，警铃五点测试。" }];
const groups = [{ id: "places", name: "Places", singleThreaded: true }];
const chat = { id: scene, name: sceneName, group: "places", members: { player: {}, ada: {} } };
const initial = { id: message, sequence: 1, role: "assistant", agent: "chat", participant: "ada", speaker: "艾达", content: scenario };
await mkdir(join(workspace, "presets"), { recursive: true });
await mkdir(join(workspace, "conversations", preset), { recursive: true });
await writeFile(join(workspace, "presets", preset + ".json"), JSON.stringify({
  name: "Live Copilot fixture", chat_mode: "ensemble", agentic_search: false,
  copilot: { enabled: true, player_prompt: "你是海事站的访客。请用中文私下回答玩家。\n" + scenario },
  ensemble: { player: { id: "player", name: "访客" }, agents, groups, chats: [chat] },
}));
await writeFile(join(workspace, "conversations", preset, room + ".json"), JSON.stringify({
  id: room, name: "Live benchmark room", mode: "ensemble", messages: [], blocks: [],
  _copilot: { started: true, scene },
  ensemble: { player: { id: "player", name: "访客" }, agents, groups, sequence: 1, opened_characters: ["ada"],
    chats: [{ ...chat, messages: [initial], blocks: [initial] }] },
}));
const desktop = { preferences: { locale: "en", readingSpeed: 80 } };
if (env.MINIRP_COPILOT_REASONING_EFFORT) {
  const effort = env.MINIRP_COPILOT_REASONING_EFFORT;
  desktop.agents = { copilot: { provider: "environment", model: env.DEEPSEEK_MODEL ?? "deepseek-flash",
    options: { reasoning_effort: effort, thinking: effort !== "none" } } };
}
await writeFile(join(workspace, ".minirp-desktop.json"), JSON.stringify(desktop));
// Measure an already open room. One-off character initialization is outside the samples.
const characterDirectory = join(workspace, "conversations", preset, room, "ensemble", "ada");
await seedSession(characterDirectory, "chat.sqlite", "_room/ready", "true");
if (historyLines > 0) {
  const history = [];
  for (let start = 0; start < historyLines; start += 100) {
    const notes = Array.from({ length: Math.min(100, historyLines - start) }, (_, index) => {
      const station = start + index;
      return `Archived survey station ${station}: gauge ${station * 31 % 421} mm, relay ${station * 37 % 139} clear, no action pending.`;
    });
    history.push({ role: "user", content: notes.join("\n") },
      { role: "assistant", content: "Archived the old survey.", reasoning_content: "This archival report needs no current action." });
  }
  await seedSession(join(workspace, "conversations", preset, room, "agents"), "copilot.sqlite",
    "_context/history", JSON.stringify(history));
}

const host = spawn(resolve(program), ["--web", "--no-open", workspace], {
  stdio: ["ignore", "pipe", "ignore"], env: { ...env, MINIRP_BROWSER_DATA_DIR: join(workspace, "browser") },
});
const exited = once(host, "exit");
let browser;
try {
  const address = await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("The desktop entry point did not start.")), 20000);
    host.stdout.on("data", function ready(chunk) {
      const match = chunk.toString().match(/MiniRP WebUI: (\S+)/);
      if (!match) return;
      clearTimeout(timer);
      host.stdout.off("data", ready);
      host.stdout.resume();
      resolve(match[1]);
    });
    host.once("error", error => { clearTimeout(timer); reject(error); });
    host.once("exit", () => { clearTimeout(timer); reject(new Error("The desktop entry point exited.")); });
  });
  browser = await chromium.launch(env.MINIRP_TEST_BROWSER ? { channel: env.MINIRP_TEST_BROWSER } : {});
  const page = await browser.newPage({ baseURL: new URL(address).origin, locale: "en-US", reducedMotion: "reduce" });
  await page.addInitScript(() => {
    const trace = window.benchmark = { state: null, sample: null, seen: new Set(), client: "" };
    const WorkerImpl = window.Worker;
    window.Worker = class extends WorkerImpl {
      constructor(...args) {
        super(...args);
        this.addEventListener("message", event => {
          for (const item of event.data?.events ?? []) {
            trace.seen.add(item.kind);
            if (item.kind === "error") {
              const message = item.message ?? "";
              trace.error = { code: item.code,
                http: message.match(/\bHTTP (\d{3})\b/)?.[1],
                category: /provider|model|connection|configure/i.test(message) ? "model" : "workspace" };
            }
            const now = performance.now();
            const sample = trace.sample;
            if (item.kind === "copilot_state") {
              trace.state = item;
              if (sample && item.chat === sample.room) {
                if (item.response_started && sample.started === null) sample.started = now - sample.at;
                if (item.response_acknowledged && item.status_id !== sample.priorStatus && item.status) {
                  sample.answer = item.status;
                  sample.style = item.status_style;
                  sample.privateReply = now - sample.at;
                  sample.priorStatus = item.status_id;
                  sample.updates++;
                }
                if (sample.started !== null && !item.awaiting_status && sample.completed === null)
                  sample.completed = now - sample.at;
                if (item.notice && !item.working) sample.error = true;
              }
            } else if (sample?.peer && item.kind === "ensemble_message" && item.item.participant === "player") {
              sample.post = now - sample.at;
            } else if (sample?.peer && item.kind === "ensemble_message" && item.item.participant === "ada" &&
                sample.post !== null && sample.peerReply === null) {
              sample.peerReply = now - sample.at;
            }
          }
        });
      }
      postMessage(value, ...transfer) {
        if (typeof value === "string" && /^[0-9a-f-]{36}$/.test(value)) trace.client = value;
        return super.postMessage(value, ...transfer);
      }
    };
  });
  await page.goto(address);
  const roomButton = page.getByRole("button", { name: "Live benchmark room", exact: true });
  const roomHeading = page.getByRole("heading", { name: "Live benchmark room", exact: true });
  await roomButton.or(roomHeading).first().waitFor();
  if (await roomHeading.count() === 0)
    await roomButton.click();
  try {
    await page.waitForFunction(room => window.benchmark.state?.chat === room, room, { timeout: 10000 });
  } catch {
    const opened = await page.evaluate(() => ({ events: [...window.benchmark.seen], error: window.benchmark.error,
      hasCopilot: Boolean(document.querySelector(".copilot-window,.copilot-panel")), enabled: window.benchmark.state?.enabled }));
    throw new Error("Could not open benchmark room: " + JSON.stringify(opened));
  }

  const samples = [];
  let blocked = false;
  for (let index = 0; index < privateCount + peerCount; index++) {
    const peer = index >= privateCount;
    const [question, expected] = questions[index % questions.length];
    const text = peer ? `请当面向艾达提问并等她回答。问题是「${question}」` : question + "请用一句话私下答复，无需采取行动。";
    try {
      await page.waitForFunction(() => {
        const state = window.benchmark.state;
        return state && (state.readiness_stalled || !state.working && !state.awaiting_status && !state.waiting_for_characters);
      }, null, { timeout: 90000 });
    } catch (error) {
      if (error.name !== "TimeoutError") throw error;
      blocked = true;
      break;
    }
    if (await page.evaluate(() => window.benchmark.state.readiness_stalled)) {
      blocked = true;
      break;
    }
    await page.evaluate(async ({ room, preset, text, peer }) => {
      const trace = window.benchmark;
      const sample = trace.sample = { room, peer, at: performance.now(), priorStatus: trace.state.status_id,
        started: null, completed: null, updates: 0, privateReply: null, firstVisible: null, post: null, peerReply: null };
      const observe = () => {
        if (trace.sample !== sample || sample.firstVisible !== null) return;
        const visible = document.querySelector(".copilot-full-reply, .copilot-update[data-style=compact] p");
        if (sample.answer && visible?.offsetWidth && visible.textContent?.trim() &&
            sample.answer.startsWith(visible.textContent.trim()))
          sample.firstVisible = performance.now() - sample.at;
        else requestAnimationFrame(observe);
      };
      requestAnimationFrame(observe);
      const result = await fetch("/api/command", { method: "POST",
        headers: { "Content-Type": "application/json", "X-MiniRP-Client": trace.client },
        body: JSON.stringify({ op: "copilot_input", chat: room, preset, request: crypto.randomUUID(), text }) });
      if (!result.ok) throw new Error("Copilot input was rejected.");
    }, { room, preset, text, peer });
    try {
      await page.waitForFunction(peer => {
        const sample = window.benchmark.sample;
        return sample.error || (sample.firstVisible !== null && sample.completed !== null && (!peer || sample.peerReply !== null));
      }, peer, { timeout: 55000 });
    } catch (error) {
      if (error.name !== "TimeoutError") throw error;
    }
    const sample = await page.evaluate(() => window.benchmark.sample);
    const ms = value => value === null ? null : Math.round(value);
    const result = { sample: index + 1, peer, modelStartedMs: ms(sample.started), firstVisibleMs: ms(sample.firstVisible),
      updates: sample.updates, lastStyle: sample.style, completedMs: ms(sample.completed),
      privateReplyMs: ms(sample.privateReply), actorPostMs: ms(sample.post), characterFirstPostMs: ms(sample.peerReply),
      characterAfterActorMs: sample.peerReply === null || sample.post === null ? null : ms(sample.peerReply - sample.post),
      valid: sample.completed !== null && Boolean(sample.answer) && (peer || expected.test(sample.answer)), error: Boolean(sample.error) };
    samples.push(result);
    console.log(JSON.stringify(result));
    if (index === 0 && result.privateReplyMs === null) throw new Error("The live model did not produce a private reply.");
  }
  const privateReplies = samples.filter(sample => !sample.peer);
  const peerTurns = samples.filter(sample => sample.peer);
  console.log(JSON.stringify({ blocked, historyLines, plannedPrivate: privateCount, plannedPeer: peerCount,
    privateReply: distribution(privateReplies, "privateReplyMs"),
    firstVisible: distribution(privateReplies, "firstVisibleMs"), characterFirstPost: distribution(peerTurns, "characterFirstPostMs"),
    characterAfterActor: distribution(peerTurns, "characterAfterActorMs"),
    validPrivateReplies: privateReplies.filter(sample => sample.valid).length, models: await modelMeasurements(workspace) }));
} finally {
  await browser?.close();
  host.kill();
  await Promise.race([exited.catch(() => {}), delay(5000, undefined, { ref: false })]);
  await rm(workspace, { recursive: true, force: true, maxRetries: 5 });
}

async function seedSession(directory, file, key, content) {
  await mkdir(directory, { recursive: true });
  const db = new DatabaseSync(join(directory, file));
  try {
    db.exec("CREATE TABLE entries(key TEXT PRIMARY KEY,content TEXT NOT NULL,revision INTEGER NOT NULL,updated_at TEXT NOT NULL)");
    db.prepare("INSERT INTO entries VALUES (?, ?, 1, ?)").run(key, content, new Date().toISOString());
  } finally { db.close(); }
}

function distribution(samples, key) {
  const numbers = samples.map(sample => sample[key]).filter(value => value !== null).sort((a, b) => a - b);
  const percent = p => numbers[Math.ceil(samples.length * p) - 1] ?? null;
  return { attempted: samples.length, received: numbers.length, p50: percent(0.5), p90: percent(0.9),
    within10s: numbers.filter(value => value <= 10000).length };
}

async function modelMeasurements(directory) {
  const rows = {};
  for (const file of await readdir(directory, { recursive: true })) {
    if (!file.endsWith(".sqlite")) continue;
    const db = new DatabaseSync(join(directory, file), { readOnly: true });
    try {
      if (!db.prepare("SELECT 1 FROM sqlite_master WHERE name = 'entries'").get()) continue;
      const measurements = db.prepare("SELECT content FROM entries WHERE key GLOB '_context/execution/measurements/*'").all()
        .map(row => JSON.parse(row.content));
      if (!measurements.length) continue;
      const role = file.match(/copilot/) ? "copilot" : file.match(/env/) ? "env" : "character";
      (rows[role] ??= []).push(...measurements);
    } finally { db.close(); }
  }
  return Object.fromEntries(Object.entries(rows).map(([role, attempts]) => {
    const completed = attempts.filter(attempt => attempt.outcome === "completed");
    const total = key => {
      const values = completed.map(attempt => attempt.usage[key]).filter(value => value !== null);
      return { reported: values.length, total: values.length ? values.reduce((a, b) => a + b, 0) : null };
    };
    return [role, { attempts: attempts.length, completed: completed.length,
      dispatch: distribution(completed, "dispatch_wait_ms"), generation: distribution(completed, "request_ms"),
      firstReasoning: distribution(completed, "first_reasoning_ms"), firstText: distribution(completed, "first_text_ms"),
      input: total("input_tokens"), cached: total("cached_input_tokens"),
      output: total("output_tokens"), reasoning: total("reasoning_tokens") }];
  }));
}
