import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { mkdtemp, rm } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { chromium } from "playwright";

const program = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const workspace = await mkdtemp(join(tmpdir(), "minirp-catalog-"));
let mode = "initial";
const fixture = createServer((request, response) => {
  const url = new URL(request.url, "http://fixture.invalid");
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
    ...(mode === "initial" ? { context_length: 32768, capabilities: { reasoning: { effort: ["low", "high"] } } } : {}) };
  if (cursor) {
    assert.equal(cursor, "saved");
    return response.end(JSON.stringify({ data: [{ id: "saved" },
      mode === "refresh" ? { id: "fresh", name: "New page model" } : { id: "second", name: "Second page model" }] }));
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

  mode = "refresh";
  await button(catalog, "Refresh models").click();
  await catalog.getByRole("switch", { name: "New page model", exact: true }).waitFor();
  await button(catalog, "Model settings · Saved model").click();
  const options = dialog("Model settings");
  await options.getByText("Model context window (32768 tokens)", { exact: true }).waitFor();
  assert.equal(await options.getByRole("combobox", { name: /Thinking effort/ }).inputValue(), "high");
  await button(options, "Close").click();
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
  console.log("Desktop model refresh and partial-page recovery passed");
} finally {
  await browser?.close();
  host.kill();
  await ended.catch(() => {});
  fixture.close();
  await rm(workspace, { recursive: true, force: true, maxRetries: 4 });
}
