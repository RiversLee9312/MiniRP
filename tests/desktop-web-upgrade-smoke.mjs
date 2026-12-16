import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, writeFile, readdir } from "node:fs/promises";
import { createServer } from "node:http";
import { join, resolve } from "node:path";
import { createInterface } from "node:readline";
import { gzipSync } from "node:zlib";
import { chromium } from "playwright";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

const program = resolve(process.argv[2] ?? "artifacts/desktop/" +
  (process.platform === "win32" ? "win-x64/minirp.exe" : "linux-x64/minirp"));
const root = await createSmokeWorkspace("minirp-web-upgrade-");
const preset = randomUUID();
const requests = [];
const commands = [];
const answer = "Upgrade fixture completed.";
const model = createServer(async (request, response) => {
  const body = Buffer.concat(await Array.fromAsync(request)).toString("utf8");
  requests.push(body);
  if (requests.length === 1) {
    response.writeHead(400, { "Content-Type": "application/json" });
    response.end(JSON.stringify({ error: { message: "Upgrade fixture interrupted" } }));
    return;
  }
  response.writeHead(200, { "Content-Type": "text/event-stream" });
  response.end("data: " + JSON.stringify({ choices: [{ delta: { content: answer } }] }) + "\n\ndata: [DONE]\n\n");
});

