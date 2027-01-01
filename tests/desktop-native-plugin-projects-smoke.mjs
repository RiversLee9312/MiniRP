import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, mkdtemp, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { chromium } from "playwright";

const hostPath = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const scratch = process.env.MINIRP_BUILD_SCRATCH || tmpdir();
await mkdir(scratch, { recursive: true });
const workspace = await mkdtemp(join(scratch, "minirp-native-plugin-projects-"));
const presetA = randomUUID();
const presetB = randomUUID();
const legacyA = "a1b2c3d4e5f6";
const legacyB = "b1b2c3d4e5f6";
const alphaName = "Alpha plugin preset";
const betaName = "Beta plugin preset";
const legacyAName = "Legacy report draft";
const legacyBName = "Beta draft fixture";
const freshName = "Fresh report project";
const messageLegacy = "Read the selected legacy draft container.";
const messageFresh = "Read the new project container.";
const messageBeta = "Read the selected beta draft container.";
const turnContainers = new Map();
const modelRequests = [];
let modelError;

function safe(value) {
  return String(value)
    .replace(/\/connect\/[a-f0-9]+/gi, "/connect/<redacted>")
    .replace(/MiniRP-\d+=[^;\s]+/g, "MiniRP-<port>=<redacted>")
    .replace(/127\.0\.0\.1:\d+/g, "127.0.0.1:<port>");
}

function sse(response, delta) {
  response.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-cache" });
  response.end("data: " + JSON.stringify({ choices: [{ index: 0, delta }] }) + "\n\ndata: [DONE]\n\n");
}

const model = createServer(async (request, response) => {
  try {
    const chunks = [];
    for await (const chunk of request) chunks.push(chunk);
    if (!request.url?.endsWith("/chat/completions")) {
      response.writeHead(404).end();
      return;
    }
    const completion = JSON.parse(Buffer.concat(chunks).toString("utf8"));
    if (!completion.stream) {
      response.writeHead(200, { "Content-Type": "application/json" });
      response.end(JSON.stringify({ choices: [{ message: { content: "Fixture" }, finish_reason: "stop" }] }));
      return;
    }
    const messages = completion.messages ?? [];
    const isPreset = messages.some(message => String(message.content ?? "").includes("You are PresetAgent"));
    if (!isPreset) {
      sse(response, { content: "Fixture reply." });
      return;
    }
    modelRequests.push(messages);
    const lastUser = messages.findLastIndex(message => message.role === "user");
    const userText = lastUser >= 0 ? String(messages[lastUser].content ?? "") : "";
    const tools = messages.slice(lastUser + 1).filter(message => message.role === "tool");
    const sequence = modelRequests.length;
    if (tools.length === 0) {
      sse(response, { tool_calls: [{ index: 0, id: "probe-activate-" + sequence, type: "function",
        function: { name: "activateSkill", arguments: JSON.stringify({ names: [
          { type: "skill", href: "minirp://skills/minirp.base/PluginDev" },
          { type: "skill", href: "minirp://skills/minirp.base/Library" },
        ] }) } }] });
    } else if (tools.length === 1) {
      const name = userText === messageBeta ? legacyBName : legacyAName;
      const code = userText === messageFresh
        ? `const dev = await api.Skills.open("PluginDev"); return (await dev.projectCreate({name:${JSON.stringify(freshName)}})).container;`
        : `const dev = await api.Skills.open("PluginDev");
           const items = await dev.projectList({});
           const project = items.find(item => item.name === ${JSON.stringify(name)});
           const {container} = await dev.projectOpen({id:project.id});
           await using manual = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}));
           const chapter = async id => (await Selector.where(Selector.key().eq(id)).select(manual.tables.knowledge).result())[0].content;
           const development = await chapter("development");
           const creation = await chapter("preset-creation");
           return {container, manualReady: development.includes("projectOpen({id})") &&
             creation.includes("Tell PresetAgent which plugin") && !creation.includes("project picker")};`;
      sse(response, { tool_calls: [{ index: 0, id: "probe-exec-" + sequence, type: "function",
        function: { name: "exec", arguments: JSON.stringify({ code }) } }] });
    } else {
      const content = String(tools.at(-1).content ?? "");
      const match = content.match(/minirp:\/\/containers\/[0-9a-f-]{36}/);
      assert.ok(match, "The PresetAgent tool result did not contain the active pluginDraft container.");
      if (userText !== messageFresh) {
        assert.match(content, /"manualReady"\s*:\s*true/, "The bundled manual still asks the user to select a project.");
      }
      turnContainers.set(userText, match[0]);
      sse(response, { content: "Active draft container is " + match[0] });
    }
  } catch (error) {
    modelError = error;
    if (!response.headersSent) response.writeHead(500);
    response.end("fixture model failed");
  }
});

