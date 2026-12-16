import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
  import { useId } from "react";
  import { createRoot } from "react-dom/client";
  import { ToolbarActions } from "./ActionMenu.jsx";
  import { WorkspaceConversation } from "./WorkspaceConversation.jsx";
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
  window.show = (mode, count = 4, hasMenu = false) => root.render(
    mode === "toolbar" ? <div className="toolbar-actions"><ToolbarActions actions={buttons.slice(0, count)}
      groups={hasMenu ? [[{ label: "Manage preset", icon: "edit", select: () => {} }]] : []} label="More" /></div>
    : mode === "editor" ? <Editor />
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
});
