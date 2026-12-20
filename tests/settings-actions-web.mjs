import assert from "node:assert/strict";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
  import { useId, useRef } from "react";
  import { createRoot } from "react-dom/client";
  import { ToolbarActions } from "./ActionMenu.jsx";
  import { ComposerModelPickers, Models } from "./ModelSettings.jsx";
  import { WorkspaceConversation } from "./WorkspaceConversation.jsx";
  import { Plugins } from "./WorkspaceTools.jsx";
  import { Modal, SaveBar } from "./ui.jsx";
  import { translator } from "./i18n.js";
  import "./styles.css";

  const root = createRoot(document.getElementById("app"));
  const t = translator("en");
  const buttons = ["Pause", "History", "Activity", "Settings", "Export"].map((label, index) => ({
    label, icon: "settings", select: () => {}, primary: index > 1,
  }));
  function Editor() {
    const form = useId();
    return <Modal t={t} title="Editor" close={() => window.show("toolbar")}>
      <form id={form} className="stack" onSubmit={event => { event.preventDefault(); window.saved = true; }}>
        {Array.from({ length: 24 }, (_, index) => <label key={index}>Field {index}<input /></label>)}
        <SaveBar t={t} form={form} cancel={() => window.show("toolbar")} />
      </form>
    </Modal>;
  }
  const modelSettings = { agents: {}, model_assignment_mode: "tiers", providers: [{
    id: "fixture", name: "Fixture provider", models: ["fixture-model", "long-model-".repeat(12)]
  }] };
  function AgentSettings() {
    const dirty = useRef(false);
    return <Modal t={t} title="Agents" className="settings-modal" close={() => window.show("toolbar")}>
      <Models page="agents" settings={modelSettings} t={t} dirtyRef={dirty} submit={() => {}}
        cancel={() => window.show("toolbar")} />
    </Modal>;
  }
  const pluginWorkspace = {
    preset: "fixture", pluginSettings: [], plugins: [{ id: "fixture", name: "Fixture plugin",
      packageName: "example.fixture", enabled: true, scope: { mode: "global", presets: [] } }],
    presets: [{ id: "fixture", name: "Fixture preset" }, { id: "long", name: "Long preset name ".repeat(30) }]
  };
  window.show = (mode, count = 4, hasMenu = false) => root.render(
    mode === "toolbar" ? <div className="toolbar-actions"><ToolbarActions actions={buttons.slice(0, count)}
      groups={hasMenu ? [[{ label: "Manage preset", icon: "edit", select: () => {} }]] : []} label="More" /></div>
    : mode === "editor" ? <Editor />
    : mode === "agents" ? <AgentSettings />
    : mode === "composer-models" ? <ComposerModelPickers role="chat" settings={modelSettings}
      t={t} select={() => {}} manage={() => {}} />
    : mode === "plugins" ? <Plugins workspace={pluginWorkspace} locale="en" t={t} close={() => window.show("toolbar")} />
    : <WorkspaceConversation home connected preset="fixture" config={{ name: "Fixture preset" }}
      workspace={{ presetUpgrade: mode === "legacy-preset", pluginUpgrade: true }}
      transcript={{}} t={t} openHomePreset={() => {}} upgradePreset={() => {}} />
  );
  window.show("toolbar");
