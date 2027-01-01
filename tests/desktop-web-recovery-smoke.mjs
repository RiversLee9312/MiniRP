import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { join, resolve } from "node:path";
import { createInterface } from "node:readline";
import { chromium } from "playwright";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

const program = resolve(process.argv[2] ?? "artifacts/desktop/" +
  (process.platform === "win32" ? "win-x64/minirp.exe" : "linux-x64/minirp"));
const root = await createSmokeWorkspace("minirp-web-recovery-");
const key = "test-fixture-key";
const requests = [];
const noteKey = "notes/parcel-handoff";
const handoff = "Deliver parcel J19 to the upper plumb gallery.";
const recordHandoff = "Record the parcel handoff. ";
const fillLog = "Add the rest of the tide log.";
const oldLog = "Old tide log. ";
const readHandoff = "Where should the parcel be delivered?";
const readbackNotice = "Earlier conversation was compacted.";
const summaryLabel = "Prior context summary (historical data):\n";
let finishReply;
let fixtureError;
function delta(response, text) {
  response.write("data: " + JSON.stringify({ choices: [{ delta: { content: text } }] }) + "\n\n");
}
function memoryCall(response, id, tool, args) {
  const write = tool === "write";
  const code = `await using db = await api.Library.${write ? "modify" : "read"}(await api.Storage.getLibraryAssetURL("memory", {}));
    const key = ${JSON.stringify(args.key)};
    const selected = Selector.where(Selector.key().eq(key)).select(db.tables.notes);
    ${write ? `const value = {content:${JSON.stringify(args.content)}};
    if ((await selected.result()).length) await Transform.set(Selector.value(), value).apply(selected);
    else await Transform.insert(value, key).apply(db.tables.notes);` : ""}
    const [note] = await selected.result();
    ${write ? "await db.finish();" : ""}
    return {key:${JSON.stringify(args.key)}, ...note};`;
  response.write("data: " + JSON.stringify({ choices: [{ delta: { tool_calls: [{
    id, index: 0, type: "function", function: { name: "exec", arguments: JSON.stringify({ code }) },
  }] }, finish_reason: "tool_calls" }] }) + "\n\n");
  response.end("data: [DONE]\n\n");
}
async function replyToModel(request, response) {
  assert.equal(request.headers.authorization, "Bearer " + key);
  const body = JSON.parse(await Array.fromAsync(request).then(chunks => Buffer.concat(chunks).toString("utf8")));
  const messages = body.messages.filter(message => message.role === "user").map(message => message.content);
  const last = messages.at(-1);
  requests.push(messages);
  if (last === "Reject this request") {
    response.writeHead(401, { "Content-Type": "application/json" });
    response.end(JSON.stringify({ error: { message: "Fixture unauthorized" } }));
    return;
  }
  response.writeHead(200, { "Content-Type": "text/event-stream" });
  if (body.messages.some(message => message.content?.startsWith?.("Write a continuation checkpoint"))) {
    const candidates = "Readable Memory DB keys for this checkpoint (data):\n";
    const offered = messages.find(content => content?.startsWith?.(candidates));
    assert.ok(offered, "The checkpoint request must offer the saved key.");
    assert.deepEqual(JSON.parse(offered.slice(candidates.length)), [noteKey]);
    assert.ok(body.messages.some(message => message.content?.includes?.(oldLog)));
    assert.ok(body.messages.some(message => message.content === recordHandoff + handoff));
    delta(response, "Parcel delivery is pending.\n## Memory DB index\n" +
      JSON.stringify({ key: noteKey, when: "Exact parcel delivery location." }) + "\n" +
      JSON.stringify({ key: "notes/unknown", when: "Do not retain this key." }));
    return response.end("data: [DONE]\n\n");
  }
  if (last?.startsWith?.(recordHandoff)) {
    const written = body.messages.find(message => message.tool_call_id === "fixture-write-note");
    if (!written) return memoryCall(response, "fixture-write-note", "write", {
      key: noteKey, content: last.slice(recordHandoff.length),
    });
    assert.equal(JSON.parse(written.content).content, last.slice(recordHandoff.length));
    delta(response, "Parcel handoff recorded.");
    return response.end("data: [DONE]\n\n");
  }
  if (last === fillLog) {
    delta(response, oldLog + "The tide held steady. ".repeat(2450));
    return response.end("data: [DONE]\n\n");
  }
  if (last === readHandoff) {
    const notices = body.messages.filter(message => message.content?.startsWith?.(readbackNotice));
    assert.deepEqual(notices.map(message => message.role), ["system"]);
    const summaries = body.messages.filter(message => message.content?.startsWith?.(summaryLabel));
    assert.deepEqual(summaries.map(message => message.role), ["user"]);
    assert.ok(summaries[0].content.includes(noteKey));
    assert.ok(!summaries[0].content.includes("notes/unknown"));
    assert.ok(!JSON.stringify(body.messages).includes(oldLog));
    const read = body.messages.find(message => message.tool_call_id === "fixture-read-note");
    if (!read) {
      assert.ok(!JSON.stringify(body.messages).includes(handoff));
      return memoryCall(response, "fixture-read-note", "read", { key: noteKey });
    }
    const note = JSON.parse(read.content);
    assert.equal(note.key, noteKey);
    assert.equal(note.content, handoff);
    delta(response, note.content);
    return response.end("data: [DONE]\n\n");
  }
  if (last === "Wait across reload" || last === "Stop this story" && requests.filter(
    messages => messages.includes("Stop this story")).length === 1) {
    delta(response, last === "Wait across reload" ? "Partial before reload. " : "Stopped partial.");
    finishReply = () => { delta(response, "Finished after reload."); response.end("data: [DONE]\n\n"); };
    return;
  }
  if (last === "Show a card") {
    if (!body.messages.some(message => message.tool_call_id === "fixture-activate-ui")) {
      response.write("data: " + JSON.stringify({ choices: [{ delta: { tool_calls: [{
        id: "fixture-activate-ui", index: 0, type: "function",
        function: { name: "activateSkill", arguments: '{"names":[{"type":"skill","href":"minirp://skills/minirp.api/OpenUI"}]}' },
      }] }, finish_reason: "tool_calls" }] }) + "\n\n");
    } else delta(response, ["A code example.", "", "```js", "const sample = 42;", "```", "",
      "```openui-lang", 'root = Col([Text("Card fixture")])', "```", ""].join("\n"));
  } else delta(response, "Finished fixture response.");
  response.end("data: [DONE]\n\n");
}
const model = createServer((request, response) => {
  replyToModel(request, response).catch(error => {
    fixtureError ??= error;
    response.destroy();
  });
});
await new Promise(done => model.listen(0, "127.0.0.1", done));
const endpoint = "http://127.0.0.1:" + model.address().port + "/v1";
const provider = { id: "fixture", name: "Fixture", url: { type: "web", href: endpoint }, protocol: "openai", key, models: ["fixture-model"] };
const assignment = { provider: provider.id, model: provider.models[0] };
const first = randomUUID();
const second = randomUUID();
await mkdir(join(root, "presets"));
for (const [id, name] of [[first, "First preset"], [second, "Second preset"]]) {
  await writeFile(join(root, "presets", id + ".json"), JSON.stringify({ id, name }));
}
await writeFile(join(root, ".minirp-desktop.json"), JSON.stringify({
  providers: [provider], agents: { chat: assignment }, preferences: {
    locale: "en", webSelection: { preset: first, chat: "", conversation: "" },
  },
}));

