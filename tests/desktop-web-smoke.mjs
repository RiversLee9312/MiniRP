import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { rm } from "node:fs/promises";
import { join, resolve } from "node:path";
import { chromium } from "playwright";
import { verifyDesktopSettings } from "./desktop-web-smoke/settings.mjs";
import { verifyPresetEditor } from "./desktop-web-smoke/preset-editor.mjs";
import { verifyChatComposer } from "./desktop-web-smoke/chat-composer.mjs";
import { verifyEnsembleNavigation } from "./desktop-web-smoke/ensemble-navigation.mjs";
import { verifySubagentAndHistory } from "./desktop-web-smoke/subagents-and-history.mjs";
import {
  workspace,
  service,
  modelFailures,
  createPresetRequest,
  presetInterview,
  presetEdit,
  extendScrollReply,
  finishScrollReply,
  readiness,
} from "./desktop-web-smoke/fixture.mjs";

const program = resolve(process.argv[2] ?? ("artifacts/desktop/" + (process.platform === "win32" ? "win-x64/minirp.exe" : "linux-x64/minirp")));
const child = spawn(program, ["--web", "--no-open", workspace], {
  env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(workspace, "no-container") },
  stdio: ["ignore", "pipe", "pipe"],
});
const exit = once(child, "exit");
let browser;
try {
  const url = await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("The desktop host did not print its WebUI URL.")), 30000);
    let output = "";
    child.stdout.on("data", (data) => {
      output += data;
      const match = output.match(/MiniRP WebUI: (\S+)/);
      if (match) { clearTimeout(timer); resolve(match[1]); }
    });
    child.stderr.on("data", (data) => process.stderr.write(data.toString().replace(/\/connect\/[a-f0-9]+/g, "/connect/<redacted>")));
    child.once("exit", (code) => { clearTimeout(timer); reject(new Error("Desktop host exited with code " + code)); });
    child.once("error", (error) => { clearTimeout(timer); reject(error); });
  });
  assert.equal((await fetch(new URL(url).origin + "/api/settings")).status, 401);
  const launch = process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {};
  if (process.env.MINIRP_TEST_HEADED === "1") launch.headless = false;
  browser = await chromium.launch(launch);
  const context = await browser.newContext({ baseURL: new URL(url).origin, locale: "en-US", acceptDownloads: true });
  const page = await context.newPage();
  const errors = [];
  page.on("pageerror", (error) => errors.push(error.message));
  page.setDefaultTimeout(12000);
  await page.goto(url);
  const settings = await verifyDesktopSettings(page);
  const presetSession = await verifyPresetEditor(page, settings);
  const conversation = await verifyChatComposer(page, settings, presetSession);
  const ensemble = await verifyEnsembleNavigation(page, settings, presetSession, conversation);
  await verifySubagentAndHistory(page, settings, presetSession, conversation, ensemble);
  assert.deepEqual(modelFailures, []);
  assert.deepEqual(errors, []);
  console.log("Desktop WebUI verified, including title generation, long sidebar titles, native pickers, RTL, streaming and paged transcripts, LaTeX and the expanding composer.");
} finally {
  createPresetRequest.resolve();
  presetInterview.resolve();
  presetEdit.resolve();
  extendScrollReply.resolve();
  finishScrollReply.resolve();
  for (const gate of Object.values(readiness)) gate.resolve();
  await browser?.close();
  child.kill();
  await exit.catch(() => {});
  service.closeAllConnections();
  service.close();
  await rm(workspace, { recursive: true, force: true, maxRetries: 3 }).catch(() => {
    console.error("Could not remove the isolated desktop fixture.");
  });
}