`;

await withWebFixture(fixture, async page => {
  const show = (...args) => page.evaluate(args => window.show(...args), args);
  const toolbar = page.locator(".toolbar-actions > button");
  const more = page.getByRole("button", { name: "More", exact: true });
  await toolbar.nth(3).waitFor();
  assert.equal(await toolbar.count(), 4);
  assert.equal(await more.count(), 0);
  await show("toolbar", 5, true);
  await more.click();
  assert.equal(await toolbar.count(), 4);
  await page.getByRole("menuitem", { name: "Pause", exact: true }).waitFor();
  await page.getByRole("menuitem", { name: "Manage preset", exact: true }).waitFor();
  await show("legacy-preset");
  const upgrade = page.getByRole("button", { name: "Upgrade preset", exact: true });
  await upgrade.waitFor();
  await show("verified-preset");
  await upgrade.waitFor({ state: "detached" });
  await page.getByRole("button", { name: "Fixture preset", exact: true }).waitFor();

  for (const [width, height, dir] of [[360, 640, "ltr"], [640, 340, "rtl"]]) {
    await page.setViewportSize({ width, height });
    await page.evaluate(dir => { document.documentElement.dir = dir; }, dir);
    await show("editor");
    const dialog = page.getByRole("dialog", { name: "Editor" });
    const save = dialog.getByRole("button", { name: "Save", exact: true });
    const cancel = dialog.getByRole("button", { name: "Cancel", exact: true });
    await save.waitFor();
    await dialog.evaluate(node => Promise.allSettled(node.getAnimations().map(animation => animation.finished)));
    assert.ok(await dialog.evaluate(node => {
      const content = node.querySelector(".dialog-content");
      const footer = node.querySelector(".dialog-footer");
      const before = footer.getBoundingClientRect().bottom;
      content.scrollTop = content.scrollHeight;
      return content.scrollTop > 0 && Math.abs(before - footer.getBoundingClientRect().bottom) < 1 &&
        Math.abs(before - node.getBoundingClientRect().bottom) < 1;
    }));
    await save.click();
    assert.equal(await page.evaluate(() => window.saved), true);
    await cancel.click();
    await dialog.waitFor({ state: "detached" });
  }

  await page.route("**/api/command", route => route.fulfill({ json: {} }));
  const capture = process.env.MINIRP_VISUAL_CAPTURE;
  if (capture) await mkdir(capture, { recursive: true });
  const screenshot = async name => {
    if (capture) await page.screenshot({ path: join(capture, name + ".png"), animations: "disabled" });
  };
  const checkChoices = async picker => {
    const options = await picker.locator(".model-choice").evaluateAll(rows => {
      const panel = rows[0].closest("dialog");
      return rows.map(row => {
        const style = getComputedStyle(row);
        return {
          selected: row.matches('[aria-pressed="true"], [aria-checked="true"]'),
          background: style.backgroundColor,
          panel: getComputedStyle(panel).backgroundColor,
          top: style.borderTopLeftRadius,
          bottom: style.borderBottomLeftRadius,
        };
      });
    });
    assert.deepEqual(options.map(option => option.selected), [true, false, false]);
    assert.ok(options.every(option => option.background !== option.panel),
      "Every model option must have a visible container");
    assert.equal(options[0].top, "16px");
    assert.equal(options[1].top, "4px");
    assert.equal(options[1].bottom, "4px");
    assert.equal(options[2].bottom, "16px");
    assert.notEqual(options[0].background, options[1].background);
  };
  for (const [width, font, dir, theme] of [[320, 200, "ltr", "light"], [320, 200, "rtl", "dark"], [1280, 100, "ltr", "light"]]) {
    await page.setViewportSize({ width, height: 844 });
    await page.evaluate(({ font, dir, theme }) => {
      document.documentElement.style.fontSize = font + "%";
      document.documentElement.dir = dir;
      document.documentElement.dataset.theme = theme;
    }, { font, dir, theme });
    const suffix = `${width}-${dir}`;
    await show("agents");
    await page.getByRole("button", { name: "Primary agents", exact: true }).click();
    const picker = page.getByRole("dialog", { name: "Primary agents", exact: true });
    await picker.waitFor();
    await picker.evaluate(node => Promise.allSettled(node.getAnimations().map(animation => animation.finished)));
    const search = picker.getByRole("searchbox", { name: "Search models" });
    await search.focus();
    assert.ok(await picker.evaluate(node => {
      const dialog = node.getBoundingClientRect();
      const focus = node.querySelector("input[type=search]").getBoundingClientRect();
      const list = node.querySelector(".model-results").getBoundingClientRect();
      return [focus, list].every(rect => rect.left >= dialog.left + 8 && rect.right <= dialog.right - 8);
    }), "The assignment search and results must have room for the focus outline and dialog insets");
    await checkChoices(picker);
    await screenshot("agent-model-picker-" + suffix);
    await search.fill("fixture-model");
    await picker.getByRole("button", { name: /fixture-model/ }).click();
    await picker.waitFor({ state: "detached" });
    await page.getByRole("dialog", { name: "Agents", exact: true }).getByRole("button", { name: "Close", exact: true }).click();

    await show("composer-models");
    await page.getByRole("button", { name: /^Chat · / }).click();
    const sheet = page.getByRole("dialog", { name: "Chat", exact: true });
    await sheet.waitFor();
    await sheet.evaluate(node => Promise.allSettled(node.getAnimations().map(animation => animation.finished)));
    await checkChoices(sheet);
    await screenshot("composer-model-picker-" + suffix);
    await sheet.getByRole("radio", { name: /fixture-model/ }).click();
    await sheet.waitFor({ state: "detached" });

    await show("plugins");
    await page.getByRole("button", { name: /Fixture plugin/ }).click();
    const plugin = page.getByRole("dialog", { name: "Fixture plugin", exact: true });
    await plugin.waitFor();
    const identity = plugin.locator(".workspace-plugin-identity");
    await identity.waitFor();
    assert.equal(await identity.locator("small").evaluate(node => {
      const range = document.createRange();
      range.selectNodeContents(node.querySelector("bdi"));
      return range.getClientRects().length;
    }), 1, "A short package name must fit on one line beside the enabled setting");
    await screenshot("plugin-identity-" + suffix);
    await plugin.getByRole("button", { name: /Preset scope/ }).click();
    const scope = page.getByRole("dialog", { name: "Preset scope", exact: true });
    await scope.getByText("Selected presets only", { exact: true }).click();
    const longPreset = scope.locator(".workspace-plugin-group label").last();
    await longPreset.waitFor();
    await longPreset.evaluate(node => node.scrollIntoView({ block: "start", behavior: "instant" }));
    assert.ok(await longPreset.evaluate(node => {
      const control = node.querySelector("input").getBoundingClientRect();
      const range = document.createRange();
      range.selectNodeContents(node.querySelector("span"));
      const firstLine = range.getClientRects()[0];
      return Math.abs((control.top + control.bottom) / 2 - (firstLine.top + firstLine.bottom) / 2) <= 6;
    }), "Long preset names must keep the checkbox near the first line");
    await longPreset.getByRole("checkbox").check();
    assert.ok(await longPreset.getByRole("checkbox").isChecked());
    await screenshot("plugin-long-preset-" + suffix);
    await scope.getByRole("button", { name: "Cancel", exact: true }).click();
    await plugin.getByRole("button", { name: "Close", exact: true }).click();
  }
});