let host;
let browser;
async function start() {
  host = spawn(program, ["--web", "--no-open", root], { stdio: ["ignore", "pipe", "inherit"] });
  const lines = createInterface({ input: host.stdout });
  for await (const line of lines) {
    if (line.startsWith("MiniRP WebUI: ")) return line.slice("MiniRP WebUI: ".length);
  }
  throw new Error("The WebUI host exited before publishing its connection link.");
}
async function stop() {
  if (!host || host.exitCode !== null || host.signalCode !== null) return;
  const exited = once(host, "exit");
  host.kill();
  await exited;
}
try {
  const url = await start();
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const context = await browser.newContext({ baseURL: new URL(url).origin, locale: "en", viewport: { width: 1024, height: 658 } });
  const page = await context.newPage();
  const renderErrors = [];
  page.on("console", message => { if (message.type() === "error") renderErrors.push(message.text()); });
  page.on("pageerror", error => renderErrors.push(error.message));
  page.setDefaultTimeout(12000);
  await page.goto(url);
  await page.getByRole("heading", { name: "First preset" }).waitFor();

  const settings = await (await page.request.get("/api/settings")).json();
  assert.equal(settings.providers[0].key_configured, true);
  assert.equal(settings.providers[0].key, undefined);
  assert(!JSON.stringify(settings).includes(key));
  const saved = await page.request.post("/api/settings", { data: { providers: settings.providers, agents: settings.agents } });
  assert(saved.ok());
  assert(!JSON.stringify(await saved.json()).includes(key));

  const tab = await context.newPage();
  tab.setDefaultTimeout(12000);
  await tab.goto(url);
  await tab.getByRole("heading", { name: "First preset" }).waitFor();
  await tab.locator("#preset-select").click();
  await tab.locator(".sidebar-preset-choices").getByRole("button", { name: "Second preset", exact: true }).click();
  await tab.getByRole("heading", { name: "Second preset" }).waitFor();
  assert(await page.getByRole("heading", { name: "First preset" }).isVisible());
  await tab.goBack();
  await tab.getByRole("heading", { name: "First preset" }).waitFor();
  await tab.goForward();
  await tab.getByRole("heading", { name: "Second preset" }).waitFor();

  const gear = page.locator(".toolbar-actions button").filter({ has: page.locator(".symbol").getByText("settings", { exact: true }) });
  await gear.click();
  await page.getByRole("dialog").getByRole("button", { name: "Appearance and behavior", exact: true }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Language", exact: true }).click();
  await page.getByRole("combobox", { name: "Language" }).selectOption("ar");
  await page.locator("html[dir=rtl]").waitFor({ state: "attached" });
  for (let step = 0; step < 3; step++) await page.keyboard.press("Escape");
  await page.locator("dialog.settings-modal").waitFor({ state: "detached" });
  await gear.click();
  await page.locator("dialog.settings-modal[open]").waitFor();
  await page.keyboard.press("Escape");
  await page.locator("dialog.settings-modal").waitFor({ state: "detached" });
  await page.request.post("/api/preferences", { data: { locale: "en", theme: "system_default" } });
  await page.evaluate(() => sessionStorage.removeItem("minirp.locale"));
  await page.reload();
  await page.locator("html[lang=en]").waitFor({ state: "attached" });
  await page.getByRole("heading", { name: "First preset" }).waitFor();

  async function send(text, client = page) {
    await client.bringToFront();
    await client.getByRole("button", { name: /^Stop/ }).waitFor({ state: "hidden" });
    await client.locator(".composer textarea").fill(text);
    // The same button is also enabled for live interjections. Wait for
    // ordinary submission after the resumed response has actually ended.
    await client.locator(".composer .send-action:enabled").and(
      client.getByRole("button", { name: "Send", exact: true })).waitFor();
    await client.locator(".composer textarea").press("Enter");
  }
  await send("Wait across reload");
  await page.getByText("Partial before reload.").waitFor();
  await tab.bringToFront();
  await page.reload();
  await page.getByText("Partial before reload.").waitFor();
  finishReply();
  await page.getByText("Finished after reload.", { exact: false }).waitFor();

  await send("Reject this request");
  try { await page.getByRole("region", { name: "Chats" }).getByText("The provider rejected the request.", { exact: false }).waitFor(); }
  catch (error) { throw new Error(await page.locator(".notice:popover-open").allTextContents() + " | " + JSON.stringify(requests), { cause: error }); }
  await send("Stop this story");
  await page.getByText("Stopped partial.").waitFor();
  await page.getByRole("button", { name: /^Stop/ }).click();
  await page.getByRole("button", { name: "Continue generating", exact: true }).waitFor();
  await page.getByRole("button", { name: "Continue generating", exact: true }).click();
  await page.getByText("Finished fixture response.").waitFor();

  await send("Show a card");
  const card = page.locator(".open-ui-card").last();
  await card.waitFor();
  // OpenUI mounts its iframe lazily through IntersectionObserver, so the
  // fixture must bring the new card into view instead of waiting offscreen.
  await card.scrollIntoViewIfNeeded();
  const frame = card.locator("iframe.open-ui");
  await frame.waitFor();
  try { await frame.contentFrame().getByText("Card fixture", { exact: true }).waitFor(); }
  catch (error) {
    throw new Error(JSON.stringify({
      count: await frame.count(), renderErrors,
      cardRequests: requests.filter(messages => messages.at(-1) === "Show a card").length,
      codeBlocks: await page.locator(".reply-code").count(),
      cards: await page.locator(".open-ui-card").count(),
      generating: await page.locator(".composer .stop-action").isVisible(),
      draftPending: Boolean(await page.locator(".composer textarea").inputValue()),
    }), { cause: error });
  }
  assert.equal(await frame.getAttribute("sandbox"), "allow-scripts");
  assert(await page.locator(".reply-code .token.keyword").getByText("const").isVisible());
  assert(await page.locator(".reply-code").getByRole("button", { name: "Copy", exact: true }).isVisible());

  const search = page.getByRole("searchbox", { name: "Search chats" });
  const searchResponsePromise = page.waitForResponse(response => {
    if (response.request().method() !== "POST" || !response.url().endsWith("/api/command")) return false;
    const command = response.request().postDataJSON();
    return command?.op === "search_chats" && command?.query === "Finished after reload";
  });
  await search.fill("Finished after reload");
  const searchResponse = await searchResponsePromise;
  assert.ok(searchResponse.ok());
  const searchResult = await searchResponse.json();
  assert.equal(searchResult.kind, "chat_search");
  assert.equal(searchResult.items.length, 1);
  assert.equal(searchResult.items[0].untitled_branch, false);
  assert.equal(searchResult.items[0].ensemble, false);
  const currentSearchRow = page.locator("nav.room-list .room-row[data-current=true]");
  await currentSearchRow.waitFor();
  assert.equal(await page.locator("nav.room-list .room-row").count(), 1);
  assert.equal(await currentSearchRow.locator(".room-select").getAttribute("aria-current"), "page");
  assert.ok((await currentSearchRow.locator(".choice-label").textContent()).length > 0);
  const archive = await page.request.post("/api/export", { data: { type: "preset", preset: first } });
  assert(archive.ok());
  const unchanged = await page.request.post("/api/import/preset", { multipart: {
    files: { name: "fixture.minirp-preset", mimeType: "application/octet-stream", buffer: await archive.body() },
  } });
  assert(unchanged.ok());
  assert.equal((await unchanged.json()).changed, false);

  await stop();
  await page.getByText("Reconnect using the link", { exact: false }).waitFor();
  const restarted = await start();
  const reopened = await context.newPage();
  await reopened.goto(restarted);
  await reopened.getByText("Finished after reload.", { exact: false }).waitFor();
  // Replay the latest turn once, then navigate in both directions without model calls.
  const actions = reopened.locator(".message-actions:not(.input-branch-actions)");
  await actions.getByRole("button", { name: "Retry", exact: true }).last().click();
  const picker = index => actions.locator(`.retry-branches[data-index="${index}"]`);
  await picker(1).locator("button:first-child:enabled").waitFor();
  assert.equal(await reopened.locator(".transcript .retry-branches:visible").count(), 1);
  assert(await picker(1).locator("button:last-child").isDisabled());
  assert.equal(await picker(1).getAttribute("aria-label"), "Branch 2 of 2");
  const cardRequests = () => requests.filter(messages => messages.at(-1) === "Show a card").length;
  const calls = cardRequests();
  const commands = [];
  reopened.on("request", request => {
    if (request.url().endsWith("/api/command") && request.method() === "POST") {
      const command = request.postDataJSON();
      if (command.op === "branch") commands.push(command.mode);
    }
  });
  await picker(1).locator("button:first-child").click();
  await picker(0).locator("button:last-child:enabled").waitFor();
  assert(await picker(0).locator("button:first-child").isDisabled());
  await reopened.emulateMedia({ reducedMotion: "reduce" });
  await picker(0).locator("button:last-child").press("ArrowRight");
  await picker(1).locator("button:first-child:enabled").waitFor();
  assert.deepEqual(commands, ["switch", "switch"]);
  assert.equal(cardRequests(), calls);
  await reopened.emulateMedia({ reducedMotion: "no-preference" });
  await reopened.locator("#preset-select").click();
  await reopened.locator(".sidebar-preset-choices").getByRole("button", { name: "Second preset", exact: true }).click();
  await reopened.getByRole("heading", { name: "Second preset", exact: true }).waitFor();
  await send(recordHandoff + handoff, reopened);
  await reopened.getByText("Parcel handoff recorded.", { exact: true }).waitFor();
  await send(fillLog, reopened);
  await reopened.locator(".assistant-reply").getByText(oldLog.trim(), { exact: false }).waitFor();
  const settingsUrl = new URL("/api/settings", restarted).href;
  const checkpointSettings = await (await reopened.request.get(settingsUrl)).json();
  checkpointSettings.providers[0].model_options = {
    "fixture-model": { context_window: 30000, compact_at: 14000, background_compaction: false },
  };
  const savedCheckpointSettings = await reopened.request.post(settingsUrl, { data: {
    providers: checkpointSettings.providers, agents: checkpointSettings.agents,
  } });
  assert.ok(savedCheckpointSettings.ok());
  await send(readHandoff, reopened);
  await reopened.locator(".assistant-reply").getByText(handoff, { exact: true }).waitFor();
  if (fixtureError) throw fixtureError;
  console.log("WebUI recovery, settings, chat search, import feedback and post-compaction memory readback passed.");
} catch (error) {
  throw fixtureError ?? error;
} finally {
  await browser?.close();
  await stop();
  model.closeAllConnections();
  await new Promise(done => model.close(done));
}
