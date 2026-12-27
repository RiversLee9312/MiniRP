import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
import { createRoot } from "react-dom/client";
import { Plugins } from "./WorkspaceTools.jsx";
import { loadLanguage, setDocumentLocale, translator } from "./i18n.js";
import "./styles.css";
const root = createRoot(document.getElementById("app"));
window.show = async (locale, plugins) => {
  await loadLanguage(locale);
  setDocumentLocale(locale);
  root.render(<Plugins workspace={{ plugins, pluginSettings: [], presets: [], preset: "fixture" }}
    locale={locale} t={translator(locale)} close={() => root.render(null)} />);
};`;

const base = { id: "base", builtIn: true, enabled: true, name: "base", packageName: "minirp.base", permissions: [] };
const plugin = { id: "current", name: "Current fixture", packageName: "test.current", enabled: true,
  version: "2.0", permissions: ["http"], network: [{ type: "web", href: "https://fixture.invalid/" }] };
const legacy = { id: "legacy", name: "Old fixture", packageName: "test.legacy",
  enabled: false, compatibilityDisabled: true, signer: "0".repeat(64) };

await withWebFixture(fixture, async (page) => {
  const changes = [];
  await page.route("**/api/command", async route => {
    const command = route.request().postDataJSON();
    if (command.op !== "plugin_settings") changes.push(command);
    await route.fulfill({ json: { kind: "plugin_settings", items: [] } });
  });
  await page.waitForFunction(() => window.show);
  const show = (locale, entries) => page.evaluate(([locale, entries]) => window.show(locale, entries), [locale, entries]);
  await show("en", [base, plugin, legacy]);
  const settings = page.getByRole("dialog").first();
  await settings.getByRole("button", { name: /MiniRP.*Built in/ }).click();
  await settings.getByText(/Search uses your research settings/).waitFor();
  assert.equal(await settings.getByRole("switch").count(), 0);
  assert.equal(await settings.getByText(/api\.deepseek\.com/).count(), 0);
  await settings.getByRole("button", { name: "Back", exact: true }).click();

  await settings.getByRole("button", { name: /Current fixture/ }).click();
  const network = settings.getByRole("switch", { name: "Send network requests" });
  assert.equal(await network.isChecked(), true);
  await Promise.all([
    page.waitForResponse(response => response.request().postDataJSON()?.op === "plugin_permission"),
    network.click(),
  ]);
  assert.deepEqual(changes.at(-1), { id: "current", permission: "http", allowed: false, op: "plugin_permission" });
  await show("en", [base, { ...plugin, deniedPermissions: ["http"] }, legacy]);
  await settings.getByRole("switch", { name: "Send network requests", checked: false }).waitFor();
  await settings.getByRole("region", { name: "About" }).getByText("2.0", { exact: true }).waitFor();
  await settings.getByRole("button", { name: "Back", exact: true }).click();

  await page.setViewportSize({ width: 390, height: 720 });
  await show("ar", [base, legacy]);
  await settings.getByRole("button", { name: /Old fixture/ }).click();
  assert.equal(await settings.evaluate(element => getComputedStyle(element).direction), "rtl");
  assert.equal(await settings.getByRole("switch").count(), 0);
  assert.equal(await settings.evaluate(element => element.scrollWidth > element.clientWidth + 1), false);
  await show("zh-Hans", [base, legacy]);
  await settings.getByText("因兼容性停用", { exact: true }).waitFor();
  const remove = page.getByRole("button", { name: "卸载", exact: true });
  await remove.first().click();
  await Promise.all([
    page.waitForResponse(response => response.request().postDataJSON()?.op === "plugin_uninstall"),
    remove.last().click(),
  ]);
  assert.deepEqual(changes.at(-1), { id: "legacy", op: "plugin_uninstall" });
});
