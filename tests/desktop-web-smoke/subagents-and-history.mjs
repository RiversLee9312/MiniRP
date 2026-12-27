import assert from "node:assert/strict";
import { verifyDetails } from "./conversation-details.mjs";
import { mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import { DatabaseSync } from "node:sqlite";
import { join } from "node:path";
import {
  workspace,
  mathReply,
  conversationStartRequests,
  extendScrollReply,
  finishScrollReply,
  roomWorkerStopped,
  expectSignal,
} from "./fixture.mjs";

export async function verifySubagentAndHistory(page, settings, presetSession, conversation, ensemble) {
  const { libraryToggle, home } = settings;
  const { send, message, presetBack, stop } = presetSession;
  const { more, actions, editBranch, sidebar } = conversation;
  const { presetPicker, topDialog, browserTrace, greetingPreset, oldRun, latestRun } = ensemble;
  const worker = "3e75da20d5a2";
  const runBlock = (id, run, fields) => ({ id, agent: "PluginAgent", plugin_agent: worker,
    plugin_agent_name: "Fixture worker", plugin_run: run, ...fields });
  const greetingSession = join(workspace, "preset_sessions", greetingPreset);
  await mkdir(greetingSession, { recursive: true });
  await writeFile(join(greetingSession, "blocks.json"), JSON.stringify([
    ...Array.from({ length: 99 }, (_, index) => {
      const suffix = String(index + 1).padStart(12, "0");
      const run = "b0000000-0000-4000-8000-" + suffix;
      return { id: run, agent: "PluginAgent", plugin_agent: "a0000000-0000-4000-8000-" + suffix,
        plugin_agent_name: "Earlier worker " + (index + 1), plugin_run: run, plugin_status: "finished" };
    }),
    runBlock(oldRun, oldRun, { plugin_status: "finished" }),
    ...Array.from({ length: 85 }, (_, index) =>
      runBlock("fixture-step-" + index, oldRun, { content: "Old worker step " + index + "." })),
    runBlock(latestRun, latestRun, { plugin_status: "cancelled" }),
    runBlock("fixture-last", latestRun, { content: "Latest worker output." }),
    runBlock("fixture-browser", latestRun, { speaker: "BrowserAgent", tool: "fixture_browser_tool", result: "Browser result." }),
    { id: "fixture-parent", agent: "PresetAgent", content: "Parent preset output." },
  ]));
  assert.ok((await send("list_presets")).ok());
  await presetPicker.click();
  await sidebar.getByRole("button", { name: "Greeting fixture", exact: true }).click();
  await home.getByRole("heading", { name: "Greeting fixture", exact: true }).waitFor();
  await expectSignal(roomWorkerStopped, "Leaving the room did not cancel the active model stream.");
  assert.equal(await message.count(), 0);
  await home.getByRole("button", { name: "Greeting fixture", exact: true }).click();
  const mainPreset = page.locator("main .transcript");
  await mainPreset.getByText("Parent preset output.").waitFor();
  assert.equal(await mainPreset.getByText(/Latest worker output|fixture_browser_tool/).count(), 0);
  const presetSubagents = page.locator(".toolbar").getByRole("button", { name: "Subagents", exact: true });
  assert.equal(await presetSubagents.locator(".symbol").textContent(), "account_tree");
  const presetBadge = presetSubagents.locator(".subagent-count");
  assert.equal(await presetBadge.textContent(), "99+");
  assert.equal(await presetBadge.getAttribute("dir"), "ltr");
  for (const [colorScheme, forcedColors] of [["light", "none"], ["dark", "none"], ["dark", "active"]]) {
    await page.emulateMedia({ colorScheme, forcedColors });
    await page.waitForFunction(({ expected, forced }) => {
      const systemPalette = matchMedia("(forced-colors: active)").matches;
      return forced ? systemPalette : !systemPalette && document.documentElement.dataset.theme === expected;
    }, { expected: colorScheme, forced: forcedColors === "active" });
    const colors = await presetBadge.evaluate((badge, forced) => {
      const reference = document.createElement("span");
      reference.style.forcedColorAdjust = "none";
      reference.style.color = forced ? "ButtonText" : "var(--on-secondary)";
      reference.style.backgroundColor = forced ? "ButtonFace" : "var(--secondary)";
      badge.parentElement.append(reference);
      const expected = getComputedStyle(reference);
      const actual = getComputedStyle(badge);
      const matches = [actual.color === expected.color, actual.backgroundColor === expected.backgroundColor];
      reference.remove();
      return matches;
    }, forcedColors === "active");
    assert.deepEqual(colors, [true, true]);
  }
  await page.emulateMedia({ colorScheme: null, forcedColors: "none" });
  await presetSubagents.click();
  const activity = page.getByRole("dialog", { name: "Subagents", exact: true });
  assert.equal(await activity.getByRole("button", { name: "Browser subagent", exact: true }).count(), 0);
  const workerButton = activity.getByRole("button", { name: "Fixture worker Cancelled", exact: true });
  assert.equal(await workerButton.locator(".symbol").first().textContent(), "extension");
  await workerButton.click();
  const workerTrace = page.getByRole("dialog", { name: "Fixture worker", exact: true });
  await workerTrace.getByText("Latest worker output.", { exact: true }).waitFor();
  await verifyDetails(page, "plugin", { container: workerTrace, check: (_dialog, _data, params) =>
    assert.equal(params.get("run"), latestRun) });
  const invalidRun = await page.request.get("/api/preset/activity?" + new URLSearchParams({ preset: greetingPreset, run: "ffffffffffff" }));
  assert.equal(invalidRun.status(), 400);
  assert.equal(await workerTrace.getByText("fixture_browser_tool", { exact: true }).count(), 0);
  const workerChildren = workerTrace.getByRole("button", { name: "Subagents", exact: true });
  assert.equal(await workerChildren.locator(".subagent-count").textContent(), "1");
  await workerChildren.click();
  await topDialog().getByRole("button", { name: "Browser subagent", exact: true }).click();
  await browserTrace.getByText("fixture_browser_tool", { exact: true }).waitFor();
  await verifyDetails(page, "browser", { container: browserTrace, check: (_dialog, _data, params) =>
    assert.equal(params.get("owner"), "plugin") });
  assert.equal(await browserTrace.getByText("Latest worker output.", { exact: true }).count(), 0);
  await browserTrace.getByRole("button", { name: "Back", exact: true }).click();
  await topDialog().getByRole("button", { name: "Back", exact: true }).click();
  await workerTrace.locator("select").selectOption(oldRun);
  await workerTrace.getByText("Old worker step 84.", { exact: true }).waitFor();
  assert.equal(await workerTrace.getByText("Latest worker output.", { exact: true }).count(), 0);
  assert.equal(await workerTrace.locator(".subagent-count").count(), 0);
  const workerTimeline = workerTrace.locator(".transcript");
  await workerTimeline.evaluate((element) => { element.scrollTop = 0; });
  await workerTimeline.getByText("Old worker step 0.", { exact: true }).waitFor({ state: "attached" });
  const [exportedRun] = await Promise.all([
    page.waitForEvent("download"),
    workerTrace.getByRole("button", { name: "Export transcript", exact: true }).click(),
  ]);
  assert.match(exportedRun.suggestedFilename(), /\.jsonl$/i);
  const exportedText = await readFile(await exportedRun.path(), "utf8");
  assert.match(exportedText, /Old worker step 0\./);
  assert.doesNotMatch(exportedText, /Latest worker output/);
  await page.keyboard.press("Escape");
  await workerButton.waitFor();
  await activity.getByRole("button", { name: "Close", exact: true }).click();
  await presetBack.click();
  await home.getByRole("heading", { name: "Greeting fixture", exact: true }).waitFor();
  await home.getByRole("button", { name: "New chat", exact: true }).click();
  await page.locator(".transcript").getByText("The observatory bell rings.", { exact: true }).waitFor();
  await message.waitFor();
  await stop.waitFor({ state: "hidden" });
  const scrolling = page.locator(".transcript");
  const atBottom = (element) => element.scrollHeight - element.clientHeight - element.scrollTop < 3;
  await message.fill("Exercise transcript scrolling.");
  await page.locator(".composer").getByRole("button", { name: "Send", exact: true }).click();
  await scrolling.getByText("Fixture paragraph 45.", { exact: true }).waitFor({ state: "attached" });
  assert.equal(await scrolling.evaluate(atBottom), true);
  extendScrollReply.resolve();
  await scrolling.getByText("Fixture paragraph 65.", { exact: true }).waitFor({ state: "attached" });
  assert.equal(await scrolling.evaluate(atBottom), true);
  await scrolling.hover();
  await page.mouse.wheel(0, -20000);
  await page.waitForFunction(() => document.querySelector(".transcript").scrollTop === 0);
  finishScrollReply.resolve();
  await stop.waitFor({ state: "hidden" });
  assert.equal(await scrolling.evaluate((element) => element.scrollTop), 0);
  await page.locator(".jump").click();
  assert.equal(await scrolling.evaluate(atBottom), true);
  const ruler = page.getByRole("scrollbar", { name: "Scroll chat history" });
  await ruler.waitFor();
  assert.equal(await scrolling.evaluate((element) => getComputedStyle(element).scrollbarWidth), "none");
  assert.equal(await ruler.locator("[data-turn]").count(), 2);
  const rail = await ruler.boundingBox();
  const railX = rail.x + rail.width / 2;
  const firstTick = await ruler.locator("[data-turn]").first().boundingBox();
  const lastTick = await ruler.locator("[data-turn]").last().boundingBox();
  const firstTickY = firstTick.y + firstTick.height / 2;
  const lastTickY = lastTick.y + lastTick.height / 2;
  await page.mouse.move(railX, lastTickY);
  const preview = ruler.locator(".transcript-ruler-preview");
  await preview.getByText("Exercise transcript scrolling.", { exact: true }).waitFor();
  await preview.getByText(/Fixture paragraph/).waitFor();
  assert.equal(await scrolling.evaluate(atBottom), true);
  await page.mouse.click(railX, firstTickY);
  await page.waitForFunction(() => document.querySelector(".transcript-ruler").getAttribute("aria-valuenow") === "1" &&
    document.querySelector(".transcript").dataset.following === "false");
  await ruler.press("Home");
  assert.equal(await scrolling.evaluate((element) => element.scrollTop), 0);
  await ruler.press("PageDown");
  assert.ok(await scrolling.evaluate((element) => element.scrollTop > 0));
  await page.mouse.move(railX, firstTickY);
  await page.mouse.down();
  await page.mouse.move(railX, lastTickY);
  await page.mouse.up();
  await page.waitForFunction(() => document.querySelector(".transcript-ruler").getAttribute("aria-valuenow") === "2");
  await ruler.press("End");
  await page.waitForFunction(atBottom, await scrolling.elementHandle());
  const code = scrolling.locator("pre");
  await code.hover();
  await page.mouse.wheel(590, 0);
  await page.waitForFunction(() => document.querySelector(".transcript pre").scrollLeft > 0);
  assert.equal(await scrolling.evaluate((element) => element.scrollWidth === element.clientWidth), true);
  // Hovering the code can scroll its parent before React has rendered the jump button.
  await ruler.press("End");
  await page.waitForFunction((element) => element.dataset.following === "true" &&
    element.scrollHeight - element.clientHeight - element.scrollTop < 3, await scrolling.elementHandle());
  await page.setViewportSize({ width: 420, height: 590 });
  const footer = page.locator(".chat-body .composer-region");
  const previousFooterHeight = await footer.evaluate(region => region.offsetHeight);
  await message.fill(Array.from({ length: 25 }, (_, index) => "Draft line " + index).join("\n"));
  assert.equal(await message.evaluate((element) => element.scrollHeight > element.clientHeight && element.clientHeight <= 160), true);
  await page.waitForFunction(atBottom, await scrolling.elementHandle());
  await page.waitForFunction(({ list, previousHeight }) => {
    const region = list.closest(".chat-body").querySelector(".composer-region");
    const styles = getComputedStyle(list);
    return region.offsetHeight > previousHeight &&
      styles.getPropertyValue("--fade-end-length").includes(`${region.offsetHeight}px`) &&
      Number(styles.getPropertyValue("--fade-bottom-bar-opacity")) === 1;
  }, { list: await scrolling.elementHandle(), previousHeight: previousFooterHeight });
  await message.press("Control+Home");
  await message.hover();
  await page.mouse.wheel(0, 185);
  await page.waitForFunction(() => document.querySelector(".composer textarea").scrollTop > 0);
  await message.fill("");
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth && window.scrollY === 0), true);
  await libraryToggle.click();
  await presetPicker.click();
  const library = sidebar.locator(".sidebar-body");
  await page.setViewportSize({ width: 420, height: 260 });
  await library.hover();
  await page.mouse.wheel(0, 300);
  await page.waitForFunction(() => document.querySelector(".sidebar-body").scrollTop > 0);
  await page.setViewportSize({ width: 1200, height: 800 });
  await page.keyboard.press("Escape");
  await more.click();
  await actions.getByRole("menuitem", { name: "World", exact: true }).click();
  const worldPrompt = "The dock crew has finished unloading.";
  await message.fill(worldPrompt);
  await page.locator(".composer .send-action:enabled").waitFor();
  await message.press("Enter");
  await page.locator(".transcript").getByText("The next watch has begun.", { exact: true }).waitFor();
  const branchEnv = page.waitForRequest((request) => request.url().endsWith("/api/command") &&
    request.postDataJSON()?.op === "branch" && request.postDataJSON()?.agent === "env");
  await page.locator(".user-message[data-branch-message]").filter({ hasText: worldPrompt }).click({ button: "right" });
  await editBranch.click();
  assert.equal((await branchEnv).postDataJSON().preset, greetingPreset);
  await page.waitForFunction((text) => document.querySelector(".composer textarea")?.value === text, worldPrompt);
  assert.equal(await page.getByRole("heading", { name: "World", exact: true, level: 1 }).isVisible(), true);
  await presetBack.click();
  assert.ok((await send("home", { preset: greetingPreset })).ok());
  await home.getByRole("button", { name: "Greeting fixture", exact: true }).click();
  const presetPrompt = "Hold this preset edit.";
  await message.fill(presetPrompt);
  await page.locator(".composer .send-action:enabled").waitFor();
  await message.press("Enter");
  await page.locator(".transcript").getByText("The preset edit is complete.", { exact: true }).waitFor();
  const branchPreset = page.waitForRequest((request) => request.url().endsWith("/api/command") &&
    request.postDataJSON()?.op === "branch" && request.postDataJSON()?.agent === "preset");
  await page.locator(".user-message[data-branch-message]").filter({ hasText: presetPrompt }).click({ button: "right" });
  await editBranch.click();
  const forkCommand = (await branchPreset).postDataJSON();
  assert.equal(forkCommand.preset, greetingPreset);
  await page.waitForFunction((text) => document.querySelector(".composer textarea")?.value === text, presetPrompt);
  assert.equal(await page.locator(".user-message").filter({ hasText: presetPrompt }).count(), 0);
  const presetFiles = await readdir(join(workspace, "presets"));
  const savedPresets = presetFiles.filter(file => file.endsWith(".library")).map(file => {
    const db = new DatabaseSync(join(workspace, "presets", file), { readOnly: true });
    try {
      const row = db.prepare("SELECT value FROM records WHERE store = ? AND original = ?").get("preset", JSON.stringify("root"));
      return JSON.parse(row.value);
    } finally { db.close(); }
  });
  assert.ok(savedPresets.some((config) => config.id !== greetingPreset &&
    config.parent_preset === greetingPreset && config.parent_message === forkCommand.block));
  await presetBack.click();
  const rulerChat = "01544d56-4e8a-47ba-8661-7456d056f063";
  const rulerCount = 104;
  const rulerDirectory = join(workspace, "conversations", greetingPreset);
  await mkdir(rulerDirectory, { recursive: true });
  const rulerBlocks = Array.from({ length: rulerCount }, (_, index) => [
    { id: "prompt-" + index, kind: "user", agent: "chat", content: "Ruler question " + (index + 1) + "." },
    { id: "answer-" + index, agent: "ChatAgent",
      content: index === rulerCount - 1 ? mathReply : index === 0 ? "**First paged answer**" : "Ruler answer " + (index + 1) + "." },
  ]).flat();
  await writeFile(join(rulerDirectory, rulerChat + ".json"), JSON.stringify({
    id: rulerChat, preset: greetingPreset, name: "Paged ruler", updated_at: new Date().toISOString(),
    messages: rulerBlocks.map((block) => ({ role: block.kind === "user" ? "user" : "assistant", content: block.content })),
    blocks: rulerBlocks,
  }));
  assert.ok((await send("select_chat", { preset: greetingPreset, id: rulerChat })).ok());
  await page.getByRole("heading", { name: "Paged ruler", level: 1 }).waitFor();
  await ruler.waitFor();
  await page.waitForFunction((count) => Number(document.querySelector(".transcript-ruler")?.getAttribute("aria-valuemax")) === count, rulerCount);
  const firstQuestion = scrolling.getByText("Ruler question 1.", { exact: true });
  assert.equal(await firstQuestion.count(), 0);
  assert.equal(await ruler.locator("[data-turn]").last().evaluate((tick) =>
    getComputedStyle(tick).transitionTimingFunction), "ease-in-out, ease-in-out, ease-in-out");
  await ruler.press("Home");
  await firstQuestion.waitFor();
  await scrolling.locator("strong").filter({ hasText: /^First paged answer$/ }).waitFor();
  await page.waitForFunction(() => document.querySelector(".transcript-ruler").getAttribute("aria-valuenow") === "1" &&
    document.querySelector(".transcript").scrollTop === 0 &&
    document.querySelectorAll(".transcript-ruler [data-active=true]").length > 1);
  await ruler.press("End");
  await page.waitForFunction((count) => Number(document.querySelector(".transcript-ruler")?.getAttribute("aria-valuenow")) === count, rulerCount);
  const math = page.locator(".assistant-reply").filter({ hasText: "Math fixture follows." });
  await math.locator(".katex").last().waitFor({ state: "attached" });
  assert.equal(await math.locator(".katex").count(), 5);
  assert.equal(await math.locator(".katex-display").count(), 3);
  assert.equal(await math.locator("math").count(), 5);
  assert.equal(await math.locator("code").getByText("$x^2$", { exact: true }).count(), 1);
  assert.match(await math.innerText(), /Prices are \$5 and \$10/);
  const longReplyChat = "ecb5cbb7-5779-4d57-9d3b-daf3af6f6f3a";
  const olderPrompt = "This request is on an older transcript page.";
  await writeFile(join(rulerDirectory, longReplyChat + ".json"), JSON.stringify({
    id: longReplyChat, preset: greetingPreset, name: "Older prompt", title_source: "manual",
    messages: [{ role: "user", content: olderPrompt }, { role: "assistant", content: "Fixture reply" }],
    blocks: [{ id: "older-prompt", kind: "user", agent: "chat", content: olderPrompt },
      ...Array.from({ length: 100 }, (_, index) => ({ id: "reply-" + index, agent: "ChatAgent", content: "Reply " + index }))],
  }));
  assert.ok((await send("select_chat", { preset: greetingPreset, id: longReplyChat })).ok());
  await page.getByRole("heading", { name: "Older prompt", level: 1 }).waitFor();
  assert.equal(await scrolling.getByText(olderPrompt, { exact: true }).count(), 0);
  // Naming is a normal EnvAgent turn even when the relevant chat message is not on the loaded transcript page.
  await more.click();
  await actions.getByRole("menuitem", { name: "World", exact: true }).click();
  await page.getByRole("heading", { name: "World", exact: true, level: 1 }).waitFor();
  await message.fill("Update the room title from the older transcript.");
  await page.locator(".composer .send-action:enabled").waitFor();
  await message.press("Enter");
  await page.locator(".transcript").getByText("The room title is saved.", { exact: true }).waitFor();
  await stop.waitFor({ state: "hidden" });
  await page.locator(".toolbar-title").getByRole("button", { name: "Back", exact: true }).click();
  await page.getByRole("heading", { name: "Fixture chat", level: 1 }).waitFor();

  // This fixture deliberately finishes the automatic EnvAgent notification without a title.
  // Its branch must retain the draft while the room name remains a localized generic label.
  assert.ok((await send("home", { preset: greetingPreset })).ok());
  await home.getByRole("button", { name: "New chat", exact: true }).click();
  await page.locator(".transcript").getByText("The observatory bell rings.", { exact: true }).waitFor();
  await stop.waitFor({ state: "hidden" });
  const untitledMessage = "Private words for the new branch draft.";
  await message.fill(untitledMessage);
  await page.locator(".composer .send-action:enabled").waitFor();
  await message.press("Enter");
  await page.locator(".user-message").getByText(untitledMessage, { exact: true }).waitFor();
  await page.locator(".transcript .assistant-reply").getByText("The untitled fixture turn is complete.", { exact: true }).waitFor();
  await stop.waitFor({ state: "hidden" });
  await page.getByRole("heading", { name: "New chat", exact: true, level: 1 }).waitFor();
  await page.locator(".user-message[data-branch-message]").filter({ hasText: untitledMessage }).click({ button: "right" });
  await editBranch.click();
  await page.getByRole("heading", { name: "Branch of New chat", exact: true, level: 1 }).waitFor();
  // Earlier this scenario deliberately expanded the sidebar preset picker.
  // Return to the conversation list before testing the room's sidebar label.
  if (await presetPicker.getAttribute("aria-expanded") === "true") await presetPicker.click();
  await sidebar.getByRole("navigation", { name: "Chats", exact: true }).waitFor();
  await page.locator(".sidebar .room-row[data-current=true] .room-select").getByText("Branch of New chat", { exact: true }).waitFor();
  await page.waitForFunction(text => document.querySelector(".composer textarea")?.value === text, untitledMessage);
  assert.equal(await page.locator(".sidebar .room-select").filter({ hasText: untitledMessage }).count(), 0);
  const branchPage = await send("library_page", { preset: greetingPreset, offset: 0, limit: 100 });
  assert.ok(branchPage.ok());
  assert.ok((await branchPage.json()).items.some(item => item.name === "" && item.untitled_branch === true && item.ensemble === false));
  const chatSearch = sidebar.getByRole("searchbox", { name: "Search chats", exact: true });
  await chatSearch.fill(untitledMessage);
  await sidebar.locator(".room-list .room-select").getByText("New chat", { exact: true }).waitFor();
  assert.equal(await sidebar.locator(".room-list .room-select").filter({ hasText: untitledMessage }).count(), 0);
  await chatSearch.fill("");

  // A name entered before the first user turn must suppress automatic naming.
  assert.ok((await send("home", { preset: greetingPreset })).ok());
  await home.getByRole("button", { name: "New chat", exact: true }).click();
  await page.locator(".transcript").getByText("The observatory bell rings.", { exact: true }).waitFor();
  await stop.waitFor({ state: "hidden" });
  await page.locator(".toolbar-rename").click();
  const editor = page.getByRole("dialog", { name: "Chat settings", exact: true });
  const manualName = "My hand-written room title";
  await editor.getByRole("textbox", { name: "Chat name" }).fill(manualName);
  await editor.getByRole("button", { name: "Save", exact: true }).click();
  await page.getByRole("heading", { name: manualName, exact: true, level: 1 }).waitFor();
  const manualFirstMessage = "A first turn in the already named manual fixture.";
  await message.fill(manualFirstMessage);
  await page.locator(".composer .send-action:enabled").waitFor();
  await message.press("Enter");
  await page.locator(".user-message").getByText(manualFirstMessage, { exact: true }).waitFor();
  await page.locator(".transcript .assistant-reply").getByText("The manually named fixture turn is complete.", { exact: true }).waitFor();
  await stop.waitFor({ state: "hidden" });
  await page.getByRole("heading", { name: manualName, exact: true, level: 1 }).waitFor();
  assert.ok((await send("home", { preset: greetingPreset })).ok());
  await page.locator(".sidebar").getByRole("button", { name: manualName, exact: true }).click();
  await page.getByRole("heading", { name: manualName, exact: true, level: 1 }).waitFor();
  assert.ok(!conversationStartRequests.some(request => JSON.stringify(request.messages).includes(manualFirstMessage)));
}
