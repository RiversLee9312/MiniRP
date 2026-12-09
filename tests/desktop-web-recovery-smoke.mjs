import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { join, resolve } from "node:path";
import { createInterface } from "node:readline";
import { chromium } from "playwright";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

const program = resolve(process.argv[2] ?? "artifacts/desktop/" +
  (process.platform === "win32" ? "win-x64/minirp.exe" : "linux-x64/minirp"));
const root = await createSmokeWorkspace("minirp-web-recovery-");
const key = "test-fixture-key";
const requests = [];
let finishReply;
function delta(response, text) {
  response.write("data: " + JSON.stringify({ choices: [{ delta: { content: text } }] }) + "\n\n");
}
const model = createServer(async (request, response) => {
  assert.equal(request.headers.authorization, "Bearer " + key);
  const body = JSON.parse(await Array.fromAsync(request).then(chunks => Buffer.concat(chunks).toString("utf8")));
  const messages = body.messages.filter(message => message.role === "user").map(message => message.content);
  const last = messages.at(-1);
  requests.push(messages);
  if (last === "Reject this request") {
    response.writeHead(401, { "Content-Type": "application/json" });
    response.end(JSON.stringify({ error: { message: "Fixture unauthorized" } }));
    return;
  }
  response.writeHead(200, { "Content-Type": "text/event-stream" });
  if (last === "Wait across reload" || last === "Stop this story" && requests.filter(
    messages => messages.includes("Stop this story")).length === 1) {
    delta(response, last === "Wait across reload" ? "Partial before reload. " : "Stopped partial.");
    finishReply = () => { delta(response, "Finished after reload."); response.end("data: [DONE]\n\n"); };
    return;
  }
  if (last === "Show a card") {
    if (!body.messages.some(message => message.tool_call_id === "fixture-activate-ui")) {
      response.write("data: " + JSON.stringify({ choices: [{ delta: { tool_calls: [{
        id: "fixture-activate-ui", index: 0, type: "function",
        function: { name: "activate_skill", arguments: '{"name":"interactive-ui"}' },
      }] }, finish_reason: "tool_calls" }] }) + "\n\n");
    } else delta(response, ["A code example.", "", "```js", "const sample = 42;", "```", "",
      "```openui-lang", 'root = Col([Text("Card fixture")])', "```", ""].join("\n"));
  } else delta(response, "Finished fixture response.");
  response.end("data: [DONE]\n\n");
});
await new Promise(done => model.listen(0, "127.0.0.1", done));
const endpoint = "http://127.0.0.1:" + model.address().port + "/v1";
const provider = { id: "fixture", name: "Fixture", url: endpoint, protocol: "openai", key, models: ["fixture-model"] };
const assignment = { provider: provider.id, model: provider.models[0] };
const first = randomUUID();
const second = randomUUID();
await mkdir(join(root, "presets"));
for (const [id, name] of [[first, "First preset"], [second, "Second preset"]]) {
  await writeFile(join(root, "presets", id + ".json"), JSON.stringify({ id, name }));
}
await writeFile(join(root, ".minirp-desktop.json"), JSON.stringify({
  providers: [provider], agents: { chat: assignment }, preferences: {
    locale: "en", webSelection: { preset: first, chat: "", conversation: "" },
  },
}));

