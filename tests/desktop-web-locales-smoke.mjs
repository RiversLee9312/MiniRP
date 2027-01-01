import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { chromium } from "playwright";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

const binary = resolve(process.argv[2] ?? ("artifacts/desktop/" +
  (process.platform === "win32" ? "win-x64/minirp.exe" : "linux-x64/minirp")));
const workspace = await createSmokeWorkspace("minirp-web-locales-");
const preset = randomUUID(), room = randomUUID(), trace = randomUUID(), assetTrace = randomUUID();
const fixtureTitle = "Language audit fixture";
const toolCatalog = JSON.parse(await readFile(new URL("../src/MiniRP.Core/AgentToolNames.json", import.meta.url), "utf8"));
const coverage = JSON.parse(await readFile(new URL("../apps/android/locale-coverage.json", import.meta.url), "utf8"));
const titles = toolCatalog.db_list.names;
assert.ok(titles.fr && titles.fr !== titles.en, "The native fixture needs a French title.");

await mkdir(join(workspace, "presets"));
await mkdir(join(workspace, "conversations", preset), { recursive: true });
await writeFile(join(workspace, "presets", `${preset}.json`), JSON.stringify({ id: preset, name: fixtureTitle }));
await writeFile(join(workspace, "conversations", preset, `${room}.json`), JSON.stringify({
  id: room, name: fixtureTitle, messages: [], blocks: [
    { id: randomUUID(), agent: "ChatAgent", kind: "user", content: "Check the fixture." },
    { id: trace, agent: "ChatAgent", tool: "db_list", arguments: "{}", result: '{"entries":[]}' },
    { id: randomUUID(), agent: "ChatAgent", content: "Fixture checked." },
    { id: randomUUID(), agent: "ChatAgent", kind: "user", content: "Check this image description." },
    { id: assetTrace, agent: "ChatAgent", tool: "viewImage", arguments: '{"url":"minirp://assets/fixture/sample"}', result: '{"name":"Sample"}' },
    { id: randomUUID(), agent: "ChatAgent", content: "Image checked." },
  ],
}));
await writeFile(join(workspace, ".minirp-desktop.json"), JSON.stringify({ preferences: {
  locale: "en", webSelection: { preset, chat: room, conversation: "" },
} }));

