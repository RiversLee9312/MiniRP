import assert from "node:assert/strict";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import {
  workspace,
  readiness,
  readinessCalls,
  openings,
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
  assert.deepEqual(readinessCalls.slice(0, 2).sort(), ["Ada progress", "Bryn progress"]);
  assert.deepEqual(readinessCalls.slice(2).sort(), ["Ada ready", "Bryn ready"]);
  assert.deepEqual(openings.slice().sort(), ["Ada", "Bryn"]);
  const roomToolbar = page.locator(".toolbar-actions");
  const roomMore = roomToolbar.getByRole("button", { name: "More options", exact: true });
  assert.equal(await roomToolbar.locator(":scope > button:visible").count(), 2);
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
  await bridge.click();
  await page.locator(".transcript").getByText("Ada opened the bridge.", { exact: true }).waitFor();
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
  bridgeAnswer.resolve();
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
  assert.equal(await memberSubagents.locator(".symbol").textContent(), "smart_toy");
  assert.equal(await memberSubagents.locator(".subagent-count").textContent(), "1");
  await memberSubagents.click();
  const topDialog = () => page.locator("dialog:modal").last();
  assert.equal(await topDialog().getByRole("button", { name: "Browser subagent", exact: true }).count(), 0);
  await topDialog().getByRole("button", { name: "Search", exact: true }).click();
  const searchTrace = page.getByRole("dialog", { name: "Search", exact: true });
  await searchTrace.getByText("Search trace details.").waitFor();
  assert.equal(await searchTrace.getByText("Browser trace details.").count(), 0);
  const searchChildren = searchTrace.getByRole("button", { name: "Subagents", exact: true });
  assert.equal(await searchChildren.locator(".subagent-count").textContent(), "1");
  await searchChildren.click();
  await topDialog().getByRole("button", { name: "Browser subagent", exact: true }).click();
  const browserTrace = page.getByRole("dialog", { name: "Browser subagent", exact: true });
  await browserTrace.getByText("Browser trace details.").waitFor();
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
