import { catalog, codeCall } from "./code-mode-fixture.mjs";
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { createSmokeWorkspace } from "./smoke-storage.mjs";
import { join, resolve } from "node:path";
import { chromium } from "playwright";

const program = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const [preset, room, scene, working, missing, replacement] = Array.from({ length: 6 }, randomUUID);
const participants = [{ id: "ada", name: "向导" }, { id: "bryn", name: "测试员" }, { id: "cedar", name: "记录员" }];
const sceneName = "中央测试大厅";
const prompt = "Update the lookout's avatar.";
const chatPrompt = "Check the equipment.";
const assetUrl = id => "minirp://assets/minirp.attachments/" + id;
const avatarUpdate = "update-avatar";
const png = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAABgAAAAYCAIAAABvFaqvAAAAb0lEQVR42mMUyUxhoAZgYqASoJpBLHjkDlj/QRNxOMpCmkGYRiCLYzWOiXhT8CtgItUUXMqYyDAFq2IaRD9JzsHUMvgS5IgwCE8+wgWQtdDGayQ5Ck0xE/EFBX5lTMQoIkYBCx6lVCjYyAiywZcgAaKYJiJb2LsjAAAAAElFTkSuQmCC",
  "base64",
);
const workspace = await createSmokeWorkspace("minirp-avatars-");
let writeCalls = 0;
let modelError;
let finishChat;
const holdChat = new Promise(resolve => { finishChat = resolve; });
const model = createServer(async (request, response) => {
  try {
    const chunks = [];
    for await (const chunk of request) chunks.push(chunk);
    const body = JSON.parse(Buffer.concat(chunks));
    const latest = body.messages.at(-1);
    const active = catalog(body);
    const tools = Object.values(active).flat();
    let delta = { content: "" };
    if (tools.includes("roomProgress")) {
      delta = codeCall(active, "roomProgress", { percent: 100 }, "avatar-demo-ready");
    } else if (Object.hasOwn(active, "PresetEditing")) {
      if (latest.role === "tool" && latest.tool_call_id === avatarUpdate) {
        assert.deepEqual(JSON.parse(latest.content), { committed: true });
        delta = { content: "Avatar updated." };
      }
      else {
        assert.match(JSON.stringify(latest), /Update the lookout/);
        assert.ok(!tools.includes("getContainer"));
        assert.ok(!tools.includes("set_character_avatar"));
        writeCalls++;
        const code = [
          'const fs = api.ContainerFS;',
          'const container = await api.Storage.getContainerAssetURL("preset", {});',
          'const file = await fs.getFile(container, "preset.library");',
          'const url = await fs.open(file, ["read","write"]);',
          'try {',
          '  await using db = await api.Library.modify(url);',
          '  const root = Selector.where(Selector.key().eq("root")).select(db.tables.preset);',
          '  const [doc] = await root.result();',
          '  doc.appearance.character_avatars.bryn = ' + JSON.stringify({ type: "asset", href: assetUrl(replacement) }) + ';',
          '  await Transform.set(Selector.value(), doc).apply(root); await db.finish();',
          '  if (db.diagnostic) throw Error(db.diagnostic);',
          '  return {committed: true};',
          '} finally { await fs.close(url); }',
        ].join("\n");
        delta = { tool_calls: [{ index: 0, id: avatarUpdate, type: "function",
          function: { name: "exec", arguments: JSON.stringify({ code }) } }] };
      }
    } else if (JSON.stringify(latest).includes(chatPrompt)) {
      await holdChat;
    }
    response.writeHead(200, { "Content-Type": "text/event-stream" });
    response.end("data: " + JSON.stringify({ choices: [{ delta }] }) + "\n\ndata: [DONE]\n\n");
  } catch (error) {
    modelError = error;
    response.writeHead(500).end();
  }
});

