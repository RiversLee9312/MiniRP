import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { fileURLToPath } from "node:url";
import { once } from "node:events";
import { access, copyFile, mkdir, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { createSmokeWorkspace } from "./smoke-storage.mjs";
import { join, resolve } from "node:path";
import { chromium } from "playwright";

const repo = fileURLToPath(new URL("../", import.meta.url));
const [binary = join(repo, "artifacts/desktop/win-x64/minirp.exe"), fixture, asset = "still"] = process.argv.slice(2);
const root = await createSmokeWorkspace("minirp-wallpaper-");
const preset = "23924493-4bbb-46fa-b373-322eb980ebc1";
await mkdir(join(root, "presets"));
await mkdir(join(root, "plugins"));
const bundle = join(root, "plugins", "background-fixture.plugin");
if (fixture) {
  await copyFile(fixture, bundle);
} else {
  const source = join(root, "source");
  await mkdir(source);
  await copyFile(join(repo, "assets/branding/launcher.png"), join(source, "scene.png"));
  await writeFile(join(source, "index.js"), "");
  await writeFile(join(root, "source.json"), JSON.stringify({
    id: "background-fixture", name: "Wallpaper fixture", packageName: "test.appearance",
    apiVersion: 2, presetId: preset, entry: "index.js",
    assets: [{ id: "still", type: "file", path: "scene.png", mimeType: "image/png" }],
  }));
  const env = { ...process.env, MINIRP_SIGNING_PASSWORD: randomUUID() };
  const tool = join(repo, "sdk/MiniRP.Plugin.Tool");
  const cert = join(root, "fixture.pfx");
  for (const args of [["library", "import", "manifest", join(root, "source.json"), join(source, "manifest.library")], ["certificate", cert], ["pack", source, cert, bundle]])
    execFileSync("dotnet", ["run", "--project", tool, "--", ...args], { env, stdio: "pipe" });
}
await writeFile(join(root, "presets", preset + ".json"), JSON.stringify({
  name: "Wallpaper fixture", appearance: { background_url: "minirp://assets/test.appearance/" + asset },
}));
const model = createServer(async (request, response) => {
  const chunks = [];
  for await (const chunk of request) chunks.push(chunk);
  if (!request.url?.endsWith("/chat/completions")) {
    response.writeHead(404).end();
    return;
  }
  const body = JSON.parse(Buffer.concat(chunks).toString("utf8"));
  if (!body.stream) {
    response.writeHead(200, { "Content-Type": "application/json" });
    response.end(JSON.stringify({ choices: [{ message: { content: "Upgrade complete." }, finish_reason: "stop" }] }));
    return;
  }
  response.writeHead(200, { "Content-Type": "text/event-stream" });
  response.end("data: " + JSON.stringify({ choices: [{ index: 0, delta: { content: "Upgrade complete." }, finish_reason: "stop" }] }) +
    "\n\ndata: [DONE]\n\n");
});
await new Promise(resolve => model.listen(0, "127.0.0.1", resolve));
await writeFile(join(root, ".env"), [
  "DEEPSEEK_BASE_URL=http://127.0.0.1:" + model.address().port,
  "DEEPSEEK_API_KEY=fixture",
  "DEEPSEEK_MODEL=fixture-model",
].join("\n"));
const child = spawn(resolve(binary), [root, "--web", "--no-open"], { windowsHide: true, stdio: ["ignore", "pipe", "inherit"],
  env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(root, "no-container") } });
