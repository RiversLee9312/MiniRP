import assert from "node:assert/strict";
import { mkdir, readFile } from "node:fs/promises";
import { join } from "node:path";
import {
  longProvider,
  longModel,
  longModelName,
  verifyTravel,
  service,
} from "./fixture.mjs";

export async function verifyDesktopSettings(page) {
  await page.getByRole("heading", { name: "No presets yet" }).waitFor();
  const appMark = page.locator(".app-mark");
  await appMark.waitFor();
  assert.equal(await appMark.locator('path[stroke="currentColor"]').count(), 1);
  assert.equal(await appMark.locator('path[fill="currentColor"]').count(), 1);
  assert.equal(await appMark.locator("circle").count(), 0);
  const favicon = await page.locator('link[rel="icon"][type="image/svg+xml"]').evaluate((link) => link.href);
  const faviconResponse = await page.request.get(favicon);
  assert.equal(faviconResponse.ok(), true);
  assert.match(await faviconResponse.text(), /<circle id="background"/);
  assert.equal(await page.locator("html").evaluate((root) => getComputedStyle(root).getPropertyValue("--primary").trim()), "#6750a4");
  await page.getByRole("button", { name: "Settings", exact: true }).click();
  const preferences = page.getByRole("dialog", { name: "Settings", exact: true });
  await verifyTravel(preferences, "transform", "top");
  const { icons } = JSON.parse(await readFile(new URL("../../assets/branding/material-symbols-source.json", import.meta.url)));
  assert.deepEqual(await page.evaluate(async (icons) => {
    const font = '20px "Material Symbols Rounded"';
    await document.fonts.load(font, icons.join(" "));
    const context = document.createElement("canvas").getContext("2d");
    context.font = font;
    return icons.filter((icon) => Math.abs(context.measureText(icon).width - 20) >= 1);
  }, icons), [], "Missing Material Symbols in the installed WebUI");
  assert.equal(await preferences.getByLabel("Language").count(), 0);
  await preferences.getByRole("button", { name: "Appearance and behavior" }).click();
  const behavior = page.getByRole("dialog", { name: "Appearance and behavior", exact: true });
  const themeChoice = behavior.getByRole("combobox", { name: "Appearance", exact: true });
  await themeChoice.waitFor();
  assert.equal(await behavior.getAttribute("data-page-direction"), "forward");
  assert.match(await behavior.locator(".settings-page").evaluate((pane) => getComputedStyle(pane).animationName), /page-in/);
  assert.deepEqual(await themeChoice.locator("option").evaluateAll((items) => items.map((node) => node.value)),
    ["system_default", "light", "dark"]);
  if (await page.evaluate(() => CSS.supports("appearance", "base-select"))) {
    await themeChoice.click();
    assert.equal(await themeChoice.evaluate((control) => control.matches(":open")), true);
    const picker = await themeChoice.evaluate((control) => ({
      arrow: getComputedStyle(control, "::picker-icon").content,
      padding: getComputedStyle(control).paddingInlineEnd,
      radius: getComputedStyle(control, "::picker(select)").borderTopLeftRadius,
      transition: getComputedStyle(control, "::picker(select)").transitionProperty,
      gutter: getComputedStyle(control.querySelector(".select-scroll")).scrollbarGutter,
      selected: getComputedStyle(control.selectedOptions[0]).backgroundColor,
      check: getComputedStyle(control.selectedOptions[0], "::checkmark").content,
      checkFont: getComputedStyle(control.selectedOptions[0], "::checkmark").fontFamily,
    }));
    assert.deepEqual([picker.arrow, picker.padding], ['"expand_more"', "10px"]);
    assert.ok(parseFloat(picker.radius) > 0);
    assert.match(picker.transition, /opacity.*display.*overlay/);
    assert.equal(picker.gutter, "stable");
    assert.notEqual(picker.selected, "rgba(0, 0, 0, 0)");
    assert.equal(picker.check, '"check"');
    assert.match(picker.checkFont, /Material Symbols Rounded/);
    await page.keyboard.press("Escape");
    await behavior.waitFor();
  }
  assert.equal(await behavior.getByRole("button", { name: "Background replies" }).count(), 0);
  await behavior.getByRole("button", { name: "Language", exact: true }).click();
  const language = page.getByRole("dialog", { name: "Language", exact: true }).getByRole("combobox", { name: "Language", exact: true });
  await language.waitFor();
  const coverage = JSON.parse(await readFile(new URL("../../apps/android/locale-coverage.json", import.meta.url)));
  const languages = await language.locator("option").evaluateAll(options => options.map(option => option.value));
  assert.deepEqual(languages.toSorted(), ["", "en", ...coverage.additional].toSorted());
  if (await page.evaluate(() => CSS.supports("appearance", "base-select"))) {
    await language.focus();
    await page.keyboard.press("Space");
    await page.waitForFunction(() => document.querySelector("select:open"));
    await page.keyboard.press("End");
    assert.equal(await language.evaluate((control) => control.matches(":open")), true);
    await page.keyboard.press("Escape");
  }
  await language.selectOption("ar");
  await page.locator("html[lang=ar][dir=rtl]").waitFor({ state: "attached" });
  await page.setViewportSize({ width: 420, height: 780 });
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
  assert.equal(await page.locator(".settings-modal").evaluate((dialog) => {
    const header = getComputedStyle(dialog.querySelector(".dialog-header"));
    const body = getComputedStyle(dialog.querySelector(".dialog-content"));
    return header.paddingInlineStart === body.paddingInlineStart &&
      parseFloat(header.paddingInlineEnd) === parseFloat(body.paddingInlineEnd) + parseFloat(body.marginInlineEnd);
  }), true);
  await page.locator("dialog select").first().selectOption("ur");
  await page.locator("html[lang=ur][dir=rtl]").waitFor({ state: "attached" });
  const importChat = page.locator(".import-options button.import-action").nth(1);
  assert.ok((await importChat.textContent()).endsWith("گفتگو درآمد کریں"));
  await page.locator("dialog select").first().selectOption("fa");
  await page.locator("html[lang=fa][dir=rtl]").waitFor({ state: "attached" });
  assert.ok((await importChat.textContent()).endsWith("وارد کردن گفت‌وگو"));
  await page.locator("dialog select").first().selectOption("bn");
  await page.locator("html[lang=bn][dir=ltr]").waitFor({ state: "attached" });
  assert.ok((await importChat.textContent()).endsWith("চ্যাট আমদানি করুন"));
  await page.locator("dialog select").first().selectOption("de");
  await page.locator("html[lang=de][dir=ltr]").waitFor({ state: "attached" });
  assert.ok((await importChat.textContent()).endsWith("Chat importieren"));
  await page.locator("dialog select").first().selectOption("en");
  await page.locator("html[lang=en][dir=ltr]").waitFor({ state: "attached" });
  await page.keyboard.press("Escape");
  await behavior.waitFor();
  assert.equal(await behavior.getAttribute("data-page-direction"), "back");
  assert.equal(await behavior.getByRole("button", { name: "Language", exact: true }).evaluate((element) => element === document.activeElement), true);
  await page.keyboard.press("Escape");
  await preferences.waitFor();
  const restored = preferences.getByRole("button", { name: "Appearance and behavior" });
  assert.equal(await restored.evaluate((element) => element === document.activeElement), true);
  await preferences.getByRole("button", { name: "Search and fetch APIs" }).click();
  const searchSettings = page.getByRole("dialog", { name: "Search and fetch APIs" });
  await searchSettings.waitFor();
  assert.equal(await searchSettings.locator("input[type=password]").count(), 0);
  const searchProvidersLink = searchSettings.getByRole("button", { name: "Providers", exact: true });
  await searchProvidersLink.click();
  const searchProviders = page.getByRole("dialog", { name: "Providers", exact: true });
  const keyFields = searchProviders.locator("input[type=password]");
  assert.equal(await keyFields.count(), 1);
  assert.equal(await searchProviders.getByRole("button", { name: "Save", exact: true }).isEnabled(), false);
  const choiceWidths = await searchProviders.getByRole("combobox").evaluateAll((controls) =>
    controls.map((element) => element.getBoundingClientRect().width));
  assert.ok(choiceWidths.every((width) => Math.abs(width - choiceWidths[0]) < 1));
  await searchProviders.getByLabel("Web search API").selectOption("tavily");
  assert.equal(await keyFields.count(), 2);
  await searchProviders.getByRole("button", { name: "Save", exact: true }).click();
  await searchSettings.getByLabel("Page fetching").selectOption("local");
  await searchProvidersLink.click();
  assert.equal(await searchProviders.getByLabel("Web search API").inputValue(), "tavily");
  assert.equal(await searchProviders.getByLabel("Page fetch API").count(), 0);
  assert.equal(await keyFields.count(), 1);
  await searchProviders.getByRole("button", { name: "Back", exact: true }).click();
  await searchSettings.getByRole("button", { name: "Back", exact: true }).click();
  await preferences.getByRole("button", { name: "Models and providers" }).click();
  const modelGroup = page.getByRole("dialog", { name: "Models and providers", exact: true });
  await modelGroup.getByRole("button", { name: "Models", exact: true }).click();
  const models = page.getByRole("dialog", { name: "Models", exact: true });
  assert.equal(await models.getByRole("button", { name: "Browser subagent", exact: true }).isVisible(), false);
  const agents = page.getByRole("dialog", { name: "Agents", exact: true });
  await models.getByRole("button", { name: "Back", exact: true }).click();
  await modelGroup.getByRole("button", { name: "Providers", exact: true }).click();
  const providers = page.getByRole("dialog", { name: "Providers" });
  await providers.getByRole("button", { name: "Add provider" }).click();
  const provider = page.getByRole("dialog", { name: "Add provider" });
  assert.equal(await provider.getByRole("button", { name: "Fetch models" }).isVisible(), false);
  await provider.getByLabel("Name", { exact: true }).fill(longProvider);
  await provider.locator("input[type=url]").fill("http://127.0.0.1:" + service.address().port);
  await provider.locator("input[type=password]").fill("fixture");
  await provider.getByText("Manage models", { exact: true }).click();
  await provider.getByRole("button", { name: "Fetch models" }).click();
  await provider.getByText("fixture-audio", { exact: true }).waitFor();
  await provider.getByRole("button", { name: "Save", exact: true }).click();
  await providers.getByRole("button", { name: /^Fixture provider/ }).waitFor();
  await providers.getByRole("button", { name: "Back", exact: true }).click();
  await modelGroup.getByRole("button", { name: "Models", exact: true }).click();
  const catalog = models.getByRole("region", { name: "Available models", exact: true });
  const providerChoice = catalog.getByRole("combobox", { name: "Provider", exact: true });
  await providerChoice.waitFor();
  if (await page.evaluate(() => CSS.supports("appearance", "base-select"))) {
    assert.equal(await providerChoice.evaluate((select) => {
      const label = select.querySelector("selectedcontent .select-label");
      return label && label.scrollWidth > label.clientWidth && getComputedStyle(label).textOverflow === "ellipsis";
    }), true);
    await providerChoice.click();
    const item = providerChoice.locator("option").filter({ hasText: longProvider });
    assert.equal(await item.locator(".select-label").evaluate((label) => {
      const style = getComputedStyle(label);
      return label.scrollWidth <= label.clientWidth + 1 && label.getBoundingClientRect().height > parseFloat(style.lineHeight);
    }), true);
    await page.keyboard.press("Escape");
  }
  await catalog.getByRole("searchbox", { name: "Search models" }).fill(longModel);
  const savedModel = catalog.getByRole("switch", { name: longModelName, exact: true });
  await savedModel.waitFor();
  assert.equal(await savedModel.isChecked(), true);
  await catalog.getByRole("button", { name: "Model settings · " + longModelName, exact: true }).click();
  const modelOptions = page.getByRole("dialog", { name: "Model settings", exact: true });
  await modelOptions.getByText("Model context window (32,768 tokens)", { exact: true }).waitFor();
  assert.equal(await modelOptions.locator('input[type="number"]').count(), 3);
  const window = modelOptions.getByRole("spinbutton", { name: "Context size", exact: true });
  const saveOptions = modelOptions.getByRole("button", { name: "Save", exact: true });
  assert.equal(await window.inputValue(), "");
  assert.equal(await window.getAttribute("max"), "32768");
  await window.fill("32769");
  await modelOptions.getByText("Enter 2,048–32,768 tokens.", { exact: true }).waitFor();
  assert.equal(await saveOptions.isEnabled(), false);
  await window.fill("28672");
  assert.equal(await saveOptions.isEnabled(), true);
  const limit = modelOptions.getByRole("spinbutton", { name: "Context window (%)", exact: true });
  const backgroundLimit = modelOptions.getByRole("spinbutton", { name: /Start in background/ });
  assert.equal(await limit.inputValue(), "80");
  assert.equal(await backgroundLimit.inputValue(), "70");
  await modelOptions.getByText("Enter 1 to 100", { exact: true }).waitFor();
  await modelOptions.getByText("Enter a percentage below the compaction threshold", { exact: true }).waitFor();
  assert.equal(await modelOptions.getByRole("combobox", { name: /Thinking effort/ }).inputValue(), "high");
  await backgroundLimit.fill("80");
  assert.equal(await modelOptions.getByRole("button", { name: "Save", exact: true }).isEnabled(), false);
  await backgroundLimit.fill("65");
  await modelOptions.getByRole("button", { name: "Save", exact: true }).click();
  await models.getByRole("button", { name: "Save", exact: true }).click();
  await modelGroup.getByRole("button", { name: "Back", exact: true }).click();
  await preferences.getByRole("button", { name: "Agents", exact: true }).click();
  await agents.getByText("Agent models", { exact: true }).click();
  assert.equal(await agents.getByRole("button", { name: "Browser subagent", exact: true }).count(), 0);
  assert.equal(await agents.getByRole("button", { name: "Title generation", exact: true }).count(), 0);
  const presetAgent = agents.getByRole("button", { name: "Preset", exact: true });
  await presetAgent.click();
  const assignment = page.getByRole("dialog", { name: "Preset", exact: true });
  const modelSearch = assignment.getByRole("searchbox", { name: "Search models" });
  await modelSearch.fill("not a fixture model");
  await assignment.getByText("No models", { exact: true }).waitFor();
  await modelSearch.fill(longModel);
  const candidate = assignment.getByRole("button", { name: new RegExp("^" + longModelName) });
  await candidate.click();
  await assignment.waitFor({ state: "hidden" });
  assert.equal(await presetAgent.locator(".model-assignment-value").textContent(), longModelName);
  for (const [label, modelId, otherId] of [
    ["Image description model", "fixture-vision", "fixture-audio"],
    ["Audio description model", "fixture-audio", "fixture-vision"],
  ]) {
    await agents.getByRole("button", { name: label, exact: true }).click();
    const dialog = page.getByRole("dialog", { name: label, exact: true });
    await dialog.getByRole("button", { name: "Off", exact: true, pressed: true }).waitFor();
    assert.equal(await dialog.getByRole("button", { name: new RegExp("^" + otherId) }).count(), 0);
    await dialog.getByRole("button", { name: new RegExp("^" + modelId) }).click();
    await dialog.waitFor({ state: "hidden" });
  }
  await agents.getByRole("button", { name: "Save", exact: true }).click();
  await preferences.waitFor();
  const savedAssignments = await (await page.request.get("/api/settings")).json();
  const savedProvider = savedAssignments.providers.find((item) => item.name === longProvider);
  assert.deepEqual(savedAssignments.agents.plugin.options, { compact_at_percent: 60 });
  assert.deepEqual(savedAssignments.agents.preset, { provider: savedProvider.id, model: longModel });
  assert.equal(savedAssignments.agents.browser, undefined);
  assert.equal(savedAssignments.agents.fetch, undefined);
  assert.equal(savedAssignments.agents.title, undefined);
  assert.deepEqual(savedAssignments.agents.image_description, { provider: savedProvider.id, model: "fixture-vision" });
  assert.deepEqual(savedAssignments.agents.audio_description, { provider: savedProvider.id, model: "fixture-audio" });
  assert.equal(savedProvider.model_options[longModel].context_window, 32768);
  assert.equal(savedProvider.model_options[longModel].context_window_override, 28672);
  assert.equal(savedProvider.model_options[longModel].background_compact_at_percent, 65);
  assert.deepEqual(savedProvider.model_options[longModel].effort_levels, ["high", "low"]);
  await preferences.getByRole("button", { name: "Agents", exact: true }).click();
  await agents.getByText("Agent models", { exact: true }).click();
  await agents.getByRole("button", { name: "Plugin subagent", exact: true }).click();
  await page.getByRole("dialog", { name: "Plugin subagent", exact: true })
    .getByRole("button", { name: "Use preset model", exact: true }).click();
  await presetAgent.click();
  const presetDialog = page.getByRole("dialog", { name: "Preset", exact: true });
  await presetDialog.getByRole("button", { name: new RegExp("^" + longModelName), pressed: true }).waitFor();
  await presetDialog.getByRole("button", { name: "Use chat model", exact: true }).click();
  await presetDialog.waitFor({ state: "hidden" });
  await agents.getByRole("button", { name: "Chat", exact: true }).click();
  const chatAssignment = page.getByRole("dialog", { name: "Chat", exact: true });
  await chatAssignment.getByRole("searchbox", { name: "Search models" }).fill(longModel);
  await chatAssignment.getByRole("button", { name: new RegExp("^" + longModelName) }).click();
  assert.equal(await agents.getByRole("button", { name: "Title generation", exact: true }).count(), 0);
  assert.equal((await (await page.request.get("/api/settings")).json()).agents.title, undefined);
  await agents.getByRole("button", { name: "World", exact: true }).click();
  await page.getByRole("dialog", { name: "World", exact: true }).getByRole("button", { name: /^fixture-model/ })
    .filter({ hasText: longProvider }).click();
  await agents.getByRole("button", { name: "Save", exact: true }).click();
  await preferences.waitFor();
  const finalAssignments = (await (await page.request.get("/api/settings")).json()).agents;
  assert.equal(finalAssignments.fetch, undefined);
  assert.equal(finalAssignments.browser, undefined);
  assert.equal(finalAssignments.title, undefined);
  assert.equal(finalAssignments.preset, undefined);
  assert.deepEqual(finalAssignments.env, { provider: savedProvider.id, model: "fixture-model" });
  await preferences.getByRole("button", { name: "Plugins", exact: true }).click();
  const plugins = page.getByRole("dialog", { name: "Plugins", exact: true });
  await plugins.getByRole("button", { name: /Built in/ }).first().click();
  const pluginDetails = page.locator("dialog.workspace-tools:modal").last();
  await pluginDetails.getByText("Built in", { exact: true }).waitFor();
  assert.equal(await pluginDetails.getByRole("button", { name: "Uninstall" }).count(), 0);
  assert.equal(await pluginDetails.getByRole("button", { name: "Providers", exact: true }).count(), 0);
  await pluginDetails.getByRole("button", { name: "Back", exact: true }).click();
  await plugins.getByRole("button", { name: "Back", exact: true }).click();
  await preferences.getByRole("button", { name: "About", exact: true }).click();
  const about = page.getByRole("dialog", { name: "About", exact: true });
  await about.locator("iframe").contentFrame().getByText("MiniRP", { exact: true }).waitFor();
  await about.locator("iframe").contentFrame().getByText(/WebUI · \d+\./).waitFor();
  const aboutLink = about.locator("iframe").contentFrame().getByText("GitHub", { exact: true });
  await aboutLink.waitFor();
  // Frame content can be located before its first height arrives and while
  // the parent dialog is still moving under the pointer.
  await about.locator('.open-ui-viewport[aria-busy="false"] iframe').waitFor();
  await about.evaluate(dialog => Promise.allSettled(dialog.getAnimations()
    .filter(animation => animation.effect.getComputedTiming().iterations !== Infinity)
    .map(animation => animation.finished)));
  if (process.env.MINIRP_VISUAL_CAPTURE) {
    await mkdir(process.env.MINIRP_VISUAL_CAPTURE, { recursive: true });
    await about.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-about-github.png"), animations: "disabled" });
  }
  const repository = "https://github.com/RiversLee9312/MiniRP";
  const card = about.locator("iframe").contentFrame();
  const version = (await card.getByText(/^WebUI · /).innerText()).split(" · ")[1];
  const sourceLink = card.getByText("FFmpeg and dependencies · Source code on GitHub Releases");
  for (const [link, url] of [[aboutLink, repository], [sourceLink, repository + "/releases/tag/v" + version]]) {
    await page.context().route(url, route => route.fulfill({ body: "Repository fixture" }));
    await link.scrollIntoViewIfNeeded();
    const [opened] = await Promise.all([
      page.context().waitForEvent("page", { timeout: 12000 }),
      link.click()
    ]).catch(error => { throw new Error("About link failed for " + url, { cause: error }); });
    await opened.waitForURL(url);
    await opened.close();
    await page.context().unroute(url);
  }
  await about.getByRole("button", { name: "Open source licenses" }).click();
  const licenses = page.getByRole("dialog", { name: "Open source licenses", exact: true });
  await licenses.getByRole("button", { name: "MiniRP", exact: true }).click();
  const projectLicense = page.getByRole("dialog", { name: "MiniRP", exact: true });
  await projectLicense.getByText("MIT License", { exact: false }).first().waitFor();
  await projectLicense.getByRole("button", { name: "Back", exact: true }).click();
  const licenseBody = licenses.locator(".dialog-content");
  assert.equal(await licenseBody.evaluate((body) => {
    const dialog = body.closest("dialog");
    const bounds = body.getBoundingClientRect();
    const container = dialog.getBoundingClientRect();
    const header = dialog.querySelector(".dialog-header").getBoundingClientRect();
    return body.scrollHeight > body.clientHeight && bounds.top >= header.bottom - 1 &&
      container.bottom - bounds.bottom >= 8;
  }), true);
  const licenseViewport = await licenseBody.elementHandle();
  const fadeAt = ({ body, top, bottom }) =>
    (parseFloat(body.style.getPropertyValue("--fade-start")) > 0) === top &&
      (parseFloat(body.style.getPropertyValue("--fade-end")) > 0) === bottom &&
      body.hasAttribute("data-scroll-overflow");
  await licenseBody.evaluate((body) => { body.scrollTop = 0; });
  await page.waitForFunction(fadeAt, { body: licenseViewport, top: false, bottom: true });
  await licenseBody.evaluate((body) => { body.scrollTop = (body.scrollHeight - body.clientHeight) / 2; });
  await page.waitForFunction(fadeAt, { body: licenseViewport, top: true, bottom: true });
  await licenseBody.evaluate((body) => { body.scrollTop = body.scrollHeight; });
  await page.waitForFunction(fadeAt, { body: licenseViewport, top: true, bottom: false });
  await licenseBody.evaluate((body) => { body.scrollTop = 0; });
  if (await page.evaluate(() => CSS.supports("selector(::-webkit-scrollbar)"))) {
    assert.equal(await licenseBody.evaluate((body) => getComputedStyle(body, "::-webkit-scrollbar-button").display), "none");
    await page.emulateMedia({ forcedColors: "active" });
    assert.equal(await licenseBody.evaluate((body) => getComputedStyle(body).scrollbarColor), "auto");
    assert.equal(await licenseBody.evaluate((body) => getComputedStyle(body).maskImage), "none");
    await page.emulateMedia({ forcedColors: "none" });
  }
  await licenseBody.hover();
  await page.mouse.wheel(0, 350);
  await page.waitForFunction(() => [...document.querySelectorAll("dialog:modal .dialog-content")].some((element) => element.scrollTop > 0));
  await licenses.getByRole("button", { name: "Back", exact: true }).waitFor();
  await licenses.getByRole("button", { name: "Back", exact: true }).click();
  await about.getByRole("button", { name: "Back", exact: true }).click();
  assert.equal(await preferences.getByRole("button", { name: "Close", exact: true }).evaluate(async (button) => {
    const dialog = button.closest("dialog");
    await Promise.allSettled(dialog.getAnimations().map((animation) => animation.finished));
    button.click();
    await new Promise(requestAnimationFrame);
    return dialog.isConnected && !dialog.open && dialog.inert &&
      dialog.getAnimations().some((animation) => animation.transitionProperty === "opacity");
  }), true);
  await page.locator("dialog.settings-modal").waitFor({ state: "detached" });
  const libraryToggle = page.locator(".toolbar button[aria-controls=library]");
  const drawer = page.locator(".sidebar");
  for (const dir of ["ltr", "rtl"]) {
    await page.locator("html").evaluate((element, dir) => { element.dir = dir; }, dir);
    await libraryToggle.click();
    await verifyTravel(drawer, "translate", dir === "rtl" ? "right" : "left",
      dir === "rtl" ? page.viewportSize().width : 0);
    assert.equal(await page.locator(".drawer-close").evaluate((element) => element === document.activeElement), true);
    await page.keyboard.press("Escape");
    await drawer.waitFor({ state: "hidden" });
    assert.equal(await libraryToggle.evaluate((element) => element === document.activeElement), true);
  }
  await page.locator("html").evaluate((element) => { element.dir = "ltr"; });
  await page.emulateMedia({ reducedMotion: "reduce" });
  const home = page.locator(".preset-home");
  assert.equal(await home.evaluate((element) => getComputedStyle(element).animationName), "none");
  assert.equal(await page.locator("main .composer").count(), 0);
  assert.equal(await page.locator("main").getByRole("button", { name: "Choose preset", exact: true }).count(), 0);
  await page.emulateMedia({ reducedMotion: "no-preference" });
  await page.setViewportSize({ width: 1200, height: 800 });

  return {
    preferences,
    behavior,
    themeChoice,
    libraryToggle,
    home,
  };
}
