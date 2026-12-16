import { catalog, codeCall, libraryScript, execCall } from "./code-mode-fixture.mjs";
import assert from "node:assert/strict";
import { verifyDetails } from "./desktop-web-smoke/conversation-details.mjs";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { createSmokeWorkspace } from "./smoke-storage.mjs";
import { join, resolve } from "node:path";
import { chromium } from "playwright";

const program = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const screenshots = process.env.MINIRP_VISUAL_CAPTURE;
if (screenshots) await mkdir(screenshots, { recursive: true });
const workspace = await createSmokeWorkspace("minirp-copilot-");
const [preset, room, bridge, lab] = Array.from({ length: 4 }, randomUUID);
const agents = [{ id: "ada", name: "Ada" }, { id: "bryn", name: "Bryn" }, { id: "off-duty", name: "Off-duty" }];
const groups = [{ id: "places", name: "Places", singleThreaded: true }];
const bridgeName = "Bridge " + "beyond the last emergency bulkhead ".repeat(6).trim();
const npcText = "I heard something behind the bulkhead.";
const npc = { id: randomUUID(), sequence: 1, role: "assistant", agent: "chat",
  participant: "ada", speaker: "Ada", content: npcText };
const chats = [{ id: bridge, name: bridgeName }, { id: lab, name: "Lab" }]
  .map(chat => ({ ...chat, group: "places", members: ["ada"] }));
const scenePrompt = "Where should we search? The lab is dark, Ada has one flashlight, and the crew needs a clear route back. " +
  "The radio could give away our position. Choose how to search for the key while keeping the crew together.";
const options = [
  { label: "Ask Ada", description: "Ask where she last saw the key while we keep the door in sight. If the emergency lights return, we can follow the markings together." },
  { label: "Search the benches", description: "Check the drawers, tool racks, and work surface. Keep the flashlight low to avoid drawing attention from the stairwell." },
  { label: "Try the corridor", description: "Follow the service signs to the bridge. Mark each turn before taking the next one so everyone can find a way back." },
  { label: "Call the crew", description: "Send a brief signal over the radio, then listen for a reply before stepping into the hall. Stay by the entrance while we wait." },
  { label: "Wait for the lights", description: "Stand by the door until the backup generator starts. Keeping the crew in one place buys us time to plan the next move." },
];
const status = "I’ll check the lab first.";
const answerStatus = "I’ll ask Ada where she last saw it.\n" + Array.from({ length: 15 }, (_, i) => `Deck report ${i + 1}.`).join("\n");
const worldQuestion = "Should the lookout signal the ship?";
let worldAnswerReceived = false;
let diagnosticReceived = false;
let allowFinalReply;
const finalReply = new Promise(resolve => { allowFinalReply = resolve; });
const progressText = "I’ll check where Ada last saw it.";
const ask = Promise.withResolvers();
const unfinished = "Keep this unsent while I decide.";
let allowAcknowledgement;
const acknowledgement = new Promise(resolve => { allowAcknowledgement = resolve; });
let allowResume;
const resume = new Promise(resolve => { allowResume = resolve; });
let firstBarrier;
let allowCharacters;
const charactersReady = new Promise(resolve => { allowCharacters = resolve; });
let allowSteer;
const steerAcknowledgement = new Promise(resolve => { allowSteer = resolve; });
const outagePrompt = "Check the lookout after the observatory connection drops.";
let outageRequests = 0;
let restoreConnection;
const restored = new Promise(resolve => { restoreConnection = resolve; });
let turn = 0;
let titleRequests = 0;
let callId = 0;
const modelErrors = [];

