import assert from "node:assert/strict";
import { catalog } from "../code-mode-fixture.mjs";
import { readFile } from "node:fs/promises";
import { verifyDetails } from "./conversation-details.mjs";
import {
  reply,
  longProvider,
  longModel,
  longModelName,
  generatedTitle,
  regeneratedTitle,
  longManualTitle,
  titleRequests,
  automaticTitleRequests,
  verifyTravel,
  configuredChatRequest,
  quotedModelRequest,
  expectSignal,
} from "./fixture.mjs";

export async function verifyChatComposer(page, settings, presetSession) {
  const { preferences, behavior, themeChoice, libraryToggle } = settings;
  const { send, message, stop, reloadWithVisibleOwner, composerModels, homeTitle } = presetSession;
  const more = page.locator(".toolbar-actions").getByRole("button", { name: "More options", exact: true });
  const actions = page.getByRole("menu", { name: "More options", exact: true });
  async function nameUsingEnvAgent(prompt, name) {
    await more.click();
    await actions.getByRole("menuitem", { name: "World", exact: true }).click();
    await page.getByRole("heading", { name: "World", exact: true, level: 1 }).waitFor();
    const envRequest = page.waitForRequest(request => request.url().endsWith("/api/command") &&
      request.postDataJSON()?.op === "message" && request.postDataJSON()?.agent === "env");
    await message.fill(prompt);
    await message.press("Enter");
    await envRequest;
    await page.locator(".transcript").getByText("The room title is saved.", { exact: true }).last().waitFor();
    await stop.waitFor({ state: "hidden" });
    await page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true }).click();
    await page.getByRole("heading", { name, level: 1 }).waitFor();
    await page.locator(".sidebar").getByRole("button", { name, exact: true }).waitFor();
  }
  await page.setViewportSize({ width: 400, height: 720 });
  const chatModel = composerModels.getByRole("button", { name: /^Chat · / });
  assert.equal(await chatModel.locator(".composer-model-label > small").count(), 1);
  for (const direction of ["ltr", "rtl"]) {
    await composerModels.evaluate((row, dir) => {
      row.dir = dir;
      row.style.maxWidth = "116px";
      row.scrollLeft = 0;
    }, direction);
    const handle = await composerModels.elementHandle();
    await page.waitForFunction(([row, rtl]) => {
      const style = getComputedStyle(row);
      return ["start", "end"].every((side, i) =>
        (parseFloat(style.getPropertyValue("--fade-" + side)) > 0) === (rtl === (i === 0)));
    }, [handle, direction === "rtl"]);
    await composerModels.evaluate(row => { row.scrollLeft = row.dir === "rtl" ? -row.scrollWidth : row.scrollWidth; });
    await page.waitForFunction(([row, rtl]) => {
      const style = getComputedStyle(row);
      return ["start", "end"].every((side, i) =>
        (parseFloat(style.getPropertyValue("--fade-" + side)) > 0) === (rtl !== (i === 0)));
    }, [handle, direction === "rtl"]);
  }
  await composerModels.evaluate(row => { row.removeAttribute("dir"); row.style.removeProperty("max-width"); row.scrollLeft = 0; });
  const searchModel = composerModels.getByRole("button", { name: /^Search subagent · / });
  await searchModel.click();
  const searchPicker = page.getByRole("dialog", { name: "Search subagent", exact: true });
  await searchPicker.getByRole("radio")
    .filter({ has: page.getByText("fixture-model", { exact: true }) })
    .filter({ has: page.getByText(longProvider, { exact: true }) }).click();
  await searchModel.getByText("fixture-model · " + longProvider, { exact: true }).waitFor();
  await chatModel.click();
  const chatPicker = page.getByRole("dialog", { name: "Chat", exact: true });
  await verifyTravel(chatPicker, "transform", "bottom", page.viewportSize().height);
  await chatPicker.getByRole("radio", { name: new RegExp("^" + longModelName), checked: true }).waitFor();
  const fillsMobileWidth = (sheet) => {
    const bounds = sheet.getBoundingClientRect();
    return Math.abs(bounds.bottom - innerHeight) < 1 && Math.abs(bounds.width - innerWidth) < 1;
  };
  await page.waitForFunction(fillsMobileWidth, await chatPicker.elementHandle());
  const pickerLayout = (sheet) => {
    const content = sheet.querySelector(".dialog-content");
    return [getComputedStyle(sheet).flexDirection, content.offsetWidth, content.offsetHeight];
  };
  const openLayout = await chatPicker.evaluate(pickerLayout);
  await page.mouse.click(8, 8);
  const closingPicker = page.locator(".model-sheet:not([open])");
  assert.deepEqual(await closingPicker.evaluate(pickerLayout), openLayout);
  await chatPicker.waitFor({ state: "hidden" });
  await chatModel.click();
  await page.waitForFunction(fillsMobileWidth, await chatPicker.elementHandle());
  const handle = chatPicker.locator(".model-sheet-handle");
  const handleBounds = await handle.boundingBox();
  const handleCenter = [handleBounds.x + handleBounds.width / 2, handleBounds.y + handleBounds.height / 2];
  await page.mouse.move(...handleCenter);
  await page.mouse.down();
  await page.mouse.move(handleCenter[0], handleCenter[1] + 40, { steps: 3 });
  await page.mouse.up();
  await verifyTravel(chatPicker, "transform", "bottom", page.viewportSize().height);
  await page.waitForFunction(fillsMobileWidth, await chatPicker.elementHandle());
  await page.mouse.move(...handleCenter);
  await page.mouse.down();
  await page.mouse.move(handleCenter[0], handleCenter[1] + 80, { steps: 5 });
  await page.mouse.up();
  await chatPicker.waitFor({ state: "hidden" });
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
  await page.setViewportSize({ width: 1200, height: 800 });
  const staged = page.waitForResponse((response) => new URL(response.url()).pathname === "/api/attachments");
  await page.locator(".composer input[type=file]").setInputFiles([
    { name: "fixture.custom", mimeType: "application/octet-stream", buffer: Buffer.from([0, 255, 42]) },
    { name: "fixture.png", mimeType: "image/png",
      buffer: Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jZ3sAAAAASUVORK5CYII=", "base64") },
    { name: "fixture.wav", mimeType: "audio/wav",
      buffer: Buffer.from("524946462600000057415645666d74201000000001000100803e0000007d00000200100064617461020000000000", "hex") },
  ]);
  const stagedResponse = await staged;
  assert.ok(stagedResponse.ok(), await stagedResponse.text());
  await page.locator(".composer .attachment").filter({ hasText: "fixture.custom" }).waitFor();
  await page.locator(".composer .attachment").filter({ hasText: "fixture.wav" }).waitFor();
  await message.fill("Hello from the desktop test.");
  await message.press("Enter");
  const transcriptReply = page.locator(".transcript .assistant-reply").getByText(reply, { exact: true });
  await transcriptReply.waitFor();
  await verifyDetails(page, "chat", { reply: true, check: async (dialog, data) => {
    assert.equal(data.input_tokens, 2048);
    assert.equal(data.output_tokens, 128);
    assert.equal(data.cached_tokens, 512);
    assert.equal(data.reasoning_tokens, 32);
    assert.equal(await dialog.locator(".usage-total strong").textContent(), "2,176");
    assert.equal(await dialog.getByRole("meter").getAttribute("aria-valuenow"), "2048");
    assert.ok(await dialog.locator(".dialog-content").evaluate(box => box.scrollWidth <= box.clientWidth + 1));
  } });
  await verifyDetails(page, "chat");
  assert.equal(await page.getByRole("heading", { name: "Hello from the desktop test.", exact: true, level: 1 }).count(), 0);
  assert.equal(await page.locator(".sidebar").getByRole("button", { name: "Hello from the desktop test.", exact: true }).count(), 0);
  await page.locator(".toolbar-rename").click();
  const rename = page.getByRole("dialog", { name: "Chat settings", exact: true });
  assert.equal(await rename.getByRole("button", { name: "Generate title" }).count(), 0);
  await rename.getByRole("button", { name: "Close", exact: true }).click();
  await page.getByRole("heading", { name: generatedTitle, level: 1 }).waitFor();
  await page.locator(".sidebar").getByRole("button", { name: generatedTitle, exact: true }).waitFor();
  assert.equal(titleRequests.length, 1);
  assert.equal(automaticTitleRequests.length, 1);
  // A regular World conversation uses the configured EnvAgent model and its normal Skill catalog.
  assert.equal(titleRequests[0].model, "fixture-model");
  assert.deepEqual(titleRequests[0].tools.map(tool => tool.function.name).sort(), ["activateSkill", "exec", "reset"]);
  const worldSkills = catalog(titleRequests[0]);
  assert.ok(Object.hasOwn(worldSkills, "WorldState") && Object.hasOwn(worldSkills, "Library") && Object.hasOwn(worldSkills, "Storage"));
  assert.ok(titleRequests[0].messages.some(item => item.role === "system" && String(item.content).includes("managing story and established facts")));
  const chatRequest = await configuredChatRequest.promise;
  assert.equal(chatRequest.model, longModel);
  assert.equal(chatRequest.effort, "high");
  assert.match(chatRequest.content, /A small fixture image\./);
  assert.match(chatRequest.content, /A short fixture recording\./);
  const trace = page.locator(".trace").filter({ hasText: "Test trace" }).last();
  const traceSummary = trace.locator(":scope > summary");
  if (await trace.getAttribute("open") !== null) await traceSummary.click();
  await traceSummary.hover();
  assert.equal(await traceSummary.evaluate((summary) =>
    getComputedStyle(summary).borderTopLeftRadius === getComputedStyle(summary.parentElement).borderTopLeftRadius), true);
  assert.equal(await trace.evaluate((card) => getComputedStyle(card).backgroundColor), "rgba(0, 0, 0, 0)");
  if (await trace.getAttribute("open") === null) await traceSummary.click();
  const thought = trace.locator(".trace-reasoning");
  await thought.waitFor();
  await page.mouse.move(0, 0);
  await page.waitForFunction((summary) => {
    const style = getComputedStyle(summary);
    const probe = document.createElement("span");
    probe.style.background = "var(--primary)";
    probe.style.color = "var(--on-primary)";
    document.body.append(probe);
    const target = getComputedStyle(probe);
    const body = summary.nextElementSibling;
    const bounds = summary.getBoundingClientRect();
    const hitsBody = (x, y) => document.elementFromPoint(x, y)?.closest(".trace-body") === body;
    const correct = style.backgroundColor === target.backgroundColor && style.color === target.color &&
      style.position === "sticky" && style.borderTopLeftRadius !== "0px" &&
      style.borderTopLeftRadius === style.borderBottomRightRadius &&
      getComputedStyle(body).clipPath.startsWith("inset(") &&
      !hitsBody(bounds.left + 2, bounds.top + 2) && !hitsBody(bounds.right - 2, bounds.top + 2) &&
      hitsBody(bounds.left + 2, bounds.bottom - 2) && hitsBody(bounds.right - 2, bounds.bottom - 2) &&
      getComputedStyle(summary, "::before").content === "none";
    probe.remove();
    return correct;
  }, await traceSummary.elementHandle());
  assert.equal(await thought.evaluate((text) =>
    getComputedStyle(text).fontFamily === getComputedStyle(document.body).fontFamily && getComputedStyle(text).whiteSpace === "pre-wrap"), true);
  await message.fill("Existing draft.");
  await transcriptReply.evaluate((paragraph) => {
    const range = document.createRange();
    range.selectNodeContents(paragraph);
    window.getSelection().removeAllRanges();
    window.getSelection().addRange(range);
  });
  await transcriptReply.dispatchEvent("contextmenu", { bubbles: true, cancelable: true });
  await page.getByRole("menu", { name: "Quote", exact: true }).getByRole("menuitem", { name: "Quote", exact: true }).click();
  const draftQuote = page.locator(".composer .quote-attachment");
  await draftQuote.getByRole("button", { name: "Remove Quote" }).waitFor();
  assert.equal(await draftQuote.locator(".quote-preview").textContent(), reply);
  assert.equal(await message.inputValue(), "Existing draft.");
  await draftQuote.locator("summary").click();
  const quoteBody = draftQuote.locator("blockquote");
  await quoteBody.waitFor();
  assert.equal(await quoteBody.textContent(), reply);
  await page.locator(".composer").getByRole("button", { name: "Send", exact: true }).waitFor();
  const quotedMessage = "Show a fixture card.";
  await message.fill(quotedMessage);
  const quoteSent = page.waitForRequest((request) => request.url().endsWith("/api/command") &&
    request.postDataJSON()?.op === "message" && request.postDataJSON().text === quotedMessage);
  await page.locator(".composer").getByRole("button", { name: "Send", exact: true }).click();
  const [quote] = (await quoteSent).postDataJSON().attachments;
  assert.equal(quote.kind, "quote");
  assert.equal(quote.text, reply);
  const modelQuote = await expectSignal(quotedModelRequest, "The reply model did not receive the message with its quote.");
  assert.equal(modelQuote, quotedMessage + "\n\nQuoted passage (reference):\n> " + reply);
  await draftQuote.waitFor({ state: "hidden" });
  const sentQuote = page.locator(".transcript .user-message").filter({ has: page.getByText(quotedMessage, { exact: true }) })
    .locator(".quote-attachment");
  await sentQuote.waitFor();
  assert.equal(await sentQuote.locator(".quote-preview").textContent(), reply);
  const surfaces = page.locator('.transcript iframe[src="/openui/index.html"]');
  await surfaces.first().contentFrame().getByText("Row 23", { exact: true }).waitFor();
  await page.waitForFunction(() => document.querySelector('.transcript iframe[src="/openui/index.html"]').clientHeight > 360);
  assert.equal(await surfaces.first().evaluate((frame) => frame.inert), false);
  const detail = page.locator(".open-ui-card").filter({ has: page.locator('[data-collapse-preview]') });
  await detail.getByRole("button", { name: "Expand", exact: true }).click();
  await surfaces.nth(1).contentFrame().getByText("Fixture detail", { exact: true }).waitFor();
  const underlay = () => {
    const transcript = document.querySelector(".chat-body .transcript");
    const card = document.querySelector(".composer");
    const viewport = transcript.getBoundingClientRect();
    const bounds = card.getBoundingClientRect();
    const x = Math.max(viewport.left + 1, bounds.left - 3);
    return viewport.bottom >= bounds.bottom && transcript.contains(document.elementFromPoint(x, bounds.top + 4));
  };
  const originalSize = page.viewportSize();
  for (const width of [originalSize.width, 412]) {
    await page.setViewportSize({ width, height: originalSize.height });
    await page.waitForFunction(underlay);
  }
  await page.setViewportSize(originalSize);
  await more.press("ArrowDown");
  await actions.getByRole("menuitem", { name: "World", exact: true }).waitFor();
  assert.equal(await actions.getByRole("menuitem", { name: "Return to home", exact: true }).count(), 0);
  assert.equal(await actions.getByRole("menuitem", { name: "World", exact: true }).evaluate((item) => item === document.activeElement), true);
  await page.keyboard.press("End");
  assert.equal(await actions.getByRole("menuitem", { disabled: false }).last().evaluate((item) => item === document.activeElement), true);
  await page.keyboard.press("Escape");
  assert.equal(await more.evaluate((item) => item === document.activeElement), true);
  await page.setViewportSize({ width: 1080, height: 220 });
  await more.press("ArrowUp");
  await page.waitForFunction(() => {
    const menu = document.querySelector(".action-menu:popover-open");
    const item = document.activeElement;
    return menu?.contains(item) && menu.scrollTop > 0 &&
      item.getBoundingClientRect().bottom <= menu.getBoundingClientRect().bottom;
  });
  await page.keyboard.press("Escape");
  await page.setViewportSize({ width: 1200, height: 800 });
  await nameUsingEnvAgent("Update the room title to the new Arabic topic.", regeneratedTitle);
  assert.equal(titleRequests.length, 2);
  assert.equal(automaticTitleRequests.length, 1);
  const titledRoom = page.locator(".sidebar").getByRole("button", { name: regeneratedTitle, exact: true });
  assert.equal(await titledRoom.locator(".chat-avatar, img").count(), 0);
  const roomMenu = page.locator(".sidebar").getByRole("button", { name: "More options · " + regeneratedTitle, exact: true });
  async function checkLongTitle() {
    assert.equal(await titledRoom.getAttribute("title"), regeneratedTitle);
    assert.equal(await titledRoom.locator(".choice-label").evaluate((label) => {
      const row = label.closest(".room-row");
      const bounds = row.getBoundingClientRect();
      const action = row.querySelector(".icon-button").getBoundingClientRect();
      return getComputedStyle(label).textOverflow === "ellipsis" && getComputedStyle(label).direction === "rtl" &&
        label.scrollWidth > label.clientWidth && action.width >= 39 &&
        action.left >= bounds.left && action.right <= bounds.right && row.scrollWidth <= row.clientWidth + 1;
    }), true);
  }
  await checkLongTitle();
  await page.setViewportSize({ width: 320, height: 720 });
  await page.locator("html").evaluate((element) => { element.dir = "rtl"; });
  await libraryToggle.click();
  await checkLongTitle();
  await roomMenu.click();
  await page.getByRole("menuitem", { name: "Delete chat", exact: true }).waitFor();
  await page.keyboard.press("Escape");
  await page.keyboard.press("Escape");
  await page.locator("html").evaluate((element) => { element.dir = "ltr"; });
  await page.setViewportSize({ width: 1200, height: 800 });
  await more.click();
  await actions.getByRole("menuitem", { name: "Chat settings" }).click();
  const chatSettings = page.getByRole("dialog", { name: "Chat settings" });
  await chatSettings.getByRole("textbox", { name: "Chat name" }).waitFor();
  await chatSettings.getByRole("button", { name: "Choose image" }).waitFor();
  await chatSettings.getByRole("button", { name: "Close" }).click();
  await more.click();
  assert.equal(await actions.getByRole("menuitem", { name: /System prompt|Agentic search|Reset world/i }).count(), 0);
  await actions.getByRole("menuitem", { name: "World", exact: true }).click();
  await page.getByRole("heading", { name: "World", exact: true, level: 1 }).waitFor();
  assert.equal(await page.getByRole("button", { name: "Advance story" }).count(), 0);
  const envRequest = page.waitForRequest((request) => request.url().endsWith("/api/command") && request.postDataJSON()?.agent === "env");
  await message.fill("The dock crew has finished unloading.");
  await message.press("Enter");
  assert.equal(Object.hasOwn((await envRequest).postDataJSON(), "stage"), false);
  await page.locator(".transcript").getByText("The next watch has begun.", { exact: true }).waitFor();
  await stop.waitFor({ state: "hidden" });
  await verifyDetails(page, "env", { reply: true });
  await verifyDetails(page, "env");
  await more.click();
  assert.equal(await actions.getByRole("menuitem", { name: /Settings · World|Reset world|System prompt/i }).count(), 0);
  await page.keyboard.press("Escape");
  await page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true }).click();
  await more.click();
  const downloaded = page.waitForEvent("download");
  await actions.getByRole("menuitem", { name: "Export transcript" }).click();
  const file = await downloaded;
  assert.match(file.suggestedFilename(), /\.jsonl$/);
  const lines = (await readFile(await file.path(), "utf8")).trim().split(/\r?\n/).map(JSON.parse);
  assert.ok(lines.some((record) => record.content?.includes(reply)));
  assert.ok(lines.some((record) => record.attachments?.some((file) => file.name === "fixture.custom")));
  const exportedQuote = lines.find((record) => record.content === quotedMessage)?.attachments;
  assert.deepEqual(exportedQuote, [quote]);
  await page.locator(".toolbar-rename").click();
  await rename.getByRole("textbox").fill(longManualTitle);
  const renameRequest = page.waitForRequest((request) => request.url().endsWith("/api/command") &&
    request.postDataJSON()?.op === "rename");
  await rename.getByRole("button", { name: "Save", exact: true }).click();
  const renamedChat = (await renameRequest).postDataJSON();
  await page.getByRole("heading", { name: longManualTitle, level: 1 }).waitFor();
  assert.ok((await send("home", { preset: renamedChat.preset })).ok());
  await homeTitle.waitFor();
  const longTitleRoom = page.locator(".sidebar").getByRole("button", { name: longManualTitle, exact: true });
  assert.equal(await longTitleRoom.getAttribute("title"), longManualTitle);
  await longTitleRoom.click();
  await transcriptReply.waitFor();
  await reloadWithVisibleOwner();
  await transcriptReply.waitFor();
  await page.getByRole("heading", { name: longManualTitle, level: 1 }).waitFor();
  assert.equal(await longTitleRoom.getAttribute("title"), longManualTitle);
  await sentQuote.waitFor();
  assert.equal(await sentQuote.locator(".quote-preview").textContent(), reply);
  await message.fill("Cancel this fixture turn.");
  await message.press("Enter");
  await page.locator(".transcript").getByText("Waiting for cancellation.", { exact: true }).waitFor();
  await page.getByRole("button", { name: "Settings", exact: true }).click();
  await preferences.getByRole("button", { name: "Appearance and behavior" }).click();
  await themeChoice.waitFor();
  await behavior.getByRole("button", { name: "Close", exact: true }).click();
  await stop.click();
  await stop.waitFor({ state: "hidden" });
  await page.getByRole("heading", { name: longManualTitle, exact: true, level: 1 }).waitFor();
  assert.equal(automaticTitleRequests.length, 1);
  const branchUserMessage = page.locator(".user-message[data-branch-message]").filter({ has: page.getByText(quotedMessage, { exact: true }) });
  await branchUserMessage.waitFor();
  assert.equal(await branchUserMessage.getByRole("button", { name: "Edit in a branch" }).count(), 0);
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  await branchUserMessage.focus();
  await branchUserMessage.press("Shift+F10");
  const editBranch = page.getByRole("menuitem", { name: "Edit in a branch" });
  await editBranch.waitFor();
  const copyMessage = page.getByRole("menuitem", { name: "Copy", exact: true });
  assert.equal(await copyMessage.locator(".symbol").textContent(), "content_copy");
  await copyMessage.press("Enter");
  assert.equal(await page.evaluate(() => navigator.clipboard.readText()), quotedMessage);
  await branchUserMessage.press("Shift+F10");
  await editBranch.waitFor();
  await page.keyboard.press("Escape");
  await editBranch.waitFor({ state: "hidden" });
  await branchUserMessage.click({ button: "right" });
  const [branchResult] = await Promise.all([page.waitForResponse(response =>
    new URL(response.url()).pathname === "/api/command" && response.request().postDataJSON()?.op === "branch"), editBranch.click()]);
  assert.ok(branchResult.ok(), await branchResult.text());
  await page.waitForFunction((text) => document.querySelector(".composer textarea").value === text, quotedMessage);
  await page.waitForFunction((name) => [...document.querySelectorAll(".room-select .choice-label")]
    .some(label => label.textContent.startsWith("Branch of ") && label.textContent.includes(name)), longManualTitle);
  assert.equal(await page.locator(".sidebar .room-select .chat-avatar").count(), 0);
  await draftQuote.waitFor();
  assert.equal(await draftQuote.locator(".quote-preview").textContent(), reply);
  async function openPresetManagement() {
    await more.click();
    await actions.getByRole("menuitem", { name: "Manage preset" }).click();
    return page.getByRole("dialog", { name: "Manage preset", exact: true });
  }
  let management = await openPresetManagement();
  const archiveEvent = page.waitForEvent("download");
  await management.getByRole("button", { name: "Export preset", exact: true }).click();
  const archive = await archiveEvent;
  assert.match(archive.suggestedFilename(), /\.minirp-preset$/);
  management = await openPresetManagement();
  const saveEvent = page.waitForEvent("download");
  await management.getByRole("button", { name: "Export save", exact: true }).click();
  const save = await saveEvent;
  assert.match(save.suggestedFilename(), /\.minirp-save$/);
  const sidebar = page.locator(".sidebar");
  async function verifyPresetActions(picker) {
    assert.equal(await picker.locator(".library-footer > button").count(), 1);
    assert.equal(await picker.getByRole("button", { name: /^New (chat|room)$/ }).count(), 0);
    const [importAction, createAction] = await Promise.all([
      picker.locator(".import-fab").boundingBox(),
      picker.getByRole("button", { name: "Create preset", exact: true }).boundingBox(),
    ]);
    assert.ok(importAction && createAction);
    assert.ok(Math.abs(importAction.x + importAction.width - createAction.x - createAction.width) < 1);
    assert.ok(Math.abs(createAction.y - importAction.y - importAction.height - 8) < 1);
  }

  return {
    more,
    actions,
    rename,
    editBranch,
    openPresetManagement,
    archive,
    save,
    sidebar,
    verifyPresetActions,
  };
}
