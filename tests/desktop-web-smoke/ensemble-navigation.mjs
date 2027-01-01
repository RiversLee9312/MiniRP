import assert from "node:assert/strict";
import { verifyDetails } from "./conversation-details.mjs";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import {
  workspace,
  readiness,
  readinessCalls,
  openings,
  ensembleSpeech,
  labOpening,
  labOpeningStarted,
  bridgeAnswerStarted,
  bridgeAnswer,
  labAnswered,
  roomWorkerStarted,
  didRoomStreamClose,
  expectSignal,
} from "./fixture.mjs";

export async function verifyEnsembleNavigation(page, settings, presetSession, conversation) {
  const { home } = settings;
  const { send, message } = presetSession;
  const { openPresetManagement, archive, save, sidebar, verifyPresetActions } = conversation;
  const presetPicker = sidebar.locator("#preset-select");
  const primaryAction = sidebar.locator(".library-footer .create-preset-fab");
  const chatAction = await primaryAction.boundingBox();
  assert.equal((await presetPicker.textContent()).includes("Fixture preset"), true);
  await presetPicker.press("Enter");
  assert.equal(await presetPicker.getAttribute("aria-expanded"), "true");
  assert.equal(await presetPicker.getByText("Choose preset", { exact: true }).count(), 1);
  const importFab = sidebar.getByRole("button", { name: "Import…", exact: true });
  await sidebar.locator(".library-footer").evaluate(async (footer) => {
    await Promise.all(footer.getAnimations({ subtree: true }).map((animation) => animation.finished.catch(() => {})));
  });
  await verifyPresetActions(sidebar);
  const presetAction = await primaryAction.boundingBox();
  assert.ok(Math.abs(chatAction.y - presetAction.y) < 1);
  assert.ok(Math.abs(chatAction.x + chatAction.width - presetAction.x - presetAction.width) < 1);
  const importPreset = sidebar.getByRole("button", { name: "Import preset", exact: true });
  assert.equal(await importPreset.isVisible(), false);
  await importFab.click();
  await importPreset.waitFor();
  const importSave = sidebar.getByRole("button", { name: "Import save", exact: true });
  await importSave.waitFor();
  await sidebar.getByRole("button", { name: "What’s the difference?" }).click();
  const help = page.getByRole("dialog", { name: "What’s the difference?" });
  await help.getByText("A preset contains the setup and its plugins.", { exact: true }).waitFor();
  await help.getByText("A save also includes rooms, conversations, attachments, and progress.", { exact: true }).waitFor();
  await help.getByRole("button", { name: "Close" }).click();
  await importFab.click();
  await importPreset.press("Escape");
  assert.equal(await importFab.getAttribute("aria-expanded"), "false");
  assert.equal(await importFab.evaluate((button) => button === document.activeElement), true);
  async function importArchive(kind, button, file) {
    await importFab.click();
    const chooser = page.waitForEvent("filechooser");
    await button.click();
    const imported = page.waitForResponse((response) => new URL(response.url()).pathname === "/api/import/" + kind);
    await (await chooser).setFiles({
      name: file.suggestedFilename(), mimeType: "application/zip", buffer: await readFile(await file.path()),
    });
    const response = await imported;
    assert.ok(response.ok(), await response.text());
  }
  await importArchive("preset", importPreset, archive);
  const management = await openPresetManagement();
  await management.getByRole("button", { name: "Delete preset", exact: true }).click();
  await page.getByRole("dialog", { name: "Delete “Fixture preset”?" }).getByRole("button", { name: "Delete", exact: true }).click();
  await page.getByRole("heading", { name: "No presets yet" }).waitFor();
  await importArchive("save", importSave, save);
  await presetPicker.click();
  await sidebar.locator(".room-list .room-row").first().waitFor();
  await presetPicker.click();
  const ensemblePreset = "7844467a-14ae-48eb-8ef7-9c34d21b484d";
  const ensembleAvatar = "c03f7620-6eca-45e9-8252-8714e899323b";
  await mkdir(join(workspace, "presets"), { recursive: true });
  await mkdir(join(workspace, "attachments"), { recursive: true });
  await writeFile(join(workspace, "attachments", ensembleAvatar), Buffer.from(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII=", "base64"));
  await writeFile(join(workspace, "presets", ensemblePreset + ".json"), JSON.stringify({
    name: "Fixture ensemble", chat_mode: "ensemble", appearance: { theme_color: "#349777",
      character_avatars: { ada: { id: ensembleAvatar, mime: "image/png" } } },
    chat_agent: { greeting_system_message: "The watch is starting. Give each scene its opening." },
    ensemble: {
      agents: [{ id: "ada", name: "Ada" }, { id: "bryn", name: "Bryn" }],
      chats: [{ name: "Bridge", members: ["ada", "bryn"] }, { name: "Lab", members: ["bryn"] }],
      loading_messages: ["Navigation lights flicker beyond the glass.", "A watch schedule hangs beside the cargo door."],
    },
  }));
  assert.ok((await send("list_presets")).ok());
  await sidebar.getByRole("button", { name: "Fixture ensemble", exact: true }).click();
  await presetPicker.getByText("Fixture ensemble", { exact: true }).waitFor();
  assert.equal(await page.locator("html").evaluate((root) => root.style.getPropertyValue("--surface")), "");
  assert.match(await page.locator("html").evaluate((root) => root.style.getPropertyValue("--primary")), /^#[0-9a-f]{6}$/);
  assert.equal(await page.locator("main").getByRole("button", { name: "Choose preset", exact: true }).count(), 0);
  await home.getByRole("heading", { name: "Fixture ensemble", exact: true }).waitFor();
  const presetOpening = page.waitForFunction(() => {
    const pane = document.querySelector(".main[data-surface-moving]");
    return pane && Number(getComputedStyle(pane).zIndex) > Number(getComputedStyle(document.querySelector(".sidebar")).zIndex) &&
      pane.getAnimations().some(animation => animation.id === "surface-frame" && animation.effect.getKeyframes()[0].opacity < 1);
  });
  await home.getByRole("button", { name: "Fixture ensemble", exact: true }).click();
  await presetOpening;
  await page.locator(".main[data-surface-moving]").waitFor({ state: "detached" });
  await page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true }).click();
  await home.getByRole("heading", { name: "Fixture ensemble", exact: true }).waitFor();
  await home.getByRole("button", { name: "New room" }).click();
  const loading = page.getByRole("dialog", { name: "Creating room" });
  const scenes = page.locator(".ensemble-overview[data-private=false]");
  const bridge = scenes.getByRole("button", { name: /^Bridge\b/ });
  await page.waitForFunction(() => document.querySelector(".loading-text[data-typing=true]")?.textContent.length > 0);
  await loading.locator(".loading-text[data-typing=false]").filter({ hasText: "Navigation lights flicker beyond the glass." }).waitFor();
  await loading.locator("progress[value=\"0.5\"]").waitFor();
  assert.equal(await bridge.isVisible(), false);
  await loading.locator(".loading-text[data-typing=false]").filter({ hasText: "A watch schedule hangs beside the cargo door." }).waitFor();
  assert.equal((await loading.innerText()).includes("0/2"), false);
  await page.waitForFunction(() => parseFloat(document.querySelector(".loading-progress")?.style.getPropertyValue("--progress")) > 5);
  readiness.Ada.resolve();
  await loading.locator("progress[value=\"0.8\"]").waitFor();
  assert.equal((await loading.innerText()).includes("1/2"), false);
  assert.equal(await bridge.isVisible(), false);
  readiness.Bryn.resolve();
  await expectSignal(labOpeningStarted, "Bryn did not start the opening while the room was loading.");
  assert.equal(await loading.locator("progress").getAttribute("value"), "0.8");
  assert.equal(await bridge.isVisible(), false);
  labOpening.resolve();
  await loading.waitFor({ state: "hidden" });
  const ensembleRoomsPage = await send("library_page", { preset: ensemblePreset, offset: 0, limit: 20 });
  assert.ok(ensembleRoomsPage.ok());
  const ensembleRows = (await ensembleRoomsPage.json()).items;
  assert.equal(ensembleRows.length, 1);
  assert.equal(ensembleRows[0].ensemble, true);
  assert.equal(ensembleRows[0].name, "");
  assert.equal(ensembleRows[0].untitled_branch, false);
  await sidebar.locator(".room-row[data-current=true] .room-select").getByText("New room", { exact: true }).waitFor();
  await page.getByRole("heading", { name: "New room", exact: true, level: 1 }).waitFor();
  assert.deepEqual(readinessCalls.slice(0, 2).sort(), ["Ada progress", "Bryn progress"]);
  assert.deepEqual(readinessCalls.slice(2).sort(), ["Ada ready", "Bryn ready"]);
  assert.deepEqual(openings.slice().sort(), ["Ada", "Bryn"]);
  const roomToolbar = page.locator(".toolbar-actions");
  const roomMore = roomToolbar.getByRole("button", { name: "More options", exact: true });
  const roomActions = roomToolbar.locator(":scope > button:visible");
  await roomActions.nth(2).waitFor();
  assert.equal(await roomActions.count(), 3);
  await verifyDetails(page, "room");
  await roomMore.click();
  await page.getByRole("menuitem", { name: "Share room", exact: true }).click();
  const shareRoom = page.getByRole("dialog", { name: "Share room", exact: true });
  await shareRoom.getByRole("button", { name: "Export save", exact: true }).waitFor();
  if (process.env.MINIRP_VISUAL_CAPTURE)
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-room-share.png"), animations: "disabled" });
  const [sharedTranscript] = await Promise.all([page.waitForEvent("download"),
    shareRoom.getByRole("button", { name: "Export chat", exact: true }).click()]);
  const roomTranscript = (await readFile(await sharedTranscript.path(), "utf8")).trim().split("\n").map(JSON.parse);
  assert.equal(roomTranscript[0].scope, "room");
  assert.equal(roomTranscript.find(row => row.content === "Ada opened the bridge.").chat_title, "Bridge");
  assert.equal(roomTranscript.find(row => row.content === "Bryn opened the lab.").chat_title, "Lab");
  const bubbles = page.getByRole("button", { name: /^Chat bubbles/ });
  const previews = page.getByRole("dialog", { name: "Chat bubbles" });
  await bubbles.click();
  const motion = await previews.evaluate(element => {
    const transitions = element.getAnimations().filter(item => ["opacity", "transform"].includes(item.transitionProperty));
    if (transitions.length !== 2) return null;
    for (const item of transitions) item.pause();
    const duration = Math.max(...transitions.map(item => item.effect.getTiming().duration));
    const frames = [0, .25, .5, .75, 1].map(fraction => {
      for (const item of transitions) item.currentTime = duration * fraction;
      const box = element.getBoundingClientRect();
      return { left: box.left, right: box.right, top: box.top, bottom: box.bottom,
        width: box.width, opacity: Number(getComputedStyle(element).opacity) };
    });
    for (const item of transitions) item.finish();
    return frames;
  });
  assert.ok(motion, "The bubble must animate in the packaged host");
  assert.ok(motion[0].width < motion.at(-1).width && motion.some(frame => frame.opacity > 0 && frame.opacity < 1));
  assert.ok(motion.every(frame => frame.left >= 0 && frame.top >= 0 &&
    frame.right <= page.viewportSize().width + 1 && frame.bottom <= page.viewportSize().height + 1));
  await previews.getByRole("button", { name: "Bridge", exact: true }).waitFor();
  await previews.getByRole("button", { name: "Lab", exact: true }).click();
  await previews.getByText("Bryn opened the lab.", { exact: true }).waitFor();
  if (process.env.MINIRP_VISUAL_CAPTURE)
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-bubble-host.png"), animations: "disabled" });
  await previews.getByRole("textbox", { name: "Quick reply" }).fill("A draft for the lab.");
  await page.keyboard.press("Escape");
  await previews.waitFor({ state: "hidden" });
  await bridge.click();
  await page.locator(".transcript").getByText("Ada opened the bridge.", { exact: true }).waitFor();
  await verifyDetails(page, "ensemble", { reply: true });
  await verifyDetails(page, "ensemble");
  await bubbles.click();
  await previews.getByRole("heading", { name: "Lab", exact: true }).waitFor();
  assert.equal(await previews.getByRole("button", { name: "Bridge", exact: true }).count(), 0);
  assert.equal(await previews.getByRole("textbox", { name: "Quick reply" }).inputValue(), "A draft for the lab.");
  await previews.getByRole("button", { name: "Close", exact: true }).click();
  await roomMore.click();
  assert.equal(await page.getByRole("menuitem", { name: "Share room", exact: true }).count(), 0);
  assert.equal(await page.getByRole("menuitem", { name: "Export transcript", exact: true }).count(), 0);
  await page.keyboard.press("Escape");
  assert.equal(await page.locator(".transcript").getByText("Bryn opened the bridge.", { exact: true }).count(), 0);
  await message.fill("Report to the bridge.");
  await message.press("Enter");
  await expectSignal(bridgeAnswerStarted, "Ada did not start the bridge reply.");
  const thinkingBubble = page.locator(".composer-region .room-thinking-bubble").filter({ hasText: "Ada" });
  await thinkingBubble.waitFor();
  assert.ok(await thinkingBubble.evaluate(bubble => {
    const frame = bubble.getBoundingClientRect();
    const row = bubble.parentElement.getBoundingClientRect();
    const leading = bubble.querySelector(".room-thinking-leading").getBoundingClientRect();
    const arrow = bubble.querySelector(".room-thinking-arrow").getBoundingClientRect();
    const label = bubble.querySelector(".room-thinking-label").getBoundingClientRect();
    const center = bounds => (bounds.top + bounds.bottom) / 2;
    return Math.abs(frame.left + frame.right - row.left - row.right) < 1 &&
      Math.abs(leading.left - frame.left - (frame.right - arrow.right)) < 1 &&
      Math.abs(center(leading) - center(label)) < 1 && Math.abs(center(arrow) - center(label)) < 1;
  }));
  await page.waitForFunction(() => document.querySelector(".composer-region .room-thinking-bubble img")?.naturalWidth > 0);
  if (process.env.MINIRP_VISUAL_CAPTURE)
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-thinking-chat.png"), animations: "disabled" });
  await message.fill("The bridge stays open during the report.");
  await message.press("Enter");
  await page.locator(".transcript").getByText("The bridge stays open during the report.", { exact: true }).waitFor();
  await page.getByRole("button", { name: "Back", exact: true }).click();
  const lab = scenes.getByRole("button", { name: /^Lab\b/ });
  await lab.waitFor();
  await page.locator(".ensemble-footer .room-thinking-bubble").filter({ hasText: "Ada" }).waitFor();
  if (process.env.MINIRP_VISUAL_CAPTURE)
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-thinking-room.png"), animations: "disabled" });
  await message.waitFor({ state: "hidden" });
  const privateMessages = page.locator(".ensemble-footer .room-thinking-bubble");
  await privateMessages.waitFor();
  // Keep the character's fixture response gated while the real settings UI
  // refreshes and saves a catalog change, then release it during the save.
  await roomToolbar.getByRole("button", { name: "Settings", exact: true }).click();
  const settingsDialog = page.getByRole("dialog", { name: "Settings", exact: true });
  await settingsDialog.getByRole("button", { name: "Models and providers", exact: true }).click();
  const modelsGroup = page.getByRole("dialog", { name: "Models and providers", exact: true });
  await modelsGroup.getByRole("button", { name: "Models", exact: true }).click();
  const modelSettings = page.getByRole("dialog", { name: "Models", exact: true });
  const catalog = modelSettings.getByRole("region", { name: "Available models", exact: true });
  await catalog.getByRole("button", { name: "Refresh models", exact: true }).click();
  const modelToggle = catalog.getByRole("switch", { name: "fixture-audio", exact: true });
  await modelToggle.waitFor();
  await modelToggle.click();
  const saveModels = modelSettings.getByRole("button", { name: "Save", exact: true });
  await saveModels.waitFor({ state: "visible" });
  bridgeAnswer.resolve();
  await saveModels.click();
  await modelsGroup.waitFor();
  await modelsGroup.getByRole("button", { name: "Back", exact: true }).click();
  await settingsDialog.getByRole("button", { name: "Close", exact: true }).click();
  await expectSignal(labAnswered, "Bryn did not relay the bridge report while the overview was open.");
  const bounds = await lab.boundingBox();
  const resting = await lab.evaluate((button) => parseFloat(getComputedStyle(button).borderTopLeftRadius));
  await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
  await page.mouse.down();
  const frames = await lab.evaluate((button) => new Promise((resolve) => {
    const samples = [];
    function frame() {
      const style = getComputedStyle(button);
      samples.push({ radius: parseFloat(style.borderTopLeftRadius), transform: style.transform });
      if (samples.length === 12) resolve(samples);
      else requestAnimationFrame(frame);
    }
    requestAnimationFrame(frame);
  }));
  await page.mouse.up();
  assert.ok(resting >= 15);
  assert.ok(frames.every((frame) => frame.radius === resting && frame.transform === "none"));
  await message.waitFor();
  assert.equal(await privateMessages.count(), 0);
  await page.locator(".transcript").getByText("Bryn opened the lab.", { exact: true }).waitFor();
  await page.locator(".transcript").getByText("Bryn carried the report to the lab.", { exact: true }).waitFor();
  assert.equal(await page.locator(".transcript").getByText("Ada reported from the bridge.", { exact: true }).count(), 0);
  assert.equal(await page.locator(".transcript").getByText("Private fixture response.", { exact: true }).count(), 0);
  await page.waitForFunction(() => {
    const strip = document.querySelector(".ensemble-bar");
    const log = document.querySelector(".chat-body .transcript");
    return strip && log && log.getBoundingClientRect().top >= strip.getBoundingClientRect().bottom - 1;
  });
  await page.locator(".ensemble-bar").getByRole("button", { name: "Bridge", exact: true }).click();
  await page.locator(".transcript").getByText("Ada reported from the bridge.", { exact: true }).waitFor();
  assert.equal(await page.locator(".transcript").getByText("Bryn carried the report to the lab.", { exact: true }).count(), 0);
  assert.equal(openings.length, 2);
  await message.fill("Hold this room worker.");
  await bubbles.click();
  if (process.env.MINIRP_VISUAL_CAPTURE)
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-bubble-host-before-reply.png"), animations: "disabled" });
  await previews.getByText("Bryn carried the report to the lab.", { exact: true }).waitFor();
  const quickReply = previews.getByRole("textbox", { name: "Quick reply" });
  await quickReply.fill("Lab, received.");
  const [detailsResponse] = await Promise.all([
    page.waitForResponse(value => new URL(value.url()).pathname === "/api/conversation/details"),
    previews.getByRole("button", { name: "Conversation details", exact: true }).click(),
  ]);
  const detailsScope = new URL(detailsResponse.url()).searchParams;
  assert.equal(detailsScope.get("agent"), "ensemble");
  assert.ok(detailsScope.get("conversation"));
  assert.ok(detailsResponse.ok());
  await page.getByRole("dialog", { name: "Conversation details", exact: true }).locator(".usage-report").waitFor();
  await page.keyboard.press("Escape");
  await page.getByRole("dialog", { name: "Conversation details", exact: true }).waitFor({ state: "hidden" });
  assert.equal(await bubbles.evaluate(element => element === document.activeElement), true,
    "Closing bubble details must restore focus to the bubble trigger");
  if (!await page.locator(".bubble-panel").evaluate(element => element.matches(":popover-open"))) await bubbles.click();
  assert.equal(await quickReply.inputValue(), "Lab, received.");
  await previews.getByRole("button", { name: "Close", exact: true }).click();
  await page.getByRole("button", { name: "Pause room", exact: true }).click();
  await page.getByRole("button", { name: "Resume room", exact: true }).waitFor();
  await bubbles.click();
  await previews.getByText("Resume the room before sending another message.", { exact: true }).waitFor();
  if (process.env.MINIRP_VISUAL_CAPTURE)
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-bubble-host-paused.png"), animations: "disabled" });
  assert.equal(await quickReply.count(), 0);
  assert.equal(await previews.getByRole("button", { name: "Send", exact: true }).count(), 0);
  await previews.getByRole("button", { name: "Close", exact: true }).click();
  await page.getByRole("button", { name: "Resume room", exact: true }).click();
  await page.getByRole("button", { name: "Pause room", exact: true }).waitFor();
  await bubbles.click();
  assert.equal(await quickReply.inputValue(), "Lab, received.");
  const [sent] = await Promise.all([page.waitForResponse(response => response.url().endsWith("/api/command") &&
    response.request().postDataJSON()?.quick_reply === true), quickReply.press("Enter")]);
  assert.ok(sent.ok(), await sent.text());
  await previews.getByText("Lab, received.", { exact: true }).waitFor();
  await previews.getByRole("button", { name: "Close", exact: true }).click();
  assert.equal(await message.inputValue(), "Hold this room worker.");
  assert.equal(await page.locator(".transcript").getByText("Lab, received.", { exact: true }).count(), 0);
  assert.deepEqual(ensembleSpeech, ["bridge report", "lab relay"]);
  // A hidden tab and a reload must not replay either completed speech.
  // Chromium tracks focus emulation per CDP session. Disable the override
  // on Playwright's own session, since a second one cannot release it.
  const chromiumSession = page._connection.toImpl(page).delegate._mainFrameSession._client;
  const foregroundReport = visible => page.waitForResponse(response => {
    if (!response.url().endsWith("/api/command")) return false;
    const command = response.request().postDataJSON();
    return command?.op === "agent_foreground" && command.visible === visible;
  });
  const cover = await page.context().newPage();
  try {
    await page.bringToFront();
    await chromiumSession.send("Emulation.setFocusEmulationEnabled", { enabled: false });
    const [hidden] = await Promise.all([foregroundReport(false), cover.bringToFront()]);
    assert.ok(hidden.ok());
    assert.equal(await page.evaluate(() => document.hidden), true);
    assert.deepEqual(ensembleSpeech, ["bridge report", "lab relay"]);
    const [visible] = await Promise.all([foregroundReport(true), page.bringToFront()]);
    assert.ok(visible.ok());
    assert.equal(await page.evaluate(() => document.visibilityState), "visible");
    await page.reload();
    await page.locator(".transcript").getByText("Ada reported from the bridge.", { exact: true }).waitFor();
    assert.deepEqual(ensembleSpeech, ["bridge report", "lab relay"]);
  } finally {
    await chromiumSession.send("Emulation.setFocusEmulationEnabled", { enabled: true });
    await cover.close();
  }
  await bubbles.click();
  await previews.getByText("Bryn carried the report to the lab.", { exact: true }).waitFor();
  await previews.getByText("Lab, received.", { exact: true }).waitFor();
  assert.equal(await previews.getByText("Private fixture response.", { exact: true }).count(), 0);
  await previews.getByRole("button", { name: "Close", exact: true }).click();
  await message.fill("Hold this room worker.");
  await message.press("Enter");
  await expectSignal(roomWorkerStarted, "Ada did not start waiting for room departure.");
  assert.ok((await send("message", { agent: "env", text: "Archive the bridge and open a workshop." })).ok());
  await scenes.getByRole("button", { name: /^Workshop\b/ }).waitFor();
  assert.equal(didRoomStreamClose(), false, "Archiving a chat must keep its room worker running.");
  assert.equal(await bridge.count(), 0);
  await message.waitFor({ state: "hidden" });
  const archiveMenu = page.locator("main").getByRole("button", { name: "More options", exact: true });
  await archiveMenu.click();
  const archiveAction = page.getByRole("menuitem", { name: "Archived chats" });
  await archiveAction.click();
  const archives = page.getByRole("dialog", { name: "Archived chats", exact: true });
  const archivedBridge = archives.getByRole("button", { name: "Bridge", exact: true });
  await archivedBridge.click();
  const archivedHistory = page.getByRole("dialog", { name: "Bridge", exact: true });
  await archivedHistory.getByText("Ada reported from the bridge.", { exact: true }).waitFor();
  await verifyDetails(page, "archive", { container: archivedHistory });
  assert.equal(await archivedHistory.locator(".composer").count(), 0);
  assert.equal(await archivedHistory.getByRole("button", { name: /restore/i }).count(), 0);
  await archivedHistory.getByRole("button", { name: "Back", exact: true }).click();
  await archivedBridge.waitFor();
  await archivedBridge.click();
  await archivedHistory.getByText("Report to the bridge.", { exact: true }).waitFor();
  await page.keyboard.press("Escape");
  await archivedBridge.waitFor();
  await archives.getByRole("button", { name: "Close", exact: true }).click();
  await scenes.getByRole("button", { name: /^Workshop\b/ }).waitFor();
  await page.waitForFunction(() => document.activeElement?.getAttribute("aria-label") === "More options");
  const longTrace = Array.from({ length: 90 }, (_, index) => "Trace detail " + index).join("\n");
  const stubMemberTrace = async (route) => {
    if (route.request().postDataJSON()?.op !== "ensemble_member_trace") return route.continue();
    await route.fulfill({ json: { blocks: [
      { id: "parent-thoughts", agent: "ChatAgent", reasoning: longTrace },
      { id: "parent-tool", agent: "ChatAgent", tool: "Fixture tool", result: longTrace },
      { id: "search-thoughts", agent: "SearchAgent", reasoning: "Search trace details." },
      { id: "browser-thoughts", agent: "BrowserAgent", parent_agent: "SearchAgent", reasoning: "Browser trace details." },
    ] } });
  };
  await page.route("**/api/command", stubMemberTrace);
  await privateMessages.click();
  const roster = page.getByRole("dialog", { name: "Character activity", exact: true });
  await roster.waitFor();
  await roster.getByRole("button", { name: "Debug Ada", exact: true }).waitFor();
  await roster.getByRole("button", { name: "Close", exact: true }).click();
  await roster.waitFor({ state: "hidden" });
  await privateMessages.click();
  await roster.getByRole("button", { name: "Debug Ada", exact: true }).click();
  const dmStrip = page.getByRole("navigation", { name: "Debug characters" });
  await dmStrip.getByRole("button", { name: "Ada", pressed: true }).waitFor();
  const roomViewport = page.viewportSize();
  await page.setViewportSize({ ...roomViewport, width: 412 });
  await page.waitForFunction(() => {
    const strip = document.querySelector(".ensemble-bar");
    const selected = strip?.querySelector('[aria-pressed="true"]');
    if (!selected) return false;
    const chip = selected.getBoundingClientRect();
    const bounds = strip.getBoundingClientRect();
    return chip.left >= bounds.left && chip.right <= bounds.right;
  });
  const diagnostic = page.getByRole("textbox", { name: "System message", exact: true });
  assert.equal(await page.locator(".composer input[type=file]").count(), 1);
  await diagnostic.fill("Draft for Ada");
  await dmStrip.getByRole("button", { name: "Bryn", exact: true }).click();
  await dmStrip.getByRole("button", { name: "Bryn", pressed: true }).waitFor();
  assert.equal(await diagnostic.inputValue(), "");
  await dmStrip.getByRole("button", { name: "Ada", exact: true }).click();
  await dmStrip.getByRole("button", { name: "Ada", pressed: true }).waitFor();
  assert.equal(await diagnostic.inputValue(), "Draft for Ada");
  await page.setViewportSize(roomViewport);

  await page.getByRole("button", { name: "Activity trace", exact: true }).click();
  const memberTrace = page.getByRole("dialog", { name: "Activity trace", exact: true });
  await verifyDetails(page, "member", { container: memberTrace });
  for (const title of ["1 action", "Fixture tool"]) {
    const summary = memberTrace.locator(".trace > summary").filter({ hasText: title });
    if (await summary.evaluate((header) => !header.parentElement.open)) await summary.press("Enter");
    await page.waitForFunction((header) => header.parentElement.open, await summary.elementHandle());
    if (title === "Fixture tool") await memberTrace.locator(".trace-json-field > summary").press("Enter");
    await page.waitForFunction((header) => {
      const body = header.closest(".dialog-content");
      return body.scrollHeight > body.clientHeight + 80;
    }, await summary.elementHandle());
    await summary.evaluate((header) => {
      const body = header.closest(".dialog-content");
      body.scrollTop += header.getBoundingClientRect().top - body.getBoundingClientRect().top + 80;
    });
    await page.waitForFunction((header) => {
      const title = header.closest("dialog").querySelector(".dialog-header");
      const bounds = title.getBoundingClientRect();
      const x = header.getBoundingClientRect().left + 20;
      const y = bounds.bottom - 4;
      return header.closest(".dialog-content").scrollTop > 0 && title.closest("dialog").scrollTop === 0 &&
        header.getBoundingClientRect().top >= bounds.bottom - 1 && title.contains(document.elementFromPoint(x, y));
    }, await summary.elementHandle());
  }
  assert.equal(await memberTrace.getByText("Search trace details.").count(), 0);
  const memberSubagents = memberTrace.getByRole("button", { name: "Subagents", exact: true });
  assert.equal(await memberSubagents.locator(".symbol").textContent(), "account_tree");
  assert.equal(await memberSubagents.locator(".subagent-count").textContent(), "1");
  await memberSubagents.click();
  const topDialog = () => page.locator("dialog:modal").last();
  assert.equal(await topDialog().getByRole("button", { name: "Browser subagent", exact: true }).count(), 0);
  await topDialog().getByRole("button", { name: "Search", exact: true }).click();
  const searchTrace = page.getByRole("dialog", { name: "Search", exact: true });
  await searchTrace.getByText("Search trace details.").waitFor();
  await verifyDetails(page, "search", { container: searchTrace, check: (_dialog, _data, params) => {
    assert.equal(params.get("owner"), "member");
    assert.equal(params.get("participant"), "ada");
  } });
  assert.equal(await searchTrace.getByText("Browser trace details.").count(), 0);
  const searchChildren = searchTrace.getByRole("button", { name: "Subagents", exact: true });
  assert.equal(await searchChildren.locator(".subagent-count").textContent(), "1");
  await searchChildren.click();
  await topDialog().getByRole("button", { name: "Browser subagent", exact: true }).click();
  const browserTrace = page.getByRole("dialog", { name: "Browser subagent", exact: true });
  await browserTrace.getByText("Browser trace details.").waitFor();
  await verifyDetails(page, "search/browser", { container: browserTrace });
  assert.equal(await browserTrace.getByText("Search trace details.").count(), 0);
  assert.equal(await browserTrace.locator(".subagent-count").count(), 0);
  await browserTrace.getByRole("button", { name: "Back", exact: true }).click();
  await topDialog().getByRole("button", { name: "Back", exact: true }).click();
  await searchTrace.getByRole("button", { name: "Close", exact: true }).click();
  await memberTrace.getByRole("button", { name: "Close", exact: true }).click();
  const debugComposer = page.locator(".composer");
  await debugComposer.locator("input[type=file]").setInputFiles({
    name: "diagnostic.txt", mimeType: "text/plain", buffer: Buffer.from("Character debugging fixture."),
  });
  await debugComposer.getByRole("button", { name: "Preview diagnostic.txt" }).waitFor();
  if (process.env.MINIRP_VISUAL_CAPTURE)
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-character-debug-attachment.png"), animations: "disabled" });
  const debugPost = page.waitForResponse(response => {
    if (!new URL(response.url()).pathname.endsWith("/api/command") || response.request().method() !== "POST") return false;
    const command = response.request().postDataJSON();
    return command.op === "message" && command.role === "system" && command.attachments?.[0]?.name === "diagnostic.txt";
  });
  await debugComposer.getByRole("button", { name: /Send as system/ }).click();
  assert.ok((await debugPost).ok());
  await page.locator(".transcript").getByRole("button", { name: "Preview diagnostic.txt" }).waitFor();
  await page.locator(".toolbar").getByRole("button", { name: "Back", exact: true }).click();
  await page.unroute("**/api/command", stubMemberTrace);
  const greetingPreset = "5039dc7a-ba0c-4fd7-b890-e2016365dd4d";
  await writeFile(join(workspace, "presets", greetingPreset + ".json"), JSON.stringify({
    name: "Greeting fixture", chat_mode: "character",
    chat_agent: { greeting_system_message: "Open with the observatory bell." },
  }));
  const oldRun = "542d614b5890";
  const latestRun = "01c71cd811e2";

  return {
    presetPicker,
    topDialog,
    browserTrace,
    greetingPreset,
    oldRun,
    latestRun,
  };
}