const endpoint = createServer(async (request, response) => {
  try {
    const chunks = [];
    for await (const chunk of request) chunks.push(chunk);
    const body = JSON.parse(Buffer.concat(chunks));
    const definitions = (body.tools ?? []).map(item => item.function);
    assert.ok(definitions.every(({ name }) => ["activateSkill", "exec", "reset"].includes(name)));
    const active = catalog(body);
    const tools = Object.values(active).flat();
    const text = JSON.stringify(body.messages);
    if (text.includes("character-diagnostic.txt")) {
      assert.match(text, /Your character is Ada\./);
      assert.match(text, /out_of_character/);
      diagnosticReceived = true;
    }
    const environment = body.messages[0].content.includes("You are EnvAgent");
    if (environment && text.includes(outagePrompt) && outageRequests < 12) {
      if (++outageRequests <= 11) {
        response.writeHead(503).end();
        return;
      }
      await restored;
    }
    let call;
    let script;
    if (environment && text.includes("The user chose Generate title") && titleRequests === 0) {
      titleRequests++;
      script = libraryScript("world", 'doc.title = "The lookout"; doc.replace_manual = true;');
    } else if (tools.includes("roomProgress")) call = ["roomProgress", { percent: 100 }];
    else if (environment && tools.includes("askQuestion")) {
      if (text.includes("The player answered your story question.")) {
        assert.match(text, /Signal the ship/);
        assert.match(text, /lookout-notes\.txt/);
        worldAnswerReceived = true;
      } else if (text.includes("Announce a decision from the lookout.") && !text.includes(worldQuestion)) {
        call = ["askQuestion", { question: worldQuestion, options: [{ label: "Signal the ship" }, { label: "Stay quiet" }] }];
      }
    } else if (tools.includes("readyForCopilot")) {
      const barrier = [...text.matchAll(/barrierId ([0-9a-f-]{36})/g)].at(-1)?.[1];
      assert.ok(barrier);
      assert.doesNotMatch(JSON.stringify(body.messages), /Your character is Off-duty\./);
      if (barrier === firstBarrier) await charactersReady;
      call = ["readyForCopilot", { barrierId: barrier }];
    } else if (tools.includes("updateCopilotStatus")) {
      const responseId = [...text.matchAll(/Current responseId: ([0-9a-f-]{36})/g)].at(-1)?.[1];
      switch (turn++) {
        case 0:
          call = ["chatJoin", { chat: lab }];
          break;
        case 1:
          call = ["updateCopilotStatus", { text: status }];
          break;
        case 2:
          await ask.promise;
          call = ["askQuestion", { question: scenePrompt + "\n\n" +
            options.map(({ label }, i) => String.fromCharCode(65 + i) + ". " + label).join("\n"), options }];
          break;
        case 3:
          assert.match(text, /The player answered this story question/);
          assert.match(text, /Ask Ada/);
          assert.ok(!text.includes(unfinished));
          await acknowledgement;
          assert.ok(responseId);
          call = ["updateCopilotStatus", { style: "temporary", text: progressText, responseId: responseId }];
          break;
        case 4:
          await finalReply;
          call = ["updateCopilotStatus", { style: "detailed", text: answerStatus, responseId: responseId }];
          break;
        case 5:
          call = ["chatSend", { chat: lab, text: "Ada, where is the key?", audience: "scene" }];
          break;
        case 6:
          await resume;
          firstBarrier = responseId;
          call = ["resumeRoom", { responseId: responseId }];
          break;
        case 7:
          assert.match(text, /Try the bridge/);
          assert.match(text, /route-notes\.txt/);
          await steerAcknowledgement;
          assert.ok(responseId);
          call = ["updateCopilotStatus", { text: "I’ll head to the bridge.", responseId: responseId }];
          break;
        case 8:
          call = ["chatJoin", { chat: bridge }];
          break;
        case 9:
          call = ["chatSend", { chat: bridge, text: "I reach the bridge.", audience: "scene" }];
          break;
        case 10:
          call = ["resumeRoom", { responseId: responseId }];
          break;
      }
    }
    let delta = { content: "" };
    if (script) delta = execCall(script, "fixture_" + ++callId);
    else if (call) {
      const [name, args] = call;
      delta = codeCall(active, name, args, "fixture_" + ++callId);
    }
    response.writeHead(200, { "Content-Type": "text/event-stream" });
    response.end(`data: ${JSON.stringify({ choices: [{ delta, finish_reason: delta.tool_calls ? "tool_calls" : "stop" }] })}

data: [DONE]

`);
  } catch (error) {
    modelErrors.push(error);
    response.writeHead(500).end();
  }
});
endpoint.listen(0, "127.0.0.1");
await once(endpoint, "listening");
await mkdir(join(workspace, "presets"), { recursive: true });
await mkdir(join(workspace, "conversations", preset), { recursive: true });
await writeFile(join(workspace, "presets", preset + ".json"), JSON.stringify({
  name: "Camera fixture", chat_mode: "ensemble", agentic_search: false,
  copilot: { enabled: true, player_prompt: "Find the key." },
  env_agent: { chat_identity: "Narrator" },
  ensemble: { agents, groups, chats },
}));
await writeFile(join(workspace, "conversations", preset, room + ".json"), JSON.stringify({
  id: room, name: "Test room", mode: "ensemble", messages: [], blocks: [],
  _copilot: { trace: Array.from({ length: 85 }, (_, i) => ({ id: randomUUID(), kind: "copilot_status",
    text: `Earlier update ${i}`, style: i % 3 === 0 ? "full" : "compact" })) },
  ensemble: { agents, groups, sequence: 1, opened_characters: agents.map(agent => agent.id),
    character_lifecycle: { "off-duty": { state: "disabled" } },
    chats: chats.map(chat => ({ ...chat, members: { ada: {} },
      messages: chat.id === lab ? [npc] : [], blocks: chat.id === lab ? [npc] : [] })) },
}));
await writeFile(join(workspace, ".env"), [
  "DEEPSEEK_BASE_URL=http://127.0.0.1:" + endpoint.address().port,
  "DEEPSEEK_API_KEY=fixture", "DEEPSEEK_MODEL=fixture",
].join("\n"));

