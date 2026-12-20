import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
  import { useRef, useState } from "react";
  import { createRoot } from "react-dom/client";
  import { LoadingStatus } from "./LoadingStatus.jsx";
  import { Models } from "./ModelSettings.jsx";
  import { RoomLoading } from "./RoomLoading.jsx";
  import { translator } from "./i18n.js";
  import "./styles.css";

  const t = translator("en");
  const settings = { providers: [{ id: "fixture", name: "Fixture provider",
    protocol: "openai", url: "https://example.invalid", models: ["saved-model"] }], agents: {} };
  function Fixture() {
    const [mode, setMode] = useState("loading");
    const dirtyRef = useRef(false);
    window.show = setMode;
    return mode === "models" ? <Models page="models" settings={settings} t={t}
      dirtyRef={dirtyRef} submit={() => {}} cancel={() => {}} />
      : mode.startsWith("room") ? <RoomLoading t={t}
          loading={{ creating: true, progress: .42, messages: mode === "room" ? ["Preparing the room"] : mode === "room-rotating" ?
            ["Preparing the room", "Loading the scenery, arranging the characters, and preparing the history before the conversation starts."] : [] }}
          stop={() => { window.stopped = true; }} />
      : <LoadingStatus title="Loading" subtitle={mode === "progress-fallback" ? undefined : "Fixture"}
          progress={mode.startsWith("progress") ? .42 : undefined} />;
  }
  window.fetch = () => new Promise(resolve => {
    window.finishCatalog = items => resolve(Response.json({ items }));
  });
  createRoot(document.getElementById("app")).render(<Fixture />);
`;

await withWebFixture(fixture, async page => {
  const shape = page.locator(".loading-indicator path");
  await shape.waitFor();
  assert.equal((await page.locator(".loading-indicator").boundingBox()).width, 96);
  const initial = await shape.getAttribute("d");
  await page.waitForFunction(previous => document.querySelector(".loading-indicator path").getAttribute("d") !== previous, initial);
  assert.equal(await page.getByRole("progressbar").getAttribute("value"), null);
  await page.emulateMedia({ reducedMotion: "reduce" });
  await page.waitForTimeout(100);
  const reducedShape = await shape.getAttribute("d");
  const stationary = await shape.getAttribute("transform");
  await page.waitForTimeout(750);
  assert.equal(await shape.getAttribute("d"), reducedShape);
  assert.equal(await shape.getAttribute("transform"), stationary);
  await page.evaluate(() => window.show("progress"));
  await page.locator(".loading-arc").waitFor();
  assert.equal(await page.getByRole("progressbar").getAttribute("value"), "0.42");
  assert.equal(await page.locator(".loading-status-title").evaluate(node => node.tagName), "H2");
  assert.equal((await page.locator(".loading-progress").boundingBox()).width, 96);
  assert.equal(await page.locator(".loading-status-subtitle").textContent(), "Fixture");
  assert.equal(await page.getByText("42%", { exact: true }).count(), 0);
  await page.evaluate(() => window.show("progress-fallback"));
  await page.getByText("42%", { exact: true }).waitFor();
  assert.equal(await page.getByText("42%", { exact: true }).count(), 1);

  await page.evaluate(() => window.show("room"));
  const roomCaption = page.locator(".room-loading-modal .loading-status-subtitle");
  await roomCaption.waitFor();
  assert.equal(await roomCaption.locator(".loading-text").textContent(), "Preparing the room");
  assert.equal(await page.getByText("42%", { exact: true }).count(), 0);
  assert.equal(await roomCaption.locator(":scope > *").count(), 1);
  assert.equal(await page.getByRole("progressbar").getAttribute("value"), "0.42");
  const roomDialog = page.locator(".room-loading-modal");
  const stop = roomDialog.getByRole("button", { name: "Stop" });
  await stop.waitFor();
  assert.equal(await stop.evaluate(node => node.classList.contains("filled")), true);
  const dialogBounds = await roomDialog.boundingBox();
  const buttonBounds = await stop.boundingBox();
  const titleBounds = await roomDialog.locator(".loading-status-title").boundingBox();
  const captionBounds = await roomCaption.boundingBox();
  const center = rect => rect.x + rect.width / 2;
  assert.ok(Math.abs(center(dialogBounds) - center(buttonBounds)) <= 1);
  assert.ok(Math.abs(center(dialogBounds) - center(titleBounds)) <= 1);
  assert.ok(Math.abs(captionBounds.y - titleBounds.y - titleBounds.height - 8) <= 1);
  assert.ok(captionBounds.height < 30);
  assert.ok(buttonBounds.height >= 48);
  await page.evaluate(() => window.show("room-rotating"));
  await roomCaption.locator(".loading-copy-spacer").nth(1).waitFor({ state: "attached" });
  const initialButton = await stop.boundingBox();
  await roomCaption.locator(".loading-text").filter({ hasText: "Loading the scenery" }).waitFor();
  const rotatedButton = await stop.boundingBox();
  assert.ok(Math.abs(initialButton.y - rotatedButton.y) <= 1);
  await stop.click();
  assert.equal(await page.evaluate(() => window.stopped), true);
  await page.evaluate(() => window.show("room-empty"));
  await page.getByText("42%", { exact: true }).waitFor();

  await page.evaluate(() => window.show("models"));
  const loading = page.locator(".model-catalog-loading");
  await loading.waitFor();
  assert.equal(await loading.locator(".loading-status-title").evaluate(node => node.tagName), "P");
  assert.equal(await page.locator(".model-catalog-row").count(), 0);
  await page.waitForFunction(() => typeof window.finishCatalog === "function");
  await page.evaluate(() => window.finishCatalog([{ id: "old-model", name: "Old model" }]));
  await page.getByText("Old model", { exact: true }).waitFor();
  await page.getByText("saved-model", { exact: true }).waitFor();
  await page.evaluate(() => { window.finishCatalog = undefined; });
  await page.locator(".model-catalog-actions button").click();
  await loading.waitFor();
  assert.equal(await page.locator(".model-catalog-row").count(), 0);
  assert.equal(await page.locator(".model-catalog-actions input").isVisible(), true);
  assert.equal(await page.locator(".model-add input").isVisible(), true);
  await page.waitForFunction(() => typeof window.finishCatalog === "function");
  await page.evaluate(() => window.finishCatalog([{ id: "new-model", name: "New model" }]));
  await page.getByText("New model", { exact: true }).waitFor();
  assert.equal(await page.getByText("Old model", { exact: true }).count(), 0);
  assert.equal(await loading.count(), 0);

  await page.setViewportSize({ width: 360, height: 640 });
  await page.evaluate(() => { document.documentElement.dir = "rtl"; });
  await page.locator(".model-catalog-actions button").click();
  await loading.waitFor();
  const indicator = await loading.locator("svg").boundingBox();
  const body = await loading.locator(".loading-status-title").boundingBox();
  assert.equal(indicator.width, 64);
  assert.ok(indicator.y + indicator.height <= body.y);
  assert.ok(indicator.x >= 0 && indicator.x + indicator.width <= 360);
  assert.equal(await page.locator(".model-catalog-row").count(), 0);
});
