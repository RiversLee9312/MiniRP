import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
  import { createRoot } from "react-dom/client";
  import { flushSync } from "react-dom";
  import { WorkspaceComposer } from "./WorkspaceComposer.jsx";
  import { translator } from "./i18n.js";
  import "./styles.css";

  const root = createRoot(document.getElementById("app"));
  const t = translator("en");
  const scope = { preset: "preset", chat: "room", conversation: "scene" };
  const base = { t, role: "chat", scope, draft: { text: "", files: [] }, changeDraft() {}, chooseFiles() {},
    connected: true, sending: false, busy: false, privateChat: false, ensembleRoom: false, framedComposer: true,
    copilotInput: true, roomQuestion: null, sendRoomAnswer() {}, sendCopilot() {}, submit() {}, pluginTypes: [],
    attachmentType: "", setAttachmentType() {}, settings: null, saveSettings() {}, run: job => job(),
    setDialog() {}, generating: false, professionalMode: false, stop() {}, preset: "preset", pluginProjects: null };
  window.show = (info) => flushSync(() => root.render(
    <WorkspaceComposer {...base} question={info.question} questionPanel={info} />));
  window.show({});
`;

await withWebFixture(fixture, async page => {
  const replyLabel = "Copilot is responding…";
  const show = info => page.evaluate(state => window.show(state), info);
  const placeholder = page.locator(".copilot-response-placeholder");
  const activity = page.locator(".copilot-activity");
  await show({ working: true, awaiting_status: true, response_started: true });
  await placeholder.waitFor();

  assert.equal(await page.getByText(replyLabel, { exact: true }).count(), 1,
    "Only the lower activity label should show the replying text");
  assert.equal(await activity.locator(".copilot-activity-label").textContent(), replyLabel);
  assert.ok(await activity.evaluate(element => element.classList.contains("copilot-status-pending")));
  assert.equal(await activity.locator(".loading-indicator").count(), 1);
  assert.equal(await placeholder.getAttribute("role"), "status");
  assert.equal(await placeholder.locator(".loading-status-title").count(), 0);
  assert.equal(await placeholder.locator(".loading-status-copy").count(), 0);
  const glyph = placeholder.locator(".loading-indicator");
  assert.equal(await glyph.count(), 1);
  const glyphBox = await glyph.boundingBox();
  assert.ok(glyphBox.width > 0 && glyphBox.height > 0);
  const progress = placeholder.getByRole("progressbar");
  assert.equal(await progress.getAttribute("aria-label"), replyLabel);
  const placeholderBox = await placeholder.boundingBox();
  assert.ok(Math.abs(placeholderBox.x + placeholderBox.width / 2 -
    (await page.locator(".composer").boundingBox()).x - (await page.locator(".composer").boundingBox()).width / 2) <= 1);

  await show({ working: true, awaiting_status: true, response_started: true, response_acknowledged: true,
    status_id: "progress", status: "Checking the route." });
  await page.locator(".copilot-full-reply").waitFor();
  assert.equal(await placeholder.count(), 0);
  assert.equal(await activity.locator(".copilot-activity-label").textContent(), replyLabel);
  assert.equal(await page.getByText(replyLabel, { exact: true }).count(), 1);

  await show({ question: { id: "first", question: "Where next?", conversation: "lab",
    options: [{ id: "north", text: "North" }, { id: "south", text: "South" }] } });
  await page.locator(".copilot-choice").first().waitFor();
  assert.equal(await placeholder.count(), 0);
  assert.equal(await activity.locator(".copilot-activity-label").textContent(), "Waiting for your answer");
  assert.equal(await page.getByText("Where next?", { exact: true }).count(), 1);
  console.log("Copilot pending keeps one replying label, loading visual/a11y status, updates and questions.");
});
