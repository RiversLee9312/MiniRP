import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { mkdir, rm } from "node:fs/promises";
import { createServer } from "node:http";
import { createSmokeWorkspace } from "./smoke-storage.mjs";
import { join, resolve } from "node:path";
import { chromium } from "playwright";

const program = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const workspace = await createSmokeWorkspace("minirp-catalog-");
let mode = "initial";
let helpModel;
const fixture = createServer((request, response) => {
  const url = new URL(request.url, "http://fixture.invalid");
  if (url.pathname === "/v1/chat/completions") {
    const chunks = [];
    request.on("data", (chunk) => chunks.push(chunk));
    request.on("end", () => {
      helpModel = JSON.parse(Buffer.concat(chunks)).model;
      response.writeHead(200, { "Content-Type": "text/event-stream" })
        .end('data: {"choices":[{"delta":{"content":"Context compaction summarizes earlier messages."}}]}\n\ndata: [DONE]\n\n');
    });
    return;
  }
  if (url.pathname === "/v1/models/fresh") {
    return response.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify({
      reasoning: { supported_efforts: ["max", "high", "low"] },
    }));
  }
  if (url.pathname !== "/v1/models") return response.writeHead(404).end();
  const cursor = url.searchParams.get("after");
  if (mode === "failure" && cursor) return response.writeHead(503).end("Fixture unavailable");
  response.writeHead(200, { "Content-Type": "application/json" });
  const saved = { id: "saved", name: "Saved model",
    ...(mode === "initial" ? { context_length: 32768, capabilities: { reasoning: { effort: ["low", "high"] } } } : {}),
    ...(mode === "smaller" ? { context_length: 12288 } : {}) };
  if (cursor) {
    assert.equal(cursor, "saved");
    const next = mode === "refresh" ? { id: "fresh", name: "New page model" }
      : mode === "smaller" ? { id: "smaller", name: "Smaller window model" }
      : { id: "second", name: "Second page model" };
    return response.end(JSON.stringify({ data: [{ id: "saved" }, next] }));
  }
  response.end(JSON.stringify({ data: mode === "failure" ? [{ id: "partial-only" }] : [saved],
    has_more: true, last_id: "saved" }));
});
fixture.listen(0, "127.0.0.1");
await once(fixture, "listening");

