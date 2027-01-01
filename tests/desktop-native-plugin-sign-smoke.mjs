import assert from "node:assert/strict";
import { spawn, execFileSync } from "node:child_process";
import { createHash, randomUUID } from "node:crypto";
import { existsSync, readFileSync } from "node:fs";
import { once } from "node:events";
import { mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { chromium } from "playwright";

const hostPath = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const scratch = process.env.MINIRP_BUILD_SCRATCH || tmpdir();
await mkdir(scratch, { recursive: true });
const workspace = await mkdtemp(join(scratch, "minirp-native-plugin-sign-"));
const preset = randomUUID();
const presetName = "Signer plugin preset";
const legacyId = "ab12cd34ef56";
const legacyName = "Legacy signed draft";
const legacyPackage = "local.minichat.p" + legacyId;
const freshName = "Fresh signed project";
const messageBorrow = "Attempt to verify the legacy project before it has a deployment.";
const messageLegacy = "Publish and verify the legacy project with PluginDev.";
const messageFresh = "Prepare, publish and verify the new project with PluginDev.";
const messageFreshVerify = "Verify the new project again with PluginDev.";
const plans = new Map();
const callSteps = new Map();
const results = new Map();
const execCalls = [];
let modelError;
let modelSequence = 0;

function safe(value) {
  return String(value)
    .replace(/\/connect\/[a-f0-9]+/gi, "/connect/<redacted>")
    .replace(/MiniRP-\d+=[^;\s]+/g, "MiniRP-<port>=<redacted>")
    .replace(/127\.0\.0\.1:\d+/g, "127.0.0.1:<port>");
}

function openssl() {
  if (process.env.MINIRP_TEST_OPENSSL) return process.env.MINIRP_TEST_OPENSSL;
  if (process.platform === "win32") {
    for (const candidate of [
      "C:\\Program Files\\Git\\usr\\bin\\openssl.exe",
      "C:\\Program Files\\Git\\mingw64\\bin\\openssl.exe",
    ]) if (existsSync(candidate)) return candidate;
  }
  return "openssl";
}

function syntheticCredential(directory, tag) {
  const tool = openssl();
  const keyPem = join(directory, tag + ".key.pem");
  const certPem = join(directory, tag + ".cert.pem");
  const keyDer = join(directory, tag + ".key.der");
  const certDer = join(directory, tag + ".cert.der");
  execFileSync(tool, ["genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", keyPem],
    { stdio: "ignore" });
  execFileSync(tool, ["req", "-new", "-x509", "-key", keyPem, "-subj",
    "/CN=MiniRP synthetic development plugin " + tag, "-days", "3650", "-out", certPem], { stdio: "ignore" });
  execFileSync(tool, ["pkcs8", "-topk8", "-nocrypt", "-in", keyPem, "-outform", "DER", "-out", keyDer],
    { stdio: "ignore" });
  execFileSync(tool, ["x509", "-in", certPem, "-outform", "DER", "-out", certDer], { stdio: "ignore" });
  const certificate = readFileSync(certDer);
  return {
    record: JSON.stringify({
      key: readFileSync(keyDer).toString("base64"),
      certificate: certificate.toString("base64"),
    }),
    fingerprint: createHash("sha256").update(certificate).digest("hex").toUpperCase(),
  };
}

function sse(response, delta) {
  response.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-cache" });
  response.end("data: " + JSON.stringify({ choices: [{ index: 0, delta }] }) + "\n\ndata: [DONE]\n\n");
}

function scriptCall(id, code) {
  execCalls.push(code);
  return { tool_calls: [{ index: 0, id, type: "function",
    function: { name: "exec", arguments: JSON.stringify({ code }) } }] };
}

function stepCode(step, plan) {
  if (step === "prepare") return `
    const fs = api.ContainerFS;
    const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
    const manifestFile = await fs.getFile(container, "manifest.library");
    const manifestUrl = await fs.open(manifestFile, ["read", "write"]);
    try {
      await using edit = await api.Library.modify(manifestUrl);
      const root = Selector.where(Selector.key().eq("root")).select(edit.tables.manifest);
      const [manifest] = await root.result();
      manifest.name = "Fresh signed report";
      manifest.actions = { handlers: { echo: "echo" } };
      await Transform.set(Selector.value(), manifest).apply(root);
      await edit.finish();
    } finally { await fs.close(manifestUrl); }
    const entryFile = await fs.getFile(container, "index.ts");
    const entryUrl = await fs.open(entryFile, ["read", "write"]);
    try {
      const bytes = await api.Text.encode("globalThis.handlers = { echo(event) { return { fresh: true }; } };");
      await ReadableStream.from([bytes]).pipeTo(await api.Assets.openWrite(entryUrl));
    } finally { await fs.close(entryUrl); }
    return { prepared: true };
  `;
  const method = step === "publish" ? "pluginPublish" : "pluginVerify";
  return `
    const dev = await api.Skills.open("PluginDev");
    return await dev.${method}({
      handler: parseURL("minirp://hooks/${plan.packageName}/echo", "hook"),
      event: { arguments: {} },
      expectedResult: ${JSON.stringify(plan.expected)}
    });
  `;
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
    if (!messages.some(message => String(message.content ?? "").includes("You are PresetAgent"))) {
      sse(response, { content: "Fixture reply." });
      return;
    }
    const lastUser = messages.findLastIndex(message => message.role === "user");
    const userText = lastUser >= 0 ? String(messages[lastUser].content ?? "") : "";
    const plan = plans.get(userText);
    if (!plan) {
      sse(response, { content: "Fixture reply." });
      return;
    }
    if (!results.has(userText)) results.set(userText, {});
    for (const message of messages.slice(lastUser + 1)) {
      if (message.role !== "tool") continue;
      const call = callSteps.get(message.tool_call_id);
      if (call?.userText === userText) results.get(userText)[call.step] = String(message.content ?? "");
    }
    const tools = messages.slice(lastUser + 1).filter(message => message.role === "tool");
    if (tools.length === 0) {
      const id = "probe-activate-" + (++modelSequence);
      callSteps.set(id, { userText, step: "activate" });
      sse(response, { tool_calls: [{ index: 0, id, type: "function", function: { name: "activateSkill",
        arguments: JSON.stringify({ names: [
          { type: "skill", href: "minirp://skills/minirp.base/PluginDev" },
          { type: "skill", href: "minirp://skills/minirp.base/Library" },
          { type: "skill", href: "minirp://skills/minirp.base/Assets" },
        ] }) } }] });
      return;
    }
    const steps = [];
    if (plan.prepare) steps.push("prepare");
    if (plan.publish) steps.push("publish");
    if (plan.verify) steps.push("verify");
    const index = tools.length - 1;
    if (index < steps.length) {
      const step = steps[index];
      const id = "probe-" + plan.key + "-" + step + "-" + (++modelSequence);
      callSteps.set(id, { userText, step });
      sse(response, scriptCall(id, stepCode(step, plan)));
      return;
    }
    sse(response, { content: "PluginDev scenario complete: " + plan.key });
  } catch (error) {
    modelError = error;
    if (!response.headersSent) response.writeHead(500);
    response.end("fixture model failed");
  }
});

