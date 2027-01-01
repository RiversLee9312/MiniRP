import assert from "node:assert/strict";
import { createServer } from "node:http";
import { readFile } from "node:fs/promises";
import { extname, join, resolve } from "node:path";
import { chromium } from "playwright";

const assets = resolve(process.argv[2] ?? "apps/desktop-web/dist");
const readCatalog = async (relativePath) =>
  JSON.parse(await readFile(new URL(relativePath, import.meta.url), "utf8"));
const toolLabels = await readCatalog("../src/MiniRP.Core/ToolCardLabels.json");
const calendarMessages = await readCatalog("../apps/android/genui/date-picker-messages.json");
const toolProgram = `root = ToolFacts($rows, $status, $note, $more, $less)
$rows = []
$status = ""
$note = ""
$more = ""
$less = ""`;
const types = { ".css": "text/css", ".html": "text/html", ".js": "text/javascript" };
const server = createServer(async (request, response) => {
  const path = new URL(request.url, "http://fixture.invalid").pathname;
  if (!/^\/(?:openui|fonts)\/[\w.-]+$/.test(path)) return response.writeHead(404).end();
  try {
    response.setHeader("Content-Type", types[extname(path)] ?? "application/octet-stream");
    response.end(await readFile(join(assets, path)));
  } catch {
    response.writeHead(404).end();
  }
});
await new Promise((done) => server.listen(0, "127.0.0.1", done));
const origin = "http://127.0.0.1:" + server.address().port;
let browser;
try {
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const page = await browser.newPage({ viewport: { width: 375, height: 760 } });
  const messages = [];
  await page.exposeFunction("record", (type) => messages.push(type));
  await page.addInitScript(() => {
    window.MiniRPSurface = { postMessage: (message) => window.record(JSON.parse(message).type) };
    window.addEventListener("message", ({ data }) => {
      if (data?.minirp?.type) window.record(data.minirp.type);
    });
  });
  async function show(state) {
    messages.length = 0;
    await page.evaluate((input) => window.renderOpenUi(input), state);
  }
  await page.goto(origin + "/openui/tool.html");
  await page.waitForFunction(() => typeof window.renderOpenUi === "function");
  const toolLocales = Object.keys(toolLabels._more);
  const longValue = Array.from({ length: 12 }, (_, index) => `Observation ${index + 1}: Back at the station.`).join("\n");
  for (const [index, locale] of toolLocales.entries()) {
    const label = (key) => toolLabels[key]?.[locale];
    const rtl = /^(ar|fa|he|ug|ur)$/.test(locale);
    const managedState = {
      rows: [
        { label: label("query"), value: longValue },
        { label: label("url"), value: "https://example.org/observations", mono: true },
      ],
      status: label("_failed"), note: label("_no_arguments"), more: label("_more"), less: label("_less"),
    };
    assert(Object.values(managedState).every(Boolean), locale);
    assert(managedState.rows.every(({ label }) => label), locale);
    await show({ program: toolProgram, locale, rtl, managedState, managedRevision: index });
    const section = page.locator(".tool-facts");
    await section.locator("dt").first().filter({ hasText: managedState.rows[0].label }).waitFor();
    assert.equal(await section.locator("dt").last().textContent(), managedState.rows[1].label);
    assert.equal(await section.locator(".tool-facts-status").textContent(), managedState.status);
    assert.equal(await section.locator(".tool-facts-note").textContent(), managedState.note);
    assert.equal(await section.locator(".tool-fact-code").getAttribute("dir"), "auto");
    assert.equal(await page.locator("html").getAttribute("dir"), rtl ? "rtl" : "ltr");
    await section.locator(".tool-fact-more").filter({ hasText: managedState.more }).click();
    await section.locator(".tool-fact-less").filter({ hasText: managedState.less }).waitFor();
    assert.equal(await section.getByRole("region", { name: managedState.rows[0].label }).textContent(), longValue);
    assert(!messages.includes("error"), `ToolFacts (${locale}) sent an error`);
  }

  await page.goto(origin + "/openui/index.html");
  await page.waitForFunction(() => typeof window.renderOpenUi === "function");
  const program = 'root = Col([Text($title), Text($line), Button("Change", @Set($note, "Local selection")), Text($note)])\n$note = ""';
  await show({ program, locale: "en", managedRevision: 1,
    managedState: { title: "Station status", line: "Gate closed." } });
  await page.getByRole("button", { name: "Change" }).click();
  await page.getByText("Local selection").waitFor();
  await show({ program, locale: "zh-Hant", managedRevision: 1,
    managedState: { title: "值班狀態", line: "Gate closed." } });
  await page.getByText("值班狀態").waitFor();
  assert(await page.getByText("Gate closed.").isVisible());
  assert(await page.getByText("Local selection").isVisible());
  // Reproduce Chromium installations with reduced ICU data, as well as an older
  // WebView that exposes Intl.Locale without the CLDR week settings API.
  const calendarLocales = ["bo-CN", "km-KH", "lo-LA", "my-MM", "ne-NP", "pa-IN", "ug-CN"];
  await page.addInitScript((locales) => {
    const native = Intl.DateTimeFormat.supportedLocalesOf;
    Intl.DateTimeFormat.supportedLocalesOf = function (locale, options) {
      if (locale === "pa-IN") return [locale];
      return locales.includes(locale) ? [] : native.call(this, locale, options);
    };
    delete Intl.Locale.prototype.getWeekInfo;
    delete Intl.Locale.prototype.weekInfo;
  }, calendarLocales);
  for (const locale of calendarLocales) {
    const language = new Intl.Locale(locale).language;
    const rtl = language === "ug";
    const messages = calendarMessages[language];
    await page.reload();
    await page.waitForFunction(() => typeof window.renderOpenUi === "function");
    await show({ locale, rtl, expanded: true,
      program: 'root = Col([DatePicker($date, "", "2027-02-10", "2027-02-25"), Text($date)])\n$date = ""' });
    await page.getByRole("button", { name: messages.choose }).click();
    const calendar = page.locator(".card-date-calendar [lang]");
    const month = page.getByRole("combobox", { name: messages.month, exact: true });
    await month.waitFor();
    assert.equal(await calendar.getAttribute("lang"), locale);
    assert.equal(await calendar.getAttribute("dir"), rtl ? "rtl" : "ltr");
    const selected = new Date(2027, 1, 15);
    const weekday = new Date(2027, 1, ["bo", "ug"].includes(language) ? 15 : 14);
    const dateText = (date, options) => new Intl.DateTimeFormat(locale, { calendar: "gregory", ...options }).format(date);
    assert.equal(await calendar.locator("th").first().getAttribute("aria-label"), dateText(weekday, { weekday: "long" }));
    assert.equal(await month.locator("option:checked").textContent(), dateText(selected, { month: "long" }));
    assert(await calendar.locator('[data-day="2027-02-09"] button').isDisabled());
    await calendar.locator('[data-day="2027-02-15"] button').click();
    await page.getByText("2027-02-15", { exact: true }).waitFor();
    assert((await page.locator(".card-date-field > button").textContent()).includes(dateText(selected, { dateStyle: "medium" })));
  }
  console.log(`Tool cards in ${toolLocales.length} locales, interactive locale refresh, and ${calendarLocales.length} offline date pickers passed.`);
} finally {
  await browser?.close();
  await new Promise((done) => server.close(done));
}