const host = spawn(program, ["--web", "--no-open", workspace], { stdio: ["ignore", "pipe", "pipe"] });
const ended = once(host, "exit");
let browser;
try {
  const url = await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("The desktop host did not start.")), 20000);
    let output = "";
    host.stdout.on("data", chunk => {
      output += chunk;
      const match = output.match(/MiniRP WebUI: (\S+)/);
      if (match) { clearTimeout(timer); resolve(match[1]); }
    });
    host.once("error", error => { clearTimeout(timer); reject(error); });
    host.once("exit", code => { clearTimeout(timer); reject(new Error("Desktop host exited with code " + code)); });
  });
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const page = await browser.newPage({ locale: "en-US" });
  page.setDefaultTimeout(15000);
  await page.goto(url);
  await page.getByRole("heading", { name: "No presets yet" }).waitFor();
  const button = (scope, name) => scope.getByRole("button", { name, exact: true });
  const dialog = name => page.getByRole("dialog", { name, exact: true });
  await button(page, "Settings").click();
  await button(dialog("Settings"), "Models and providers").click();
  const menus = dialog("Models and providers");
  await button(menus, "Providers").click();
  await button(dialog("Providers"), "Add provider").click();
  const editor = dialog("Add provider");
  await editor.getByLabel("Name", { exact: true }).fill("Catalog fixture");
  await editor.locator("input[type=url]").fill("http://127.0.0.1:" + fixture.address().port + "/v1");
  await editor.getByText("Manage models", { exact: true }).click();
  await button(editor, "Fetch models").click();
  await editor.getByText("second", { exact: true }).waitFor();
  await button(editor, "Save").click();
  await dialog("Providers").getByRole("button", { name: /^Catalog fixture/ }).waitFor();
  await button(dialog("Providers"), "Back").click();
  await button(menus, "Models").click();
  const models = dialog("Models");
  const catalog = models.getByRole("region", { name: "Available models" });
  await catalog.getByRole("switch", { name: "Saved model", exact: true }).waitFor();
  await button(models, "What is this?").click();
  const help = dialog("What is this?");
  await help.getByText("Select a default chat model to ask questions.").waitFor();
  await button(help, "Close").click();

  await button(catalog, "Model settings · Saved model").click();
  const options = dialog("Model settings");
  const contextSize = options.getByRole("spinbutton", { name: "Context size", exact: true });
  assert.equal(await contextSize.inputValue(), "");
  await options.getByText("Model context window (32,768 tokens)", { exact: true }).waitFor();
  const visual = process.env.MINIRP_VISUAL_CAPTURE;
  if (visual) {
    await mkdir(visual, { recursive: true });
    await page.screenshot({ path: join(visual, "web-context-window-default.png"), animations: "disabled" });
  }
  await contextSize.fill("16384");
  if (visual) await page.screenshot({ path: join(visual, "web-context-window.png"), animations: "disabled" });
  await button(options, "Save").click();

  mode = "refresh";
  await button(catalog, "Refresh models").click();
  await catalog.getByRole("switch", { name: "New page model", exact: true }).waitFor();
  await button(catalog, "Model settings · Saved model").click();
  await options.getByText("Model context window (32,768 tokens)", { exact: true }).waitFor();
  assert.equal(await contextSize.inputValue(), "16384");
  assert.equal(await options.getByRole("combobox", { name: /Thinking effort/ }).inputValue(), "high");
  await button(options, "Close").click();
  await options.waitFor({ state: "hidden" });

  mode = "smaller";
  await button(catalog, "Refresh models").click();
  await catalog.getByRole("switch", { name: "Smaller window model", exact: true }).waitFor();
  await button(catalog, "Model settings · Saved model").click();
  assert.equal(await contextSize.getAttribute("max"), "12288");
  assert.equal(await contextSize.inputValue(), "12288");
  await options.getByText("Model context window (12,288 tokens)", { exact: true }).waitFor();
  await button(options, "Reset").click();
  assert.equal(await contextSize.inputValue(), "");
  await button(options, "Save").click();
  mode = "refresh";
  await button(catalog, "Refresh models").click();
  await catalog.getByRole("switch", { name: "New page model", exact: true }).waitFor();
  await catalog.getByRole("switch", { name: "New page model", exact: true }).click();
  await button(catalog, "Model settings · New page model").click();
  const fetched = options.getByRole("combobox", { name: /Thinking effort/ });
  await fetched.waitFor();
  assert.equal(await fetched.inputValue(), "max");
  await fetched.selectOption("low");
  await button(options, "Save").click();
  await button(catalog, "Model settings · New page model").click();
  assert.equal(await fetched.inputValue(), "low");
  await button(options, "Close").click();

  mode = "failure";
  await button(catalog, "Refresh models").click();
  await catalog.getByRole("alert").waitFor();
  assert.match(await catalog.getByRole("alert").textContent(), /503/);
  assert.equal(await catalog.getByText("partial-only").count(), 0);
  assert.equal(await catalog.getByRole("switch", { name: "New page model" }).count(), 1);

  await button(models, "Save").click();
  await button(menus, "Back").click();
  const settings = dialog("Settings");
  await button(settings, "Agents").click();
  const agents = dialog("Agents");
  await button(agents, "By capability tier").click();
  await button(agents, "Primary agents").click();
  await dialog("Primary agents").getByRole("button", { name: /New page model|fresh/ }).click();
  const savedTiers = page.waitForResponse((response) => new URL(response.url()).pathname === "/api/settings" &&
    response.request().method() === "POST" && response.ok());
  await button(agents, "Save").click();
  await savedTiers;
  const stored = await (await page.request.get(new URL("/api/settings", page.url()).href)).json();
  assert.equal(stored.model_assignment_mode, "tiers");
  assert.equal(stored.agents["tier:primary"].model, "fresh");
  assert.equal(stored.providers[0].model_options.saved.context_window, 12288);
  assert.equal(stored.providers[0].model_options.saved.context_window_override, undefined);
  await button(settings, "Agents").click();
  assert.equal(await button(agents, "By capability tier").getAttribute("aria-pressed"), "true");
  if (process.env.MINIRP_VISUAL_CAPTURE) {
    await mkdir(process.env.MINIRP_VISUAL_CAPTURE, { recursive: true });
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-model-help-entry.png"), animations: "disabled" });
  }
  await button(agents, "What is this?").click();
  await help.getByRole("textbox").fill("What does compaction do?");
  await button(help, "Send").click();
  await help.getByText("Context compaction summarizes earlier messages.").waitFor();
  assert.equal(helpModel, "fresh");
  if (process.env.MINIRP_VISUAL_CAPTURE) {
    const directory = process.env.MINIRP_VISUAL_CAPTURE;
    await mkdir(directory, { recursive: true });
    await page.screenshot({ path: join(directory, "web-model-help.png"), animations: "disabled" });
  }
  await button(help, "Close").click();
  await button(agents, "What is this?").click();
  await help.getByText("Ask about any model setting. This chat is temporary.").waitFor();
  assert.equal(await help.getByText("Context compaction summarizes earlier messages.").count(), 0);

  const compact = await browser.newPage({ locale: "en-US", viewport: { width: 460, height: 760 } });
  await compact.addInitScript(() => {
    const supports = CSS.supports.bind(CSS);
    CSS.supports = (...args) => args[0] === "appearance" && args[1] === "base-select" ? false : supports(...args);
  });
  await compact.goto(url);
  await button(compact, "Settings").click();
  await button(compact.getByRole("dialog", { name: "Settings" }), "Appearance and behavior").click();
  const choice = compact.getByRole("button", { name: "Appearance", exact: true });
  await choice.press("ArrowDown");
  const variants = compact.getByRole("listbox", { name: "Appearance" });
  await variants.getByRole("option", { name: "System default" }).waitFor();
  if (process.env.MINIRP_VISUAL_CAPTURE)
    await compact.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-themed-select.png"), animations: "disabled" });
  await compact.keyboard.press("End");
  await compact.keyboard.press("Enter");
  await variants.waitFor({ state: "hidden" });
  assert.equal(await choice.textContent().then((text) => text.includes("Dark")), true);
  if (visual) {
    await compact.locator('html[data-theme="dark"]').waitFor({ state: "attached" });
    await compact.setViewportSize({ width: 393, height: 852 });
    mode = "smaller";
    await button(compact.getByRole("dialog", { name: "Appearance and behavior" }), "Back").click();
    await button(compact.getByRole("dialog", { name: "Settings", exact: true }), "Models and providers").click();
    await button(compact.getByRole("dialog", { name: "Models and providers", exact: true }), "Models").click();
    await button(compact.getByRole("region", { name: "Available models" }), "Model settings · Saved model").click();
    const compactOptions = compact.getByRole("dialog", { name: "Model settings", exact: true });
    await compactOptions.getByRole("spinbutton", { name: "Context size", exact: true }).fill("12289");
    await compactOptions.getByText("Enter 2,048–12,288 tokens.", { exact: true }).waitFor();
    await compact.screenshot({ path: join(visual, "web-context-window-error.png"), animations: "disabled" });
  }
  await compact.close();
  console.log("Desktop model catalog, tier routing and model help passed");
} finally {
  await browser?.close();
  host.kill();
  await ended.catch(() => {});
  fixture.close();
  await rm(workspace, { recursive: true, force: true, maxRetries: 4 });
}