async function seedLegacy(preset, id, name) {
  const directory = join(workspace, "preset_sessions", preset, "plugin_agents", id);
  await mkdir(join(directory, "source"), { recursive: true });
  await writeFile(join(directory, "source", "manifest.json"), JSON.stringify({
    id: "draft-" + id,
    packageName: "local.minichat.p" + id,
    presetId: preset,
    name,
    apiVersion: 2,
    entry: "index.js",
    actions: { handlers: { echo: "echo" } },
  }));
  await writeFile(join(directory, "source", "index.js"),
    "globalThis.handlers = { echo(event) { return event.arguments.status; } };\n");
  await writeFile(join(directory, "worker.json"), JSON.stringify({
    id, name, role: "plugin", status: "finished", result: "Old report",
    template: { type: "asset", href: "minirp://assets/minirp.base/agent-plugin" },
    profile_version: 1,
  }));
}

let host, browser;
let hostStderr = "";
try {
  await new Promise(resolve => model.listen(0, "127.0.0.1", resolve));
  const port = model.address().port;
  await mkdir(join(workspace, "presets"), { recursive: true });
  await writeFile(join(workspace, "presets", presetA + ".json"), JSON.stringify({
    id: presetA, name: alphaName, chat_mode: "character",
  }));
  await writeFile(join(workspace, "presets", presetB + ".json"), JSON.stringify({
    id: presetB, name: betaName, chat_mode: "character",
  }));
  await seedLegacy(presetA, legacyA, legacyAName);
  await seedLegacy(presetB, legacyB, legacyBName);
  await writeFile(join(workspace, ".env"), [
    "DEEPSEEK_BASE_URL=" + "http://127.0.0.1:" + port,
    "DEEPSEEK_API_KEY=fixture",
    "DEEPSEEK_MODEL=fixture-model",
  ].join("\n"));
  await writeFile(join(workspace, ".minirp-desktop.json"), JSON.stringify({
    preferences: { locale: "en", webSelection: { preset: presetA, chat: "", conversation: "" } },
  }));

  host = spawn(hostPath, ["--web", "--no-open", workspace], {
    env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(workspace, "no-container") },
    stdio: ["ignore", "pipe", "pipe"],
  });
  const hostExit = once(host, "exit");
  host.stderr.on("data", chunk => {
    if (hostStderr.length < 20000) hostStderr += chunk.toString();
  });
  const url = await new Promise((resolveUrl, reject) => {
    const timer = setTimeout(() => reject(new Error("The desktop host did not print a WebUI address.")), 30000);
    let output = "";
    host.stdout.on("data", chunk => {
      output += chunk.toString();
      const match = output.match(/MiniRP WebUI: (\S+)/);
      if (match) {
        clearTimeout(timer);
        resolveUrl(match[1]);
      }
    });
    host.once("error", error => { clearTimeout(timer); reject(error); });
    host.once("exit", code => { clearTimeout(timer); reject(new Error("The desktop host exited with code " + code)); });
  });

  const origin = new URL(url).origin;
  assert.equal((await fetch(origin + "/api/settings")).status, 401);
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const context = await browser.newContext({
    baseURL: origin, locale: "en-US", viewport: { width: 1200, height: 800 },
  });
  const page = await context.newPage();
  page.setDefaultTimeout(20000);
  const pageErrors = [];
  page.on("pageerror", error => pageErrors.push(error.message));
  await page.goto(url);
  await page.locator(".preset-home").getByRole("button", { name: alphaName, exact: true }).waitFor();

  const projectState = async (preset) => {
    const response = await page.request.post("/api/command", { data: { op: "plugin_projects", preset } });
    assert.ok(response.ok(), "The authenticated plugin_projects query failed.");
    const result = await response.json();
    assert.equal(result.kind, "plugin_projects");
    assert.equal(result.preset, preset);
    return result;
  };
  const openEditor = async (name) => {
    let releaseOpen;
    const waiting = new Promise(resolve => { releaseOpen = resolve; });
    const holdOpen = async route => {
      if (route.request().postDataJSON()?.op === "open_preset") await waiting;
      await route.continue();
    };
    await page.route("**/api/command", holdOpen);
    try {
      await page.locator(".preset-home").getByRole("button", { name, exact: true }).click();
      const cover = page.locator(".preset-session-opening");
      await cover.getByRole("progressbar").waitFor({ state: "attached" });
      const { width, height } = page.viewportSize();
      assert.deepEqual(await cover.boundingBox(), { x: 0, y: 0, width, height });
      assert.equal(await page.locator("main").getAttribute("inert"), "");
    } finally {
      releaseOpen();
      await page.unrouteAll({ behavior: "wait" });
    }
    await page.getByRole("heading", { name: "Edit preset", exact: true }).waitFor();
    await page.locator(".preset-session-opening").waitFor({ state: "detached" });
    assert.equal(await page.locator(".composer-project-chip").count(), 0);
  };
  const sendPresetMessage = async (text, expectedContainer) => {
    const input = page.locator(".composer textarea");
    const prefix = "Active draft container is ";
    const before = await page.evaluate(prefix => document.querySelector(".transcript")?.textContent.split(prefix).length ?? 1, prefix);
    await input.fill(text);
    await input.press("Enter");
    await page.waitForFunction(({ before, prefix }) =>
      document.querySelector(".transcript")?.textContent.split(prefix).length > before &&
      !document.querySelector(".composer .stop-action"), { before, prefix });
    const container = turnContainers.get(text);
    assert.ok(container);
    if (expectedContainer) assert.equal(container, expectedContainer);
  };
  const switchToPreset = async (fromName, toName) => {
    await page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true }).click();
    await page.locator(".preset-home").getByRole("button", { name: fromName, exact: true }).waitFor();
    await page.locator("#preset-select").click();
    await page.locator("#sidebar-preset-choices .preset-list .room-select")
      .filter({ hasText: toName }).click();
    await page.locator(".preset-home").getByRole("button", { name: toName, exact: true }).waitFor();
  };

  await openEditor(alphaName);
  const listedA = await projectState(presetA);
  assert.equal(listedA.selected, "");
  assert.equal(listedA.items.length, 1);
  const legacyContainer = listedA.items[0].container?.href;
  assert.match(legacyContainer, /^minirp:\/\/containers\/[0-9a-f-]{36}$/);
  await sendPresetMessage(messageLegacy, legacyContainer);
  assert.equal((await projectState(presetA)).selected, legacyA);
  await sendPresetMessage(messageFresh);
  const createdA = await projectState(presetA);
  assert.equal(createdA.items.length, 2);
  const fresh = createdA.items.find(item => item.name === freshName);
  assert.ok(fresh && fresh.id !== legacyA && fresh.legacy === false);
  assert.equal(createdA.selected, fresh.id);
  assert.equal(fresh.container?.href, "minirp://containers/" + fresh.id);
  assert.equal(turnContainers.get(messageFresh), fresh.container.href);

  await switchToPreset(alphaName, betaName);
  await openEditor(betaName);
  const listedB = await projectState(presetB);
  assert.equal(listedB.selected, "");
  assert.deepEqual(listedB.items.map(item => item.id), [legacyB]);
  const betaContainer = listedB.items[0].container?.href;
  assert.notEqual(betaContainer, fresh.container?.href);
  await sendPresetMessage(messageBeta, betaContainer);
  assert.equal((await projectState(presetB)).selected, legacyB);

  await switchToPreset(betaName, alphaName);
  await openEditor(alphaName);
  const finalA = await projectState(presetA);
  assert.equal(finalA.selected, fresh.id);
  assert.deepEqual(new Set(finalA.items.map(item => item.id)), new Set([fresh.id, legacyA]));
  assert.ok(modelRequests.length >= 9, "The PresetAgent turns did not run through the real model fixture.");
  assert.deepEqual(modelError ?? null, null);
  assert.deepEqual(pageErrors, []);
  console.log("NativeAOT PresetAgent opened migrated drafts, created a project through PluginDev, and kept both presets isolated.");
} catch (error) {
  if (hostStderr.trim()) console.error(safe(hostStderr).trim().split("\n").slice(-8).join("\n"));
  console.error(safe(error?.stack || error));
  process.exitCode = 1;
} finally {
  await browser?.close().catch(() => {});
  host?.kill();
  if (host) await Promise.race([once(host, "exit"), new Promise(resolve => setTimeout(resolve, 5000))]).catch(() => {});
  await new Promise(resolve => model.close(resolve));
  await rm(workspace, { recursive: true, force: true, maxRetries: 5 }).catch(() => {});
}
