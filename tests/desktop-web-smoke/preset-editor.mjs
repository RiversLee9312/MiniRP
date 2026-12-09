import assert from "node:assert/strict";
import {
  longProvider,
  verifyTravel,
  createPresetRequest,
  presetInterview,
  presetEdit,
} from "./fixture.mjs";

export async function verifyPresetEditor(page, settings) {
  const { libraryToggle, home } = settings;
  const send = (op, args = {}) => page.request.post("/api/command", { data: { ...args, op } });
  const createButton = home.getByRole("button", { name: "Create preset", exact: true });
  const presetCreation = Promise.withResolvers();
  await page.route("**/api/command", async (route) => {
    const command = route.request().postDataJSON();
    if (command?.op === "create_preset") {
      presetCreation.resolve(command);
      await createPresetRequest.promise;
    }
    await route.continue();
  });
  await page.setViewportSize({ width: 400, height: 730 });
  await libraryToggle.click();
  await page.locator(".sidebar.visible").getByRole("button", { name: "Create preset", exact: true }).click();
  assert.deepEqual(await presetCreation.promise, { name: "Untitled preset", locale: "en", open: true, op: "create_preset" });
  await page.locator(".sidebar").waitFor({ state: "hidden" });
  assert.equal(await createButton.isEnabled(), false);
  assert.equal(await page.getByRole("textbox", { name: "Preset name" }).count(), 0);
  createPresetRequest.resolve();
  await page.getByRole("heading", { name: "Edit preset" }).waitFor();
  await page.locator(".sidebar").waitFor({ state: "hidden" });
  await page.unroute("**/api/command");
  await page.setViewportSize({ width: 1200, height: 800 });
  const message = page.getByRole("textbox", { name: "Message", exact: true });
  const presetBack = page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true });
  const presetStatus = page.locator(".preset-working");
  const stop = page.getByRole("button", { name: "Stop", exact: true });
  await stop.waitFor();
  assert.equal(await presetStatus.count(), 0);
  assert.equal(await presetBack.isEnabled(), false);
  assert.equal(await page.locator("#preset-select").count(), 0);
  // A separate visible window keeps the Run foreground-owned across navigation.
  async function reloadWithVisibleOwner() {
    const owner = await page.context().newPage();
    const visible = tab => tab.waitForResponse(response => response.url().endsWith("/api/command") &&
      response.request().postDataJSON()?.op === "agent_foreground" && response.request().postDataJSON().visible);
    try {
      await Promise.all([visible(owner), owner.goto(page.url())]);
      await Promise.all([visible(page), page.reload()]);
    } finally { await owner.close(); }
  }
  await reloadWithVisibleOwner();
  await stop.waitFor();
  assert.equal(await presetStatus.count(), 0);
  assert.equal(await presetBack.isEnabled(), false);
  presetInterview.resolve();
  await page.locator(".transcript").getByText("Choose the experience for this preset.", { exact: true }).waitFor();
  await stop.waitFor({ state: "hidden" });
  assert.equal(await presetBack.isEnabled(), false);
  await page.locator("#library").getByRole("heading", { name: "Choose preset", exact: true }).waitFor();
  await page.locator("#library").getByRole("searchbox", { name: "Search chats", exact: true }).waitFor({ state: "hidden" });
  await message.fill("Confirm this fixture preset.");
  await message.press("Enter");
  await page.locator(".transcript").getByText("The fixture preset is ready.", { exact: true }).waitFor();
  const calendarTrace = page.locator(".trace-step").filter({ has: page.getByText("Configure calendar", { exact: true }) });
  const calendarGroup = page.locator(".trace-group").filter({ has: calendarTrace });
  if (await calendarGroup.getAttribute("open") === null) await calendarGroup.locator(":scope > summary").click();
  if (await calendarTrace.getAttribute("open") === null) await calendarTrace.locator(":scope > summary").click();
  await calendarTrace.getByLabel("Arguments").scrollIntoViewIfNeeded();
  await calendarTrace.getByLabel("Arguments").frameLocator('iframe[src="/openui/tool.html"]')
    .getByText("Managed by a plugin", { exact: true }).waitFor();
  await calendarTrace.getByLabel("Result").scrollIntoViewIfNeeded();
  await calendarTrace.getByLabel("Result").frameLocator('iframe[src="/openui/tool.html"]')
    .getByText("Changes staged", { exact: true }).waitFor();
  await page.locator(".trace").getByText("Edit preset setting", { exact: true }).waitFor();
  const composerModels = page.locator(".composer .composer-models");
  assert.equal(await composerModels.count(), 0);
  await page.locator(".toolbar-actions").getByRole("button", { name: "Settings", exact: true }).click();
  const professionalSettings = page.getByRole("dialog", { name: "Settings", exact: true });
  await professionalSettings.getByRole("button", { name: "Appearance and behavior" }).click();
  const professionalMode = page.getByRole("switch", { name: "Professional mode" });
  await professionalMode.waitFor();
  await Promise.all([page.waitForResponse(response => new URL(response.url()).pathname === "/api/preferences" && response.ok()),
    professionalMode.check()]);
  await page.getByRole("dialog").getByRole("button", { name: "Close", exact: true }).click();
  const presetModel = composerModels.getByRole("button", { name: /^Preset · / });
  const pluginModel = composerModels.getByRole("button", { name: /^Plugin subagent · / });
  assert.equal(await presetModel.locator(".composer-model-label > small").textContent(), "Select model");
  assert.equal(await pluginModel.locator(".composer-model-label > small").textContent(), "Select model");
  await pluginModel.click();
  const pluginPicker = page.getByRole("dialog", { name: "Plugin subagent", exact: true });
  await verifyTravel(pluginPicker, "transform", "bottom", page.viewportSize().height);
  const pluginFixture = (checked) => pluginPicker.getByRole("radio", { checked })
    .filter({ has: page.getByText("fixture-model", { exact: true }) })
    .filter({ has: page.getByText(longProvider, { exact: true }) });
  await pluginPicker.getByRole("radio", { name: "Use preset model", checked: true }).waitFor();
  await pluginPicker.getByRole("searchbox", { name: "Search models" }).fill("fixture-model");
  await pluginFixture(false).click();
  await composerModels.getByRole("button", { name: "Plugin subagent · fixture-model · " + longProvider, exact: true }).waitFor();
  await pluginModel.click();
  await pluginFixture(true).waitFor();
  await pluginPicker.getByRole("radio", { name: "Use preset model" }).click();
  await composerModels.getByRole("button", { name: "Plugin subagent · Select model", exact: true }).waitFor();
  await presetBack.click();
  const homeTitle = home.getByRole("button", { name: "Fixture preset", exact: true });
  await homeTitle.click();
  await page.getByRole("heading", { name: "Edit preset" }).waitFor();
  await page.waitForFunction(() => document.querySelector(".main")?.getAnimations().some(
    item => item.id === "surface-frame" && item.playState === "running"));
  await presetBack.dispatchEvent("click");
  await homeTitle.waitFor();
  await homeTitle.click();
  await page.getByRole("heading", { name: "Edit preset" }).waitFor();
  await message.fill("Hold this preset edit.");
  await message.press("Enter");
  await stop.waitFor();
  assert.equal(await presetStatus.count(), 0);
  assert.equal(await presetBack.isEnabled(), false);
  assert.equal(await page.locator("#preset-select").isEnabled(), false);
  presetEdit.resolve();
  await page.locator(".transcript").getByText("The preset edit is complete.", { exact: true }).waitFor();
  await presetBack.click();
  await homeTitle.waitFor();

  return {
    send,
    message,
    presetBack,
    stop,
    reloadWithVisibleOwner,
    composerModels,
    homeTitle,
  };
}