let host;
let browser;
try {
  await new Promise(done => model.listen(0, "127.0.0.1", done));
  const provider = { id: "fixture", name: "Fixture", url: "http://127.0.0.1:" + model.address().port + "/v1",
    protocol: "openai", key: "test-fixture-key", models: ["fixture-model"] };
  const assignment = { provider: provider.id, model: provider.models[0] };
  await mkdir(join(root, "presets"));
  await writeFile(join(root, "presets", preset + ".json"), JSON.stringify({
    id: preset, name: "Legacy preset", setup_status: process.argv.includes("--draft") ? "draft" : "complete", chat_agent: { system_prompt: "A legacy chat template." },
  }));
  await writeFile(join(root, ".minirp-desktop.json"), JSON.stringify({
    providers: [provider], agents: { chat: assignment, preset: assignment },
    preferences: { locale: "en", webSelection: { preset, chat: "", conversation: "" } },
  }));
  const migrate = process.argv.includes("--migration");
  const versions = join(root, "versions");
  const snapshotCount = 320;
  const snapshot = index => join(versions, index.toString(16).padStart(12, "0"));
  const damagedIndex = snapshotCount - 1;
  const broken = join(snapshot(damagedIndex), "world.json.gz");
  if (migrate) {
    const sample = "migration".repeat(16000);
    for (let index = 0; index < snapshotCount; index++) {
      const dir = snapshot(index);
      await mkdir(dir, { recursive: true });
      if (index === damagedIndex) await writeFile(broken, "invalid gzip");
      else await writeFile(join(dir, "world.json"), JSON.stringify({ index, sample }));
    }
  }
  host = spawn(program, ["--web", "--no-open", root], { stdio: ["ignore", "pipe", "inherit"] });
  let url;
  for await (const line of createInterface({ input: host.stdout })) {
    if (line.startsWith("MiniRP WebUI: ")) {
      url = line.slice("MiniRP WebUI: ".length);
      break;
    }
  }
  assert.ok(url, "WebUI host exited before publishing a connection link");
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const page = await browser.newPage({ locale: "en", viewport: { width: 1024, height: 658 } });
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("request", request => {
    if (!request.url().endsWith("/api/command") || request.method() !== "POST") return;
    const command = request.postDataJSON();
    if (["message", "system_message", "steer", "resume_run", "resume_preset_interview"].includes(command.op))
      commands.push(command);
  });
  page.setDefaultTimeout(15000);
  await page.goto(url);
  const upgrade = page.locator(".preset-home").getByRole("button", { name: "Upgrade preset", exact: true });
  const editor = page.locator(".composer textarea");
  const gear = page.locator(".toolbar-actions").getByRole("button", { name: "Settings", exact: true });
  const settings = page.getByRole("dialog", { name: "Settings", exact: true });
  async function visitSettings() {
    await gear.click();
    await settings.getByRole("button", { name: "Close", exact: true }).click();
    await settings.waitFor({ state: "hidden" });
  }
  if (migrate) {
    const gate = page.locator('[data-migration="true"]');
    await gate.waitFor();
    const retry = gate.getByRole("button", { name: "Retry", exact: true });
    await gate.getByRole("progressbar").or(retry).first().waitFor({ state: "attached" });
    await page.keyboard.press("Escape");
    assert.ok(await gate.isVisible());
    assert.equal(await page.locator(".sidebar, .composer, .toolbar, .preset-home").count(), 0);
    assert.deepEqual(commands, []);
    await retry.waitFor({ timeout: 120000 });
    await page.reload();
    await retry.waitFor();
    assert.equal(await gate.getByRole("button").count(), 1);
    assert.equal(await gear.count(), 0);
    await writeFile(broken, gzipSync(JSON.stringify({ index: damagedIndex })));
    await retry.click();
    await upgrade.waitFor({ timeout: 120000 });
    assert.equal(await gate.count(), 0);
    const completed = (await readdir(versions, { recursive: true })).filter(name => name.endsWith("blocks-v1"));
    assert.equal(completed.length, snapshotCount);
  } else await upgrade.waitFor();
  const footer = page.locator(".library-footer");
  const picker = page.locator("#preset-select");
  const primary = footer.locator(":scope > button");
  assert.equal(await primary.count(), 1);
  assert.equal(await primary.getAttribute("aria-label"), "New chat");
  assert.ok(await primary.isDisabled());
  const initial = await primary.boundingBox();
  await picker.click();
  await footer.getByRole("button", { name: "Create preset", exact: true }).waitFor();
  assert.ok(await primary.isEnabled());
  await footer.evaluate(node => Promise.allSettled(node.getAnimations({ subtree: true }).map(a => a.finished)));
  const expanded = await primary.boundingBox();
  assert.ok(Math.abs(initial.y - expanded.y) < 1 && Math.abs(initial.x - expanded.x) < 1);
  await picker.click();
  assert.equal(await primary.getAttribute("aria-label"), "New chat");
  assert.ok(await primary.isDisabled());
  await visitSettings();
  await upgrade.click();
  await editor.waitFor();
  await page.waitForFunction(() => document.querySelector(".composer textarea")?.value.includes("Upgrade this preset"));
  const more = page.locator(".toolbar-actions").getByRole("button", { name: "More options", exact: true });
  await more.click();
  const menu = page.getByRole("menu", { name: "More options", exact: true });
  await menu.getByRole("menuitem", { name: "Manage preset" }).waitFor();
  assert.equal(await menu.getByRole("menuitem", { name: /^Settings ·/ }).count(), 0);
  await page.keyboard.press("Escape");
  await menu.waitFor({ state: "hidden" });
  const prompt = await editor.inputValue();
  assert.match(prompt, /plugin agent/i);
  const draft = prompt + " Check the old templates too.";
  await editor.fill(draft);
  await visitSettings();
  assert.equal(await editor.inputValue(), draft);
  await page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true }).click();
  await upgrade.click();
  await editor.waitFor();
  assert.equal(await editor.inputValue(), draft);
  assert.deepEqual(commands, []);
  assert.deepEqual(requests, []);

  await page.locator(".composer").getByRole("button", { name: "Send", exact: true }).click();
  const resume = page.getByRole("button", { name: "Continue generating", exact: true });
  await resume.waitFor();
  assert.equal(commands.length, 1);
  const message = commands[0];
  assert.equal(message.op, "message");
  assert.equal(message.agent, "preset");
  assert.equal(message.preset, preset);
  assert.equal(message.preset_upgrade, true);
  assert.equal(message.editor_turn, true);
  assert.equal(message.text, draft);
  assert.equal(requests.length, 1);
  assert.ok(requests[0].includes("Check the old templates too."));
  assert.equal(await editor.inputValue(), "");
  await page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true }).click();
  await upgrade.click();
  await resume.waitFor();
  await visitSettings();
  assert.equal(await editor.inputValue(), "");
  assert.equal(commands.length, 1);
  await resume.click();
  await page.locator(".assistant-reply").getByText(answer, { exact: true }).waitFor();
  assert.deepEqual(commands.map(command => command.op), ["message", "resume_run"]);
  assert.equal(requests.length, 2);
  assert.deepEqual(errors, []);
  console.log("Legacy preset settings, editable draft, re-entry, explicit submission and recovery passed.");
} finally {
  await browser?.close();
  if (host && host.exitCode === null && host.signalCode === null && host.pid) {
    const exited = once(host, "exit");
    host.kill();
    await exited;
  }
  model.closeAllConnections();
  await new Promise(done => model.close(done));
}