const exited = once(child, "exit");
const browser = await chromium.launch({ channel: process.env.MINIRP_TEST_BROWSER || "chrome" });
try {
  let output = "";
  for await (const data of child.stdout) {
    output += data;
    if (output.match(/MiniRP WebUI: (\S+)/)) break;
  }
  const page = await browser.newPage({ viewport: { width: 1360, height: 720 }, locale: "en-US" });
  let requests = 0;
  await page.route("**/api/asset?**", async route => {
    if (new URL(route.request().url()).searchParams.get("mode") === "background") {
      requests++;
      await new Promise(resolve => setTimeout(resolve, 300));
    }
    await route.continue().catch(() => {});
  });
  const pageErrors = [];
  page.on("pageerror", error => pageErrors.push(error.message));
  await page.addInitScript(() => {
    window.visibleWallpaper = () => [...document.querySelectorAll(".workspace-background:not([hidden])")].find(media =>
      getComputedStyle(media).visibility === "visible" &&
      (media.naturalWidth || media.videoWidth || (media.tagName === "CANVAS" && media.width > 0)));
    window.wallpaperGaps = 0;
    window.trackWallpaper = () => {
      if (document.querySelector('.main[data-background="true"]') && !window.visibleWallpaper()) window.wallpaperGaps++;
      requestAnimationFrame(window.trackWallpaper);
    };
  });
  await page.goto(output.match(/MiniRP WebUI: (\S+)/)[1]);
  let media = await page.waitForFunction(() => window.visibleWallpaper());
  const headingGlass = page.locator(".workspace-heading-glass");
  async function assertWallpaperToolbar() {
    await page.waitForFunction(() => {
      const toolbar = document.querySelector(".toolbar");
      const glass = document.querySelector(".workspace-heading-glass, .workspace-glass");
      const wallpaper = window.visibleWallpaper();
      if (!toolbar || !glass || !wallpaper || wallpaper.getBoundingClientRect().top > toolbar.getBoundingClientRect().top) return false;
      const style = getComputedStyle(glass);
      return glass.classList.contains("frosted-glass") && style.backdropFilter.includes("blur(20px)") &&
        glass.getBoundingClientRect().bottom > toolbar.getBoundingClientRect().bottom &&
        (glass.classList.contains("workspace-glass") || style.maskImage.startsWith("linear-gradient"));
    });
  }
  await assertWallpaperToolbar();
  await page.emulateMedia({ forcedColors: "active" });
  await headingGlass.waitFor({ state: "hidden" });
  await page.emulateMedia({ forcedColors: "none" });
  await page.evaluate(() => requestAnimationFrame(window.trackWallpaper));
  const originalRequests = requests;
  await page.getByRole("button", { name: "Wallpaper fixture", exact: true }).last().click();
  await page.getByRole("heading", { name: "Edit preset" }).waitFor();
  assert.equal(await page.evaluate(() => Boolean(window.visibleWallpaper())), false);
  assert.equal(await headingGlass.count(), 0);
  assert.equal(await page.locator(".workspace-glass").count(), 0);
  assert.ok(await media.evaluate(el => el.isConnected));
  await page.locator(".toolbar").getByRole("button", { name: "Back", exact: true }).click();
  await page.locator(".preset-home").waitFor();
  await page.waitForFunction(() => Boolean(window.visibleWallpaper()));
  assert.ok(await media.evaluate(el => el.isConnected));
  assert.equal(requests, originalRequests);

  // A legacy preset with a background requires the normal PresetAgent upgrade before chat selection.
  const upgrade = page.getByRole("button", { name: "Upgrade preset", exact: true });
  await upgrade.waitFor();
  await upgrade.click();
  await page.getByRole("heading", { name: "Edit preset" }).waitFor();
  const upgradeInput = page.locator(".composer textarea");
  await page.waitForFunction(() => document.querySelector(".composer textarea")?.value.includes("Upgrade this preset"));
  await page.locator(".composer .send-action").click();
  await page.locator(".transcript").getByText("Upgrade complete.", { exact: true }).waitFor();
  await page.locator(".composer .stop-action").waitFor({ state: "hidden" });
  await page.locator(".toolbar").getByRole("button", { name: "Back", exact: true }).click();
  await page.locator(".preset-home").waitFor();
  await page.waitForFunction(() => !document.querySelector(".preset-home")?.textContent.includes("Upgrade preset"));
  await page.waitForFunction(() => Boolean(window.visibleWallpaper()));
  media = await page.waitForFunction(() => window.visibleWallpaper());
  await access(join(root, "presets", preset + ".json"));
  await access(join(root, "presets", preset + ".library"));

  const chat = randomUUID();
  const chats = join(root, "conversations", preset);
  await mkdir(chats, { recursive: true });
  await writeFile(join(chats, chat + ".json"), JSON.stringify({
    id: chat, preset, name: "Wallpaper chat", messages: [], blocks: [],
  }));
  const command = new URL("/api/command", page.url()).href;
  assert.ok((await page.request.post(command, { data: { op: "select_chat", preset, id: chat } })).ok());
  await page.getByRole("heading", { name: "Wallpaper chat" }).waitFor();
  await assertWallpaperToolbar();
  await access(join(chats, chat + ".library"));
  await access(join(chats, chat, "migration", "room-v1.json"));
  await assert.rejects(access(join(chats, chat + ".json")));
  await page.locator(".toolbar").getByRole("button", { name: "More options" }).click();
  await page.getByRole("menuitem", { name: "World", exact: true }).click();
  await page.getByRole("heading", { name: "World", exact: true }).waitFor();
  assert.equal(await page.evaluate(() => Boolean(window.visibleWallpaper())), false);
  assert.equal(await page.locator(".workspace-glass").count(), 0);
  await page.locator(".toolbar").getByRole("button", { name: "Back", exact: true }).click();
  await page.waitForFunction(() => Boolean(window.visibleWallpaper()));
  assert.ok(await media.evaluate(el => el.isConnected));
  assert.equal(requests, originalRequests);

  // Reverse direction repeatedly before the replacement asset can download.
  for (const width of [600, 1150, 760, 1080, 600]) {
    await page.setViewportSize({ width, height: 920 });
    await page.waitForTimeout(65);
  }
  await page.waitForFunction(previous => !previous.isConnected && window.visibleWallpaper(), media);
  // Abandon live native asset streams while other consumers keep displaying them.
  await page.evaluate(async () => {
    const url = performance.getEntriesByType("resource").find(entry => entry.name.includes("mode=background")).name;
    for (let i = 0; i < 4; i++) {
      const controller = new AbortController();
      const response = await fetch(url, { signal: controller.signal });
      await response.body.getReader().read();
      controller.abort();
    }
  });
  await page.waitForFunction(() => getComputedStyle(document.querySelector(".app-layout")).getPropertyValue("--library-dock").trim() === "0");
  await page.locator(".toolbar [aria-controls=library]").click();
  await page.waitForFunction(() => {
    const width = document.querySelector("#library").getBoundingClientRect().width;
    return width > 322 && width < 350;
  });
  await page.waitForFunction(() => {
    const drawer = document.querySelector("#library");
    return Math.abs(drawer.getBoundingClientRect().left) < 0.1 && getComputedStyle(document.querySelector(".scrim")).opacity === "1";
  });
  await page.setViewportSize({ width: 1360, height: 720 });
  await page.waitForFunction(() => {
    const dock = Number(getComputedStyle(document.querySelector(".app-layout")).getPropertyValue("--library-dock"));
    const drawer = document.querySelector("#library").getBoundingClientRect();
    return dock > 0 && dock < 1 && drawer.top > 0 && drawer.top < 12 &&
      drawer.width > 326 && drawer.width < 350;
  });
  await page.waitForFunction(() => getComputedStyle(document.querySelector(".app-layout")).getPropertyValue("--library-dock").trim() === "1");
  await page.emulateMedia({ reducedMotion: "reduce" });
  await page.setViewportSize({ width: 600, height: 920 });
  assert.equal(await page.locator(".app-layout").evaluate(el => getComputedStyle(el).transitionDuration), "0s");
  assert.equal(await page.evaluate(() => window.wallpaperGaps), 0);
  assert.equal(await page.locator(".notice").count(), 0);
  assert.deepEqual(pageErrors, []);
  console.log("Wallpaper continuity, interrupted resizing, dock motion and reduced motion verified:", asset);
} finally {
  await browser.close();
  child.kill();
  await exited;
  model.closeAllConnections();
  await new Promise(resolve => model.close(resolve));
  await rm(root, { recursive: true, force: true, maxRetries: 10 });
}