let host, closed, browser, page;
try {
  model.listen(0, "127.0.0.1");
  await once(model, "listening");
  await mkdir(join(workspace, "presets"), { recursive: true });
  await mkdir(join(workspace, "conversations", preset), { recursive: true });
  await mkdir(join(workspace, "attachments"), { recursive: true });
  for (const id of [working, replacement]) await writeFile(join(workspace, "attachments", id), png);
  const groups = [{ id: "places", name: "Locations", singleThreaded: false }];
  const chats = [{ id: scene, name: sceneName, group: "places", members: participants.map(person => person.id) }];
  await writeFile(join(workspace, "presets", preset + ".json"), JSON.stringify({
    id: preset, name: "Avatar fixture", chat_mode: "ensemble", ensemble: { agents: participants, groups, chats },
    appearance: { character_avatars: {
      ada: { id: working, mime: "image/png" }, bryn: { id: missing, mime: "image/png" },
    } },
  }));
  await writeFile(join(workspace, "conversations", preset, room + ".json"), JSON.stringify({
    id: room, name: "Avatar fixture room", mode: "ensemble", messages: [], blocks: [],
    ensemble: {
      agents: participants, groups, opened_characters: participants.map(person => person.id),
      chats: chats.map(chat => ({ ...chat, members: Object.fromEntries(chat.members.map(id => [id, {}])),
        messages: [], blocks: [] })),
    },
  }));
  await writeFile(join(workspace, ".env"), [
    "DEEPSEEK_BASE_URL=http://127.0.0.1:" + model.address().port,
    "DEEPSEEK_API_KEY=fixture", "DEEPSEEK_MODEL=fixture",
  ].join("\n"));
  host = spawn(program, ["--web", "--no-open", workspace], {
    env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(workspace, "container-unavailable") },
    stdio: ["ignore", "pipe", "pipe"],
  });
  closed = once(host, "exit");
  const url = await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error("Desktop host startup timed out.")), 20000);
    let stdout = "";
    host.stdout.on("data", chunk => {
      stdout += chunk;
      const match = stdout.match(/MiniRP WebUI: (\S+)/);
      if (match) { clearTimeout(timer); resolve(match[1]); }
    });
    host.stderr.resume();
    host.once("error", error => { clearTimeout(timer); reject(error); });
    host.once("exit", code => { clearTimeout(timer); reject(new Error("Desktop host exited with code " + code)); });
  });
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  page = await browser.newPage({ baseURL: new URL(url).origin, locale: "en-US", colorScheme: "dark",
    viewport: { width: 920, height: 700 } });
  page.setDefaultTimeout(12000);
  await page.goto(url);
  const send = async (op, args) => {
    const result = await page.request.post("/api/command", { data: { op, ...args } });
    assert.ok(result.ok(), op);
  };
  await page.getByRole("button", { name: "Avatar fixture", exact: true }).first().waitFor();
  if (await page.getByRole("heading", { name: "Avatar fixture room", exact: true }).count() === 0)
    await page.getByRole("button", { name: "Avatar fixture room", exact: true }).click();
  const scenes = page.locator(".ensemble-overview");
  const bubble = page.locator(".ensemble-footer .room-thinking-bubble");
  const tiles = scenes.locator(".room-thinking-avatar");
  const sceneTile = scenes.getByRole("button", { name: new RegExp(sceneName) });
  await sceneTile.waitFor();
  const more = page.locator(".toolbar-actions").getByRole("button", { name: "More options", exact: true });
  const edit = page.locator(".toolbar-actions").getByRole("menuitem", { name: "Chat settings", exact: true });
  const scenePicture = page.locator('.ensemble-bar [aria-pressed="true"] .chat-avatar');
  const editor = page.getByRole("dialog", { name: "Chat settings", exact: true });
  const nameInput = editor.getByRole("textbox", { name: "Chat name" });
  const profilePicture = editor.locator(".chat-profile-picture .chat-avatar");
  const renamedScene = sceneName + " 2";
  async function openPictureEditor() {
    assert.equal(await page.locator(".toolbar .chat-avatar").count(), 0);
    if (!await edit.isVisible()) await more.click();
    assert.equal(await edit.getAttribute("aria-haspopup"), "dialog");
    assert.equal(await edit.locator(".symbol").textContent(), "image");
    await edit.click();
    await editor.waitFor();
  }
  async function choosePicture(reset) {
    if (reset) {
      await editor.getByRole("button", { name: /Restore default/ }).click();
      return;
    }
    const picker = editor.locator('input[type="file"]');
    await picker.setInputFiles({ name: "invalid.png", mimeType: "image/png", buffer: Buffer.from("broken") });
    await editor.getByRole("alert").waitFor();
    await editor.locator('form[aria-busy="false"]').waitFor();
    assert.ok(await editor.getByRole("button", { name: "Save", exact: true }).isDisabled());
    await picker.setInputFiles({ name: "chat.png", mimeType: "image/png", buffer: png });
    await editor.locator(".chat-avatar img").waitFor();
  }
  async function waitPicture(target) {
    const image = target.locator("img");
    await image.waitFor();
    await image.evaluate(img => img.decode());
    assert.equal(await image.evaluate(img => img.naturalWidth), 24);
  }
  async function closeEditor() {
    await editor.getByRole("button", { name: "Close", exact: true }).click();
    await editor.waitFor({ state: "detached" });
  }
  async function editRoomPicture(reset = false) {
    await openPictureEditor();
    if (!reset) {
      assert.equal(await nameInput.inputValue(), "Avatar fixture room");
      assert.equal(await profilePicture.locator("img").count(), 0);
      assert.equal(await profilePicture.textContent(), "A");
    }
    await choosePicture(reset);
    await editor.getByRole("button", { name: "Save", exact: true }).click();
    await editor.waitFor({ state: "detached" });
    await openPictureEditor();
    if (reset) {
      await profilePicture.filter({ hasText: "A" }).waitFor();
      assert.equal(await profilePicture.locator("img").count(), 0);
      await closeEditor();
      return "";
    }
    await waitPicture(profilePicture);
    const src = await profilePicture.locator("img").getAttribute("src");
    await closeEditor();
    return src;
  }
  async function editScenePicture(reset = false, initial = "中") {
    await openPictureEditor();
    if (!reset) assert.equal(await nameInput.getAttribute("maxlength"), "120");
    await choosePicture(reset);
    if (!reset) await nameInput.fill(renamedScene);
    await editor.getByRole("button", { name: "Save", exact: true }).click();
    await editor.waitFor({ state: "detached" });
    if (reset) await scenePicture.filter({ hasText: initial }).waitFor();
    else await waitPicture(scenePicture);
  }
  assert.equal(await sceneTile.locator(".chat-avatar").textContent(), "中");
  assert.equal(await page.locator(".sidebar .room-select .chat-avatar").count(), 0);
  const writes = [];
  page.on("request", request => {
    if (request.url().endsWith("/api/command") && ["rename", "rename_ensemble_chat", "set_chat_avatar"].includes(request.postDataJSON()?.op))
      writes.push(request.postDataJSON().op);
  });
  await page.locator(".toolbar-rename").click();
  await editor.locator('input[type="text"]:focus').waitFor();
  await nameInput.fill("Discard this draft");
  await editor.locator('input[type="file"]').setInputFiles({ name:"preview.png", mimeType:"image/png", buffer:png });
  await editor.locator(".chat-avatar img").waitFor();
  await editor.getByRole("button", { name: "Cancel", exact: true }).click();
  await editor.waitFor({ state:"detached" });
  assert.deepEqual(writes, []);
  const roomPicture = await editRoomPicture();
  await editRoomPicture(true);
  await scenes.getByText("测", { exact: true }).waitFor();
  await page.waitForFunction(() => document.querySelector(".ensemble-overview .room-thinking-avatar img")?.naturalWidth === 24);
  assert.equal(await tiles.nth(1).textContent(), "测");
  assert.equal(await tiles.nth(2).textContent(), "记");
  assert.equal(await tiles.nth(2).evaluate(tile => getComputedStyle(tile).fontSize), "11px");
  if (process.env.MINIRP_AVATAR_SCREENSHOT)
    await sceneTile.screenshot({ path: process.env.MINIRP_AVATAR_SCREENSHOT, animations: "disabled" });
  await bubble.click();
  const roster = page.locator(".room-activity-dialog");
  const row = roster.locator(".room-activity-person").filter({ hasText: "测试员" });
  const placeholder = row.locator(".room-thinking-avatar");
  await roster.getByText("测", { exact: true }).waitFor();
  assert.equal(await placeholder.evaluate(tile => getComputedStyle(tile).fontSize), "14px");
  await send("message", { agent: "preset", preset, text: prompt,
    attachments: [{ id: replacement, name: "avatar.png", mime: "image/png" }] });
  await page.waitForFunction(() =>
    [...document.querySelectorAll(".room-activity-person")]
      .some(row => row.textContent.includes("测试员") && row.querySelector("img")?.naturalWidth === 24),
    undefined, { timeout: 12000 });
  assert.equal(writeCalls, 1);
  const image = row.locator("img");
  const src = new URL(await image.getAttribute("src"), url);
  const requested = await page.request.get(src.pathname + src.search);
  assert.equal(requested.headers()["content-type"], "image/png");
  assert.deepEqual(await requested.body(), png);
  await roster.getByRole("button", { name: "Close", exact: true }).click();
  // Open the menu before the server has accepted the switch. Keep it open
  // through the transition and ensure its action targets the new scene.
  const opening = Promise.withResolvers();
  const hold = async route => {
    if (route.request().postDataJSON().op === "select_ensemble_chat") await opening.promise;
    await route.continue();
  };
  await page.route("**/api/command", hold);
  try {
    await sceneTile.click();
    await more.click();
    await edit.waitFor();
    assert.ok(await edit.isDisabled());
  } finally { opening.resolve(); }
  await scenePicture.waitFor();
  await page.unroute("**/api/command", hold);
  await editScenePicture();
  await page.getByRole("heading", { name: renamedScene, exact: true }).waitFor();
  assert.deepEqual(writes, ["set_chat_avatar","set_chat_avatar","set_chat_avatar","rename_ensemble_chat"]);
  const picture = await scenePicture.locator("img").getAttribute("src");
  assert.notEqual(picture, roomPicture);
  await page.reload();
  await scenePicture.locator("img").waitFor();
  await page.getByRole("heading", { name: renamedScene, exact: true }).waitFor();
  assert.equal(await scenePicture.locator("img").getAttribute("src"), picture);
  assert.equal(await page.locator(".toolbar .chat-avatar").count(), 0);
  const authorized = await page.request.get(picture);
  assert.ok(authorized.ok());
  assert.match(authorized.headers()["cache-control"], /no-store/);
  assert.ok(!(await page.request.get(roomPicture)).ok(), "Reset picture must no longer be served");
  const invalidScope = new URL(picture, url);
  invalidScope.searchParams.set("conversation", randomUUID());
  assert.ok(!(await page.request.get(invalidScope.pathname + invalidScope.search)).ok());
  await page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true }).click();
  await sceneTile.locator(".chat-avatar img").waitFor();
  await sceneTile.click();
  await scenePicture.locator("img").waitFor();
  await editScenePicture(true, "中");
  const composer = page.locator(".composer textarea");
  await composer.fill(chatPrompt);
  await composer.press("Enter");
  await page.waitForFunction(() => [...document.querySelectorAll(".composer-region .room-thinking-avatar img")]
    .some(image => image.naturalWidth === 24));
  finishChat();
  console.log("Room tiles, active chat, roster, scoped image delivery and replacement after a failed load passed.");
} catch (error) {
  if (modelError) throw modelError;
  if (page) console.error(await page.locator(".main").innerText({ timeout: 500 }).catch(() => ""));
  throw error;
} finally {
  finishChat();
  await browser?.close();
  if (host) { host.kill(); await closed; }
  if (model.listening) model.close();
  await rm(workspace, { recursive: true, force: true, maxRetries: 3 });
}