const host = spawn(program, ["--web", "--no-open", workspace], {
  stdio: ["ignore", "pipe", "pipe"],
  env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(workspace, "container-unavailable") },
});
const exit = once(host, "exit");
let browser;
let page;
async function capture(name) { if (screenshots) await page.screenshot({ path: join(screenshots, `${name}.png`), animations: "disabled" }); }
const operations = [];
const appErrors = [];
try {
  const url = await new Promise((resolve, reject) => {
    let output = "";
    const timeout = setTimeout(() => reject(new Error("The local desktop host did not start.")), 20000);
    host.stdout.on("data", chunk => {
      output += chunk;
      const match = output.match(/MiniRP WebUI: (\S+)/);
      if (match) { clearTimeout(timeout); resolve(match[1]); }
    });
    host.once("error", error => { clearTimeout(timeout); reject(error); });
    host.once("exit", code => { clearTimeout(timeout); reject(new Error("Desktop host exited with code " + code)); });
  });
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  page = await browser.newPage({ baseURL: new URL(url).origin, locale: "en-US" });
  page.setDefaultTimeout(15000);
  page.on("pageerror", error => appErrors.push(error));
  page.on("response", response => {
    if (new URL(response.url()).pathname === "/api/command")
      operations.push([response.request().postDataJSON()?.op, response.status()]);
  });
  await page.goto(url);
  await page.getByRole("button", { name: /Camera fixture/ }).first().waitFor();
  if (await page.getByRole("heading", { name: "Test room", exact: true }).count() === 0) {
    await page.getByRole("button", { name: "Test room", exact: true }).click();
  }
  const preview = page.locator(".copilot-window");
  const draftInput = page.locator('main[data-copilot-camera="true"] .composer textarea');
  await draftInput.fill(unfinished);
  await draftInput.evaluate(field => field.setSelectionRange(2, 6));
  ask.resolve();
  await page.locator('main[data-copilot-camera="true"] .composer').getByRole('heading', { name: scenePrompt }).waitFor();
  assert.deepEqual(await draftInput.evaluate(field => [field.value, field.selectionStart, field.selectionEnd,
    field === document.activeElement]), [unfinished, 2, 6, true]);
  await capture("web-copilot-default-open");
  const hint = page.locator(".notice").filter({ hasText: "Take part in the story through Copilot." });
  await page.getByRole("button", { name: "Minimize Copilot", exact: true }).click();
  await preview.locator(".copilot-window-preview").filter({ visible: true }).waitFor();
  assert.equal(await preview.locator(".copilot-window-preview").getAttribute("aria-label"), scenePrompt);
  await hint.waitFor();
  await capture("web-copilot-first-minimize");
  await hint.getByRole("button", { name: "Close", exact: true }).click();
  await hint.waitFor({ state: "hidden" });
  await page.getByRole("heading", { name: "Test room", exact: true }).click();
  assert.equal(await page.getByRole("dialog", { name: "Chat settings", exact: true }).count(), 0);
  await page.locator(".toolbar-title").getByRole("button", { name: "Rename", exact: true }).click();
  const rename = page.getByRole("dialog", { name: "Chat settings", exact: true });
  await rename.getByRole("textbox").fill("Renamed room");
  await rename.getByRole("button", { name: "Save", exact: true }).click();
  await page.getByRole("heading", { name: "Renamed room", exact: true }).waitFor();
  await page.locator(".toolbar-title").getByRole("button", { name: "Rename", exact: true }).click();
  await rename.getByRole("button", { name: "Generate title", exact: true }).click();
  await page.getByRole("heading", { name: "The lookout", exact: true }).waitFor();
  assert.equal(titleRequests, 1);
  const roomActivity = page.locator(".ensemble-footer .room-thinking-bubble");
  await roomActivity.click();
  const roomRoster = page.getByRole("dialog", { name: "Character activity", exact: true });
  await roomRoster.getByText("Ada", { exact: true }).waitFor();
  assert.equal(await roomRoster.getByRole("button", { name: "Debug Ada", exact: true }).count(), 0);
  await roomRoster.getByRole("button", { name: "Close", exact: true }).click();
  const toolbarMenu = page.locator(".toolbar-actions").getByRole("button", { name: "More options", exact: true });
  await toolbarMenu.click();
  await page.getByRole("menuitem", { name: "Settings", exact: true }).click();
  await page.getByRole("button", { name: "Appearance and behavior" }).click();
  const professional = page.getByRole("switch", { name: "Professional mode" });
  assert.equal(await professional.isChecked(), false);
  const saved = page.waitForResponse(response => new URL(response.url()).pathname === "/api/preferences" && response.ok());
  await professional.check();
  await saved;
  const stored = JSON.parse((await readFile(join(workspace, ".minirp-desktop.json"), "utf8")).trimStart());
  assert.equal(stored.preferences.copilotMinimizeHintSeen, true);
  await page.getByRole("dialog").getByRole("button", { name: "Close", exact: true }).click();
  await roomActivity.click();
  await roomRoster.getByRole("button", { name: "Debug Ada", exact: true }).waitFor();
  await capture("web-character-debug-list");
  await roomRoster.getByRole("button", { name: "Close", exact: true }).click();
  await page.locator(".ensemble-overview").getByRole("button", { name: /Bridge/ }).click();
  const selectedTab = page.locator(".ensemble-bar [aria-pressed=true]");
  await selectedTab.getByText(bridgeName).waitFor();
  assert.equal(await page.locator(".composer").count(), 0);

  const initial = await preview.boundingBox();
  await page.mouse.move(initial.x + initial.width / 2, initial.y + initial.height / 2);
  await page.mouse.down();
  await page.mouse.move(initial.x + initial.width / 2 + 620, initial.y + initial.height / 2, { steps: 12 });
  await page.mouse.up();
  await page.waitForFunction(() => document.querySelector(".copilot-window")?.dataset.right === "true");
  const openingLayer = page.waitForFunction(() => {
    const pane = document.querySelector(".main[data-surface-moving]");
    return pane && Number(getComputedStyle(pane).zIndex) > Number(getComputedStyle(document.querySelector(".sidebar")).zIndex) &&
      pane.getAnimations().some(animation => animation.id === "surface-frame" &&
        animation.effect.getKeyframes()[0].opacity < 1);
  });

  const [cameraSelection] = await Promise.all([page.waitForResponse(response =>
    new URL(response.url()).pathname === "/api/command" && response.request().postDataJSON()?.op === "show_copilot"), preview.click(), openingLayer]);
  assert.ok(cameraSelection.ok());
  assert.equal((await cameraSelection.json()).conversation, lab, "Copilot should restore its own scene when opened.");
  await page.getByRole("heading", { name: "Lab", exact: true }).waitFor();
  await page.waitForFunction(() => document.querySelector(".main").getAnimations().every(motion => motion.playState !== "running"));
  const choices = page.locator(".composer .copilot-choice");
  const first = await choices.nth(0).boundingBox();
  const second = await choices.nth(1).boundingBox();
  const composer = page.getByRole("textbox", { name: "Type your answer" });
  assert.ok(first.y < second.y && second.y < (await composer.boundingBox()).y);
  const previousSize = page.viewportSize();
  await page.setViewportSize({ width: 390, height: 640 });
  const viewport = page.locator(".composer .copilot-question-scroll");
  const header = page.locator(".composer .copilot-question-header");
  await page.waitForFunction(() => {
    const viewport = document.querySelector(".composer .copilot-question-scroll");
    return viewport.clientHeight > 0 && viewport.scrollHeight > viewport.clientHeight &&
      document.querySelector(".composer").getAnimations({ subtree: true }).every(animation => animation.playState !== "running");
  });
  const fadeAt = edge => viewport.evaluate((element, edge) =>
    parseFloat(element.style.getPropertyValue("--fade-" + edge)), edge);
  assert.equal(await fadeAt("start"), 0);
  assert.ok(await fadeAt("end") > 0);
  const headerInPanel = await header.evaluate(element => element.offsetTop);
  await viewport.evaluate(element => { element.scrollTop = element.scrollHeight; });
  await page.waitForFunction(() => {
    const viewport = document.querySelector(".composer .copilot-question-scroll");
    return parseFloat(viewport.style.getPropertyValue("--fade-start")) > 0 &&
      parseFloat(viewport.style.getPropertyValue("--fade-end")) < 1;
  });
  const last = await choices.last().boundingBox();
  const view = await viewport.boundingBox();
  const fixedHeader = await header.boundingBox();
  assert.ok(last.y >= view.y - 1 && last.y + last.height <= view.y + view.height + 1);
  assert.ok(fixedHeader.y + fixedHeader.height <= view.y + 1);
  assert.equal(await header.evaluate(element => element.offsetTop), headerInPanel);
  assert.ok((await composer.boundingBox()).y >= view.y + view.height - 1);
  const collapse = page.getByRole("button", { name: "Collapse", exact: true });
  assert.equal(await collapse.locator(".disclosure-chevron").evaluate(chevron => getComputedStyle(chevron).rotate), "0deg");
  assert.ok(await collapse.evaluate(async button => {
    const chevron = button.querySelector(".disclosure-chevron");
    button.click();
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    return chevron.getAnimations().some(animation => animation.transitionProperty === "rotate");
  }));
  await page.waitForFunction(() => document.querySelector(".copilot-question-reveal").getBoundingClientRect().height < 1);
  await page.setViewportSize(previousSize);
  const expand = page.getByRole("button", { name: "Expand", exact: true });
  await page.waitForFunction(() => getComputedStyle(document.querySelector(".copilot-collapse .disclosure-chevron")).rotate === "180deg");
  await expand.click();
  await page.getByRole("button", { name: "Pause room", exact: true }).click();
  await page.getByRole("button", { name: "Resume room", exact: true }).waitFor();
  await capture("web-room-manually-paused");
  await page.getByRole("button", { name: "Resume room", exact: true }).click();
  await page.getByRole("button", { name: "Pause room", exact: true }).waitFor();
  assert.ok((await page.request.post("/api/command", {
    data: { op: "room_reading_speed", characters_per_second: 60 },
  })).ok());
  assert.ok(await choices.nth(0).isVisible());
  await choices.nth(0).click();
  const pending = page.locator(".copilot-status-pending");
  await pending.waitFor();
  assert.equal(await draftInput.inputValue(), unfinished);
  await page.locator(".copilot-response-placeholder").waitFor();
  assert.ok(await pending.evaluate(element => {
    const content = element.querySelector(".copilot-activity-label").getBoundingClientRect();
    const composer = element.closest(".composer").getBoundingClientRect();
    return Math.abs((content.left + content.right - composer.left - composer.right) / 2) <= 1;
  }));
  await capture("web-copilot-answer-pending");
  allowAcknowledgement();
  await page.locator('.composer .copilot-full-reply').getByText(progressText, { exact: true }).waitFor();
  assert.ok(await pending.isVisible());
  assert.equal(await page.locator(".copilot-response-placeholder").count(), 0);
  allowFinalReply();
  await page.locator(".transcript").getByText("Ada, where is the key?", { exact: true }).waitFor();
  await page.locator(".composer").getByText(answerStatus, { exact: true }).waitFor();
  await page.locator(".copilot-response-placeholder").waitFor({ state: "hidden" });
  await capture("web-copilot-full-reply");
  await page.setViewportSize({ width: 390, height: 440 });
  await page.waitForFunction(() => document.querySelector(".copilot-full-reply")?.parentElement.scrollHeight >
    document.querySelector(".copilot-full-reply")?.parentElement.clientHeight);
  await page.locator(".copilot-full-reply").evaluate(element => { element.parentElement.scrollTop = 80; });
  await page.waitForFunction(() => {
    const style = document.querySelector(".copilot-full-reply")?.parentElement.style;
    return parseFloat(style?.getPropertyValue("--fade-start")) > 0 && parseFloat(style?.getPropertyValue("--fade-end")) > 0;
  });
  await page.waitForFunction(() => {
    const body = document.querySelector(".chat-body").getBoundingClientRect();
    const composer = document.querySelector('.composer[data-copilot="true"]');
    return [composer, composer.querySelector("textarea"), composer.querySelector(".send-action")]
      .every(element => {
        const box = element.getBoundingClientRect();
        return box.height > 0 && box.top >= body.top - 1 && box.bottom <= Math.min(body.bottom, innerHeight) + 1
          && box.left >= 0 && box.right <= innerWidth;
      });
  });
  await page.locator(".composer .send-action").click({ trial: true });
  await capture("web-copilot-full-reply-overflow");
  await page.getByRole("button", { name: "Collapse", exact: true }).click();
  await page.waitForFunction(() => document.querySelector(".copilot-question-reveal").getBoundingClientRect().height < 1);
  await page.getByRole("textbox", { name: "Message Copilot" }).waitFor();
  await page.getByRole("button", { name: "Expand", exact: true }).click();
  await page.setViewportSize(previousSize);
  assert.ok(await page.locator(".composer-actions .copilot-status-pending").isVisible());
  allowResume();
  const waitingForCharacters = "Waiting for the other characters to be ready";
  const waitingLabel = page.locator(".copilot-activity").getByText(waitingForCharacters, { exact: true });
  await waitingLabel.waitFor();
  await page.getByRole("button", { name: "Minimize Copilot", exact: true }).click();
  await selectedTab.getByText(bridgeName).waitFor();
  await preview.getByText("Ada, where is the key?", { exact: true }).waitFor();
  assert.equal(await hint.isVisible(), false);
  await capture("web-copilot-minimized");
  assert.equal(await preview.getAttribute("data-right"), "true");

  await preview.click();
  const steer = page.getByRole("textbox", { name: "Message Copilot" });
  await page.locator(".composer input[type=file]").setInputFiles({
    name: "route-notes.txt", mimeType: "text/plain", buffer: Buffer.from("Fixture route notes."),
  });
  const fileChip = page.locator(".composer").getByRole("button", { name: "Preview route-notes.txt" });
  await fileChip.waitFor();
  assert.equal(await steer.inputValue(), unfinished);
  await steer.fill("Try the bridge");
  const [queued] = await Promise.all([page.waitForResponse(response => new URL(response.url()).pathname === "/api/command" &&
    response.request().postDataJSON()?.op === "copilot_input"), steer.press("Enter")]);
  assert.ok(queued.ok());
  await waitingLabel.waitFor();
  assert.equal(turn, 7, "Copilot must wait for the characters before processing the queued message.");
  allowCharacters();
  await page.locator(".composer-actions .copilot-status-pending").waitFor();
  allowSteer();
  await page.getByRole("heading", { name: bridgeName, exact: true }).waitFor();
  await page.locator(".transcript").getByText("I reach the bridge.", { exact: true }).waitFor();
  await pending.waitFor({ state: "hidden" });
  await page.locator('.composer .copilot-full-reply').getByText("I’ll head to the bridge.").waitFor();
  const playerMessage = page.locator(".transcript [data-copy-message]").filter({ hasText: "I reach the bridge." });
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  await playerMessage.click({ button: "right" });
  const copyMessage = page.getByRole("menuitem", { name: "Copy", exact: true });
  assert.equal(await copyMessage.locator(".symbol").textContent(), "content_copy");
  await copyMessage.click();
  await page.waitForFunction(async (text) => await navigator.clipboard.readText() === text, "I reach the bridge.");
  await page.setViewportSize({ width: 460, height: 760 });
  await verifyDetails(page, "copilot");
  await page.locator(".toolbar-actions").getByRole("button", { name: "Copilot history", exact: true }).click();
  let dialog = page.getByRole("dialog", { name: "Copilot history" });
  await dialog.getByText("Showing " + bridgeName).waitFor();
  await verifyDetails(page, "copilot", { container: dialog });
  await dialog.locator('.copilot-history-status').getByText(answerStatus, { exact: true }).waitFor();
  const markers = dialog.locator(".copilot-history-marker");
  assert.deepEqual(await markers.allTextContents(), ["Showing Lab", "Showing " + bridgeName]);
  assert.equal(await dialog.getByText("In " + bridgeName, { exact: true }).count(), 0);
  const historyOrder = await dialog.locator(".copilot-history-marker, .message .plain, .message .assistant-reply").allTextContents();
  assert.ok(historyOrder.indexOf(npcText) > historyOrder.indexOf("Showing Lab"));
  assert.ok(historyOrder.indexOf(npcText) < historyOrder.indexOf("Showing " + bridgeName));
  assert.ok(await markers.last().locator("span").evaluate(element =>
    getComputedStyle(element).textOverflow === "ellipsis" && element.scrollWidth > element.clientWidth));
  assert.ok(await dialog.locator(".user-message .message-label").first().evaluate(element => {
    const name = document.createRange();
    name.selectNodeContents(element);
    return Math.abs(name.getBoundingClientRect().right - element.getBoundingClientRect().right) < 1;
  }));
  assert.ok(await markers.last().evaluate(element =>
    ["::before", "::after"].every(side => getComputedStyle(element, side).borderBlockStartWidth === "1px")));
  await capture("web-copilot-history");
  const scrollToOlder = async dialog => {
    const viewport = dialog.locator(".dialog-content");
    assert.equal(await dialog.getByRole("button", { name: "Load more", exact: true }).count(), 0);
    await viewport.evaluate(element => { element.scrollTop = 0; });
    await dialog.getByText("Earlier update 0", { exact: true }).waitFor({ state: "attached" });
    await viewport.evaluate(element => { element.scrollTop = 0; });
    await dialog.getByText("Earlier update 0", { exact: true }).waitFor();
  };
  await scrollToOlder(dialog);
  await capture("web-copilot-history-paged");
  await dialog.getByRole("button", { name: "Close", exact: true }).click();
  await toolbarMenu.click();
  await page.getByRole("menuitem", { name: "Copilot trace", exact: true }).click();
  dialog = page.getByRole("dialog", { name: "Copilot trace" });
  await dialog.getByText("Ask the player", { exact: true }).waitFor();
  await scrollToOlder(dialog);
  await capture("web-copilot-trace-paged");
  await dialog.getByRole("button", { name: "Close", exact: true }).click();
  await page.getByRole("button", { name: "Minimize Copilot", exact: true }).click();
  await page.getByRole("button", { name: "Back", exact: true }).first().click();
  await page.locator(".chat-body > .ensemble-overview").waitFor();
  assert.equal(await page.locator(".chat-body .ensemble-overview").count(), 1);
  assert.ok((await page.request.post("/api/command", { data: { op: "message", agent: "env", preset, chat: room,
    text: "Announce a decision from the lookout." } })).ok());
  await page.locator(".composer").getByText(worldQuestion, { exact: true }).waitFor();
  assert.equal(await page.getByRole("dialog", { name: "Narrator" }).count(), 0);
  await page.locator(".composer input[type=file]").setInputFiles({
    name: "lookout-notes.txt", mimeType: "text/plain", buffer: Buffer.from("Lookout fixture."),
  });
  await page.locator(".composer").getByRole("button", { name: "Preview lookout-notes.txt" }).waitFor();
  await capture("web-environment-question-attachment");
  const [worldAnswer] = await Promise.all([page.waitForResponse(response =>
    new URL(response.url()).pathname === "/api/command" && response.request().postDataJSON()?.op === "answer_room_question"),
  page.locator(".composer").getByRole("button", { name: "Signal the ship" }).click()]);
  assert.ok(worldAnswer.ok(), await worldAnswer.text());
  await page.locator(".composer").getByText(worldQuestion, { exact: true }).waitFor({ state: "hidden" });
  for (let attempt = 0; !worldAnswerReceived && attempt < 50; attempt++) await new Promise(resolve => setTimeout(resolve, 50));
  assert.ok(worldAnswerReceived);
  await roomActivity.click();
  const debugLoad = Promise.withResolvers();
  const holdDebugLoad = async route => {
    if (route.request().postDataJSON()?.op === "select_ensemble_chat") await debugLoad.promise;
    await route.continue();
  };
  await page.route("**/api/command", holdDebugLoad);
  const openedDebug = page.waitForResponse(response => new URL(response.url()).pathname === "/api/command" &&
    response.request().postDataJSON()?.op === "select_ensemble_chat");
  const loading = page.locator(".agent-session-opening");
  try {
    await roomRoster.getByRole("button", { name: "Debug Ada", exact: true }).click();
    await loading.getByText("Loading conversation…", { exact: true }).waitFor();
    await capture("web-agent-session-opening");
  } finally {
    debugLoad.resolve();
  }
  assert.ok((await openedDebug).ok());
  await page.unroute("**/api/command", holdDebugLoad);
  await loading.waitFor({ state: "hidden" });
  await page.locator(".composer input[type=file]").setInputFiles({
    name: "character-diagnostic.txt", mimeType: "text/plain", buffer: Buffer.from("Character diagnostic fixture."),
  });
  await page.locator(".composer").getByRole("button", { name: "Preview character-diagnostic.txt" }).waitFor();
  await page.waitForFunction(() => document.querySelector(".copilot-window").getBoundingClientRect().bottom <=
    document.querySelector(".composer").getBoundingClientRect().top);
  await capture("web-character-debug-copilot-window");
  await page.locator(".composer").getByRole("button", { name: /Send as system/ }).click();
  for (let attempt = 0; !diagnosticReceived && attempt < 100; attempt++) await new Promise(resolve => setTimeout(resolve, 50));
  assert.ok(diagnosticReceived);
  await page.locator(".toolbar-actions").getByRole("button", { name: "More options", exact: true }).click();
  await page.getByRole("menuitem", { name: "World", exact: true }).click();
  const worldHeading = page.locator(".toolbar h1");
  await worldHeading.getByText("World", { exact: true }).waitFor();
  assert.ok((await page.request.post("/api/command", { data: { op: "message", agent: "env", chat: room,
    preset, text: outagePrompt } })).ok());
  const fault = page.locator(".room-network-card");
  await fault.waitFor({ timeout: 50_000 });
  assert.equal(await page.getByRole("dialog", { name: "Connection lost" }).count(), 0);
  await worldHeading.getByText("World", { exact: true }).waitFor();
  assert.equal(outageRequests, 11);
  await capture("web-world-network-paused");
  await fault.getByRole("button", { name: "Retry connection" }).click();
  await fault.getByRole("button", { name: "Reconnecting…" }).waitFor();
  await capture("web-world-network-reconnecting");
  restoreConnection();
  await fault.waitFor({ state: "hidden" });
  await worldHeading.getByText("World", { exact: true }).waitFor();
  await page.locator(".composer").getByRole("textbox").waitFor();
  assert.equal(outageRequests, 12);
  assert.deepEqual(modelErrors, []);
  assert.deepEqual(appErrors, []);
  console.log("Copilot WebUI flow passed");
} catch (error) {
  if (page) {
    const status = await page.locator(".main").innerText().catch(() => "");
    console.error(status);
  }
  if (modelErrors.length) console.error(...modelErrors);
  if (appErrors.length) console.error(...appErrors);
  console.error("Local command results:", operations);
  throw error;
} finally {
  ask.resolve();
  allowAcknowledgement();
  allowFinalReply();
  allowResume();
  allowCharacters();
  allowSteer();
  restoreConnection();
  await browser?.close();
  host.kill();
  await exit.catch(() => {});
  endpoint.close();
  await rm(workspace, { recursive: true, force: true, maxRetries: 4 });
}