async function seedLegacy(signer) {
  const directory = join(workspace, "preset_sessions", preset, "plugin_agents", legacyId);
  await mkdir(join(directory, "source"), { recursive: true });
  await writeFile(join(directory, "source", "manifest.json"), JSON.stringify({
    id: "draft-" + legacyId,
    packageName: legacyPackage,
    presetId: preset,
    name: legacyName,
    apiVersion: 2,
    entry: "index.js",
    actions: { handlers: { echo: "echo" } },
  }));
  await writeFile(join(directory, "source", "index.js"),
    "globalThis.handlers = { echo(event) { return { legacy: true }; } };\n");
  await writeFile(join(directory, "worker.json"), JSON.stringify({
    id: legacyId, name: legacyName, role: "plugin", status: "finished", result: "Old report",
    template: { type: "asset", href: "minirp://assets/minirp.base/agent-plugin" },
    profile_version: 1,
  }));
  await writeFile(join(directory, "signer.json"), signer.record);
  await writeFile(join(directory, "deployment.json"), JSON.stringify({ signer: signer.fingerprint }));
  const before = {};
  for (const name of ["worker.json", "signer.json", "deployment.json", "source/manifest.json", "source/index.js"]) {
    before[name] = await readFile(join(directory, name));
  }
  return { directory, before };
}