let host;
let browser;
async function start() {
  host = spawn(program, ["--web", "--no-open", root], { stdio: ["ignore", "pipe", "inherit"] });
  const lines = createInterface({ input: host.stdout });
  for await (const line of lines) {
    if (line.startsWith("MiniRP WebUI: ")) return line.slice("MiniRP WebUI: ".length);
  }
  throw new Error("The WebUI host exited before publishing its connection link.");
}
async function stop() {
  if (!host || host.exitCode !== null || host.signalCode !== null) return;
  const exited = once(host, "exit");
  host.kill();
  await exited;
}
try {
  const url = await start();
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const context = await browser.newContext({ baseURL: new URL(url).origin, locale: "en", viewport: { width: 1024, height: 658 } });
  const page = await context.newPage();
  const renderErrors = [];
  page.on("console", message => { if (message.type() === "error") renderErrors.push(message.text()); });
  page.on("pageerror", error => renderErrors.push(error.message));
  page.setDefaultTimeout(12000);
  await page.goto(url);
  await page.getByRole("heading", { name: "First preset" }).waitFor();

  const settings = await (await page.request.get("/api/settings")).json();
  assert.equal(settings.providers[0].key_configured, true);
  assert.equal(settings.providers[0].key, undefined);
  assert(!JSON.stringify(settings).includes(key));
  const saved = await page.request.post("/api/settings", { data: { providers: settings.providers, agents: settings.agents } });
  assert(saved.ok());
  assert(!JSON.stringify(await saved.json()).includes(key));

  const tab = await context.newPage();
  tab.setDefaultTimeout(12000);
  await tab.goto(url);
  await tab.getByRole("heading", { name: "First preset" }).waitFor();
  await tab.locator("#preset-select").click();
  await tab.locator(".sidebar-preset-choices").getByRole("button", { name: "Second preset", exact: true }).click();
  await tab.getByRole("heading", { name: "Second preset" }).waitFor();
  assert(await page.getByRole("heading", { name: "First preset" }).isVisible());
  await tab.goBack();
  await tab.getByRole("heading", { name: "First preset" }).waitFor();
  await tab.goForward();
  await tab.getByRole("heading", { name: "Second preset" }).waitFor();

  const gear = page.locator(".toolbar-actions button").filter({ has: page.locator(".symbol").getByText("settings", { exact: true }) });
  await gear.click();
  await page.getByRole("dialog").getByRole("button", { name: "Appearance and behavior", exact: true }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Language", exact: true }).click();
  await page.getByRole("combobox", { name: "Language" }).selectOption("ar");
  await page.locator("html[dir=rtl]").waitFor({ state: "attached" });
  for (let step = 0; step < 3; step++) await page.keyboard.press("Escape");
  await page.locator("dialog.settings-modal").waitFor({ state: "detached" });
  await gear.click();
  await page.locator("dialog.settings-modal[open]").waitFor();
  await page.keyboard.press("Escape");
  await page.locator("dialog.settings-modal").waitFor({ state: "detached" });
  await page.request.post("/api/preferences", { data: { locale: "en", theme: "system_default" } });
  await page.evaluate(() => sessionStorage.removeItem("minirp.locale"));
  await page.reload();
  await page.locator("html[lang=en]").waitFor({ state: "attached" });
  await page.getByRole("heading", { name: "First preset" }).waitFor();

  async function send(text) {
    await page.bringToFront();
    await page.getByRole("button", { name: /^Stop/ }).waitFor({ state: "hidden" });
    await page.locator(".composer textarea").fill(text);
    await page.locator(".composer .send-action:enabled").waitFor();
    await page.locator(".composer textarea").press("Enter");
  }
  await send("Wait across reload");
  await page.getByText("Partial before reload.").waitFor();
  await tab.bringToFront();
  await page.reload();
  await page.getByText("Partial before reload.").waitFor();
  finishReply();
  await page.getByText("Finished after reload.", { exact: false }).waitFor();

  await send("Reject this request");
  try { await page.getByText("The provider rejected the request.", { exact: false }).waitFor(); }
  catch (error) { throw new Error(await page.locator(".notice:popover-open").allTextContents() + " | " + JSON.stringify(requests), { cause: error }); }
  await send("Stop this story");
  await page.getByText("Stopped partial.").waitFor();
  await page.getByRole("button", { name: /^Stop/ }).click();
  await page.getByRole("button", { name: "Retry", exact: true }).waitFor();
  await page.getByRole("button", { name: "Retry", exact: true }).click();
  await page.getByText("Finished fixture response.").waitFor();

  await send("Show a card");
  const frame = page.locator("iframe.open-ui").last();
  try { await frame.contentFrame().getByText("Card fixture", { exact: true }).waitFor(); }
  catch (error) { throw new Error(JSON.stringify({ count: await frame.count(), renderErrors }), { cause: error }); }
  assert.equal(await frame.getAttribute("sandbox"), "allow-scripts");
  assert(await page.locator(".reply-code .token.keyword").getByText("const").isVisible());
  assert(await page.locator(".reply-code").getByRole("button", { name: "Copy", exact: true }).isVisible());

  const search = page.getByRole("searchbox", { name: "Search chats" });
  await search.fill("Finished after reload");
  await page.locator(".room-list").getByRole("button", { name: "Wait across reload", exact: true }).waitFor();
  const archive = await page.request.post("/api/export", { data: { type: "preset", preset: first } });
  assert(archive.ok());
  const unchanged = await page.request.post("/api/import/preset", { multipart: {
    files: { name: "fixture.minirp-preset", mimeType: "application/octet-stream", buffer: await archive.body() },
  } });
  assert(unchanged.ok());
  assert.equal((await unchanged.json()).changed, false);

  await stop();
  await page.getByText("Reconnect using the link", { exact: false }).waitFor();
  const restarted = await start();
  const reopened = await context.newPage();
  await reopened.goto(restarted);
  await reopened.getByText("Finished after reload.", { exact: false }).waitFor();
  console.log("WebUI recovery, tab history, settings language, saved credentials, card isolation, code formatting, chat search and import feedback passed.");
} finally {
  await browser?.close();
  await stop();
  model.closeAllConnections();
  await new Promise(done => model.close(done));
}
