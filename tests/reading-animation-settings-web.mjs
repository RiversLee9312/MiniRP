import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { join, resolve } from "node:path";
import { chromium } from "playwright";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

const workspace = await createSmokeWorkspace("minirp-reading-animation-");
const program = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const host = spawn(program, ["--web", "--no-open", workspace], {
  env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(workspace, "no-container") },
  stdio: ["ignore", "pipe", "pipe"],
});
const exited = once(host, "exit");
let browser;
try {
  const url = await new Promise((resolve, reject) => {
    let output = "";
    const timeout = setTimeout(() => reject(new Error("WebUI startup timed out")), 30000);
    host.stdout.on("data", chunk => {
      output += chunk;
      const match = output.match(/MiniRP WebUI: (\S+)/);
      if (match) { clearTimeout(timeout); resolve(match[1]); }
    });
    host.once("error", error => { clearTimeout(timeout); reject(error); });
    host.once("exit", code => { clearTimeout(timeout); reject(new Error("Host exited: " + code)); });
  });
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const page = await browser.newPage({ locale: "en-US", viewport: { width: 360, height: 640 } });
  await page.goto(url);
  const dialog = page.getByRole("dialog");
  const animation = dialog.getByRole("switch", { name: "Ensemble reading animation", exact: true });
  const speed = dialog.getByRole("slider", { name: "Reading speed", exact: true });
  const saved = () => page.evaluate(async () => (await (await fetch("/api/settings")).json()).preferences);
  const save = () => page.waitForResponse(response => response.url().endsWith("/api/preferences") && response.request().method() === "POST");

  async function openAppearance() {
    await page.getByRole("button", { name: "Settings", exact: true }).click();
    await dialog.getByRole("button", { name: "Appearance and behavior" }).click();
    await animation.waitFor();
  }

  await openAppearance();
  assert.equal(await animation.isChecked(), true);
  const speedSave = save();
  await speed.press("ArrowRight");
  assert.ok((await speedSave).ok());
  const selectedSpeed = Number(await speed.inputValue());
  assert.equal((await saved()).readingSpeed, selectedSpeed);

  const disableSave = save();
  await animation.uncheck();
  assert.ok((await disableSave).ok());
  await speed.waitFor({ state: "detached" });
  assert.equal((await saved()).ensembleReadingAnimation, false);

  await page.reload();
  await openAppearance();
  assert.equal(await animation.isChecked(), false);
  assert.equal(await speed.count(), 0);
  const enableSave = save();
  await animation.check();
  assert.ok((await enableSave).ok());
  assert.equal(Number(await speed.inputValue()), selectedSpeed);
  assert.equal((await saved()).ensembleReadingAnimation, true);
  console.log("Reading animation setting persists and restores the selected reading speed.");
} finally {
  await browser?.close();
  host.kill();
  await exited.catch(() => {});
}