function parseResult(raw, label) {
  assert.ok(typeof raw === "string" && raw.trim().length > 0, label + " returned no tool result.");
  try { return JSON.parse(raw); }
  catch { assert.fail(label + " did not return JSON: " + safe(raw.slice(0, 240))); }
}

let host, browser;
let hostStderr = "";
try {
  await new Promise(resolve => model.listen(0, "127.0.0.1", resolve));
  const port = model.address().port;
  const credentialDir = join(workspace, "synthetic-credentials");
  await mkdir(credentialDir, { recursive: true });
  const legacySigner = syntheticCredential(credentialDir, "legacy");
  const freshSigner = syntheticCredential(credentialDir, "fresh");
  assert.notEqual(legacySigner.fingerprint, freshSigner.fingerprint);
  const legacyFixture = await seedLegacy(legacySigner);
  await mkdir(join(workspace, "presets"), { recursive: true });
  await writeFile(join(workspace, "presets", preset + ".json"), JSON.stringify({
    id: preset, name: presetName, chat_mode: "character",
  }));
  await writeFile(join(workspace, ".env"), [
    "DEEPSEEK_BASE_URL=" + "http://127.0.0.1:" + port,
    "DEEPSEEK_API_KEY=fixture",
    "DEEPSEEK_MODEL=fixture-model",
  ].join("\n"));
  await writeFile(join(workspace, ".minirp-desktop.json"), JSON.stringify({
    preferences: { locale: "en", webSelection: { preset, chat: "", conversation: "" } },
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
      if (match) { clearTimeout(timer); resolveUrl(match[1]); }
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
  page.setDefaultTimeout(30000);
  const pageErrors = [];
  page.on("pageerror", error => pageErrors.push(error.message));
  await page.goto(url);
  await page.locator(".preset-home").getByRole("button", { name: presetName, exact: true }).waitFor();
  await page.locator(".preset-home").getByRole("button", { name: presetName, exact: true }).click();
  await page.getByRole("heading", { name: "Edit preset", exact: true }).waitFor();
  assert.equal(await page.locator(".composer-project-chip").count(), 0);

  const command = async (op, args = {}) => {
    const response = await page.request.post("/api/command", { data: { op, preset, ...args } });
    assert.ok(response.ok(), "Authenticated command failed: " + op);
    return await response.json();
  };
  const sendPresetMessage = async (text, plan) => {
    plans.set(text, plan);
    const input = page.locator(".composer textarea");
    await input.fill(text);
    await input.press("Enter");
    await page.waitForFunction(expected =>
      document.querySelector(".transcript")?.textContent?.includes("PluginDev scenario complete: " + expected),
    plan.key);
    await page.locator(".composer .stop-action").waitFor({ state: "hidden" });
    assert.deepEqual(modelError ?? null, null);
    assert.deepEqual(pageErrors, []);
  };

  // Create a new project and plant its synthetic development credential before publishing.
  const created = await command("plugin_project_create", { name: freshName });
  assert.equal(created.kind, "plugin_projects");
  const freshId = created.selected;
  assert.match(freshId, /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
  const freshPackage = "local.minirp.p" + freshId.replaceAll("-", "");
  const freshDir = join(workspace, "preset_sessions", preset, "plugin_projects", freshId);
  await writeFile(join(freshDir, "signer.json"), freshSigner.record);
  await sendPresetMessage(messageFresh, {
    key: "freshPublish", prepare: true, publish: true, verify: true,
    packageName: freshPackage, expected: { fresh: true },
  });
  const freshResults = results.get(messageFresh);
  const freshPublish = parseResult(freshResults.publish, "new project pluginPublish");
  assert.equal(freshPublish.id, "draft-" + freshId);
  assert.equal(freshPublish.packageName, freshPackage);
  assert.equal(freshPublish.signer, freshSigner.fingerprint, "New project must sign with its synthetic project credential.");
  assert.equal(freshPublish.verification?.ok, true, JSON.stringify(freshPublish.verification));
  assert.equal(freshPublish.scope?.mode, "include");
  const freshVerify = parseResult(freshResults.verify, "new project pluginVerify");
  assert.equal(freshVerify.ok, true);
  assert.deepEqual(freshVerify.result, { fresh: true });
  assert.equal(await readFile(join(freshDir, "signer.json"), "utf8"), freshSigner.record);
  assert.equal(JSON.parse(stripBom(await readFile(join(freshDir, "deployment.json"), "utf8"))).signer, freshSigner.fingerprint);
  assert.ok((await readFile(join(workspace, "plugins", "draft-" + freshId + ".plugin"))).length > 0);

  // Selecting the migrated legacy project must not borrow the new project's deployment or signer.
  const selectedLegacy = await command("plugin_project_select", { id: legacyId });
  assert.equal(selectedLegacy.selected, legacyId);
  await sendPresetMessage(messageBorrow, {
    key: "legacyBorrow", verify: true, packageName: legacyPackage, expected: { legacy: true },
  });
  const borrowRaw = results.get(messageBorrow).verify;
  assert.match(borrowRaw, /Unknown plugin|no deployment/i, "Legacy project must not verify using another project's deployment: " + safe(borrowRaw).slice(0, 400));
  assert.equal(borrowRaw.includes('"ok":true'), false);
  assert.equal(await existsAsync(join(workspace, "plugins", "draft-" + legacyId + ".plugin")), false);

  // Publish and verify the legacy project using its preserved migrated synthetic credential.
  await sendPresetMessage(messageLegacy, {
    key: "legacyPublish", publish: true, verify: true,
    packageName: legacyPackage, expected: { legacy: true },
  });
  const legacyResults = results.get(messageLegacy);
  const legacyPublish = parseResult(legacyResults.publish, "legacy pluginPublish");
  assert.equal(legacyPublish.id, "draft-" + legacyId);
  assert.equal(legacyPublish.packageName, legacyPackage);
  assert.equal(legacyPublish.signer, legacySigner.fingerprint, "Legacy project must keep its migrated signer.");
  assert.notEqual(legacyPublish.signer, freshSigner.fingerprint);
  assert.equal(legacyPublish.verification?.ok, true, JSON.stringify(legacyPublish.verification));
  const legacyVerify = parseResult(legacyResults.verify, "legacy pluginVerify");
  assert.equal(legacyVerify.ok, true);
  assert.deepEqual(legacyVerify.result, { legacy: true });
  const migratedLegacy = join(workspace, "preset_sessions", preset, "plugin_projects", legacyId);
  assert.equal(await readFile(join(migratedLegacy, "signer.json"), "utf8"), legacySigner.record);
  assert.equal(JSON.parse(stripBom(await readFile(join(migratedLegacy, "deployment.json"), "utf8"))).signer,
    legacySigner.fingerprint);
  assert.ok((await readFile(join(workspace, "plugins", "draft-" + legacyId + ".plugin"))).length > 0);
  for (const [name, bytes] of Object.entries(legacyFixture.before)) {
    assert.deepEqual(await readFile(join(legacyFixture.directory, name)), bytes,
      "Legacy worker history changed: " + name);
  }

  // Switch back to the new project and confirm its own signer/authorization still verifies.
  const selectedFresh = await command("plugin_project_select", { id: freshId });
  assert.equal(selectedFresh.selected, freshId);
  await sendPresetMessage(messageFreshVerify, {
    key: "freshVerifyAgain", verify: true, packageName: freshPackage, expected: { fresh: true },
  });
  const freshVerifyAgain = parseResult(results.get(messageFreshVerify).verify, "new project pluginVerify again");
  assert.equal(freshVerifyAgain.ok, true);
  assert.deepEqual(freshVerifyAgain.result, { fresh: true });

  const listed = await command("plugin_projects");
  assert.equal(listed.kind, "plugin_projects");
  assert.equal(listed.selected, freshId);
  const byId = Object.fromEntries(listed.items.map(item => [item.id, item]));
  assert.equal(byId[freshId].hasDeployment, true);
  assert.equal(byId[legacyId].signer, legacySigner.fingerprint);
  assert.equal(byId[legacyId].hasDeployment, true);
  assert.equal(execCalls.filter(code => code.includes(".pluginPublish(")).length, 2);
  assert.equal(execCalls.filter(code => code.includes(".pluginVerify(")).length, 4);
  assert.ok(execCalls.some(code => code.includes("api.Text.encode")));
  console.log("NativeAOT PluginDev signing smoke passed: synthetic new/legacy credentials, real publish/verify, and cross-project isolation.");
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

function stripBom(value) {
  return String(value).replace(/^\uFEFF/, "");
}

async function existsAsync(path) {
  try { await readFile(path); return true; } catch { return false; }
}