const host = spawn(binary, ["--web", "--no-open", workspace], {
  env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(workspace, "missing") },
  stdio: ["ignore", "pipe", "pipe"],
});
let browser;
try {
  const connect = await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("The packaged WebUI did not start.")), 30000);
    let output = "";
    host.stderr.resume();
    host.stdout.on("data", (chunk) => {
      output += chunk;
      const match = output.match(/MiniRP WebUI: (\S+)/);
      if (match) { clearTimeout(timer); resolve(match[1]); }
    });
    host.once("exit", (code) => { clearTimeout(timer); reject(new Error(`WebUI exited (${code}).`)); });
    host.once("error", (error) => { clearTimeout(timer); reject(error); });
  });
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const context = await browser.newContext({ baseURL: new URL(connect).origin, locale: "en", viewport: { width: 1100, height: 760 } });
  const french = await context.newPage();
  const traditional = await context.newPage();
  const uyghur = await context.newPage();
  for (const page of [french, traditional, uyghur]) {
    page.setDefaultTimeout(12000);
    await page.goto(connect);
    await page.getByRole("heading", { name: fixtureTitle, exact: true }).waitFor();
    await expectTrace(page, titles.en);
  }

  async function expectTrace(page, title) {
    const row = page.locator(`[data-trace-step="${trace}"] .trace-title`);
    await row.and(page.getByText(title, { exact: true })).waitFor();
  }

  function localeRequest(page, locale) {
    return page.waitForRequest(request => {
      if (request.method() !== "POST" || new URL(request.url()).pathname !== "/api/command") return false;
      const command = request.postDataJSON();
      return command?.op === "plugin_locale" && command.locale === locale;
    });
  }

  async function selectLocale(page, locale) {
    await page.getByRole("button", { name: "Settings", exact: true }).click();
    const settings = page.locator("dialog.settings-modal[open]");
    await settings.getByRole("button", { name: "Appearance and behavior", exact: true }).click();
    await settings.getByRole("button", { name: "Language", exact: true }).click();
    const updated = localeRequest(page, locale);
    const picker = settings.getByRole("combobox", { name: "Language", exact: true });
    const languages = await picker.locator("option").evaluateAll(options => options.filter(o => o.lang).map(o => o.value));
    assert.deepEqual(languages.toSorted(), ["en", ...coverage.additional].toSorted());
    await picker.selectOption(locale);
    await updated;
    await page.locator(`html[lang="${locale}"]`).waitFor({ state: "attached" });
    await settings.locator(".dialog-header button").last().click();
    await settings.waitFor({ state: "hidden" });
  }

  await selectLocale(french, "fr");
  await expectTrace(french, titles.fr);
  await expectTrace(traditional, titles.en);
  await french.waitForFunction(async () => (await fetch("/api/settings").then(response => response.json())).preferences.locale === "fr");
  await replay(traditional, "en", titles.en);
  await selectLocale(traditional, "zh-Hant");
  await expectTrace(traditional, titles["zh-hant"]);
  await expectTrace(french, titles.fr);
  await selectLocale(uyghur, "ug");
  assert.equal(await uyghur.locator("html").getAttribute("dir"), "rtl");
  const editor = uyghur.locator(".composer textarea");
  const direction = () => editor.evaluate(element => getComputedStyle(element).direction);
  assert.equal(await direction(), "rtl");
  await editor.fill("Aurora 7");
  assert.equal(await direction(), "ltr");
  await editor.clear();
  assert.equal(await direction(), "rtl");
  await expectTrace(uyghur, titles.ug);
  const asset = uyghur.locator(`[data-trace-step="${assetTrace}"]`);
  await asset.getByText("رەسىمنى كۆرۈش", { exact: true }).waitFor();
  await asset.locator(":scope > summary").click();
  const card = asset.getByTitle("ماتېرىيال تەپسىلاتى", { exact: true });
  await card.waitFor();
  await card.contentFrame().getByText("Sample", { exact: true }).waitFor();
  if (process.env.MINIRP_VISUAL_CAPTURE) {
    await card.evaluate(element => element.scrollIntoView({ block: "center", behavior: "instant" }));
    await uyghur.waitForFunction(() => {
      const result = document.querySelector('.open-ui[title="ماتېرىيال تەپسىلاتى"]');
      const composer = document.querySelector(".composer");
      return result.getBoundingClientRect().bottom <= composer.getBoundingClientRect().top;
    });
    await uyghur.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-uyghur-plugin-card.png"), animations: "disabled" });
  }

  async function replay(page, locale, title) {
    const resumed = localeRequest(page, locale);
    await page.reload();
    await page.locator(`html[lang="${locale}"]`).waitFor({ state: "attached" });
    await expectTrace(page, title);
    const client = (await resumed).headers()["x-minirp-client"];
    assert.ok(client, "A reloaded tab sends its locale with a client id.");
    return client;
  }

  const frenchClient = await replay(french, "fr", titles.fr);
  await expectTrace(traditional, titles["zh-hant"]);
  const traditionalClient = await replay(traditional, "zh-Hant", titles["zh-hant"]);
  const uyghurClient = await replay(uyghur, "ug", titles.ug);
  await expectTrace(french, titles.fr);
  assert.equal(new Set([frenchClient, traditionalClient, uyghurClient]).size, 3);

  async function resumeWithoutRun(page, client, expected) {
    const response = await page.request.post("/api/command", {
      headers: { "X-MiniRP-Client": client }, data: { op: "resume_run", agent: "chat", preset, chat: room },
    });
    assert.ok(response.ok());
    await page.getByRole("alert").getByText(expected, { exact: true }).waitFor();
  }
  await Promise.all([
    resumeWithoutRun(french, frenchClient, "Il n’y a aucune exécution interrompue à reprendre."),
    resumeWithoutRun(traditional, traditionalClient, "沒有可恢復的執行。"),
  ]);
  const failure = await french.request.post("/api/command", {
    headers: { "X-MiniRP-Client": frenchClient }, data: { op: "plugin_enabled", id: "missing-fixture", enabled: true },
  });
  assert.ok(failure.ok());
  await french.getByRole("alert").getByText(/MiniRP n’a pas pu terminer cette action\.\s+Unknown plugin\./).waitFor();
  console.log("Packaged Web tabs keep independent native trace and error languages across settings changes and replay.");
} finally {
  await browser?.close();
  if (host.exitCode === null && host.signalCode === null) {
    const stopped = once(host, "exit");
    host.kill();
    await stopped;
  }
}
