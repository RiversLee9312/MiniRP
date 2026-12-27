import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
  import { useState } from "react";
  import { createRoot } from "react-dom/client";
  import { flushSync } from "react-dom";
  import { WorkspaceComposer } from "./WorkspaceComposer.jsx";
  import { useConversationDraft } from "./useConversationDraft.js";
  import { conversationSubmission } from "./conversationSubmission.js";
  import { send } from "./api.js";
  import { translator } from "./i18n.js";
  import "./styles.css";

  const root = createRoot(document.getElementById("app"));
  const t = translator("en");
  function Sample({ info, chat, copilotInput, preset, roomPaused = false }) {
    const [sending, setSending] = useState(false);
    const roomQuestion = info.question?.id === "world" ? info.question : null;
    const scope = { preset, chat, conversation: info.scene || "station" };
    const props = { ...scope, scope, t, role: "chat", connected: true, sending, setSending, roomPaused,
      roomQuestion, copilotInput, question: info.question, questionPanel: info, pluginTypes: [], chooseFiles: () => {},
      framedComposer: copilotInput || !!roomQuestion, run: job => { window.job = job().catch(() => false); } };
    const draft = useConversationDraft(props);
    window.addQuote = draft.quoteReply;
    window.uploadFile = () => draft.addFiles([new File(["draft"], "draft.txt")], []);
    const submission = conversationSubmission({ ...props, ...draft, send });
    return <WorkspaceComposer {...props} {...draft} {...submission} />;
  }
  window.show = (info, chat = "room", copilotInput = true, preset = "preset", roomPaused = false) =>
    flushSync(() => root.render(<Sample {...{ info, chat, copilotInput, preset, roomPaused }} />));
  window.show({});
`;

await withWebFixture(fixture, async page => {
  const editor = page.locator(".composer textarea");
  const draft = "先看看地图";
  await editor.fill(draft);
  const question = id => ({ question: { id, question: "Where next?", conversation: "lab",
    options: [{ id: "north", text: "North" }, { id: "south", text: "South" }] } });
  const progress = { status_id: "progress", status: "Checking the map.", working: true };
  const replying = { working: true, awaiting_status: true, response_started: true };
  const states = [{}, { working: true, scene: "market" }, progress, replying,
    { ...progress, ...replying, response_acknowledged: true },
    { ...progress, ...replying, response_acknowledged: true, status_id: "reading" },
    { waiting_for_characters: true }, { response_queued: true, awaiting_status: true },
    question("first"), question("second"), question("world")];
  await editor.evaluate((field, states) => {
    field.setSelectionRange(1, 3);
    const initial = field.value;
    function show(index) {
      window.show(states[index]);
      if (field !== document.querySelector(".composer textarea") || field !== document.activeElement ||
          field.value !== initial || field.selectionStart !== 1 || field.selectionEnd !== 3)
        throw Error("Lost the active draft in state " + index);
    }
    for (let i = 0; i < states.length; i++) {
      show(i);
      for (let j = i + 1; j < states.length; j++) { show(j); show(i); }
    }
  }, states);

  const requests = [];
  let fail = false;
  await page.route("**/api/command", route => {
    requests.push(route.request().postDataJSON());
    return route.fulfill({ status: fail ? 409 : 200, json: {} });
  });
  const show = (...args) => page.evaluate(args => window.show(...args), args);
  async function settle() {
    await page.evaluate(() => window.job);
    await page.waitForFunction(() => !document.querySelector(".composer .send-action")?.disabled || !document.querySelector(".composer textarea").value);
  }
  await show({});
  await page.evaluate(() => window.addQuote("Unsent note"));
  await page.locator(".quote-attachment").waitFor();
  await show(question("first"));
  await page.evaluate(() => window.addQuote("Answer note"));
  await page.locator(".quote-attachment").nth(1).waitFor();
  await page.locator(".copilot-choice").first().click();
  await settle();
  assert.equal(requests[0].op, "answer_room_question");
  assert.equal(requests[0].question, "first");
  assert.equal(requests[0].optionId, "north");
  assert.equal("option" in requests[0], false);
  assert.equal(requests[0].text, undefined);
  assert.deepEqual(requests[0].attachments.map(file => file.text), ["Answer note"]);
  assert.equal(await page.locator(".quote-attachment").count(), 1);
  await show(replying);
  assert.equal(await editor.inputValue(), draft);
  for (const args of [[{}, "other"], [{}, "room", false], [{}, "room", true, "other"]]) {
    await show(...args);
    assert.equal(await editor.inputValue(), "");
  }
  await show(question("second"));
  assert.equal(await editor.inputValue(), draft);
  fail = true;
  await editor.press("Enter");
  await settle();
  assert.equal(requests.at(-1).op, "answer_room_question");
  assert.equal(requests.at(-1).question, "second");
  assert.equal(requests.at(-1).optionId, undefined);
  assert.equal(requests.at(-1).text, draft);
  assert.deepEqual(requests.at(-1).attachments.map(file => file.text), ["Unsent note"]);
  assert.equal(await editor.inputValue(), draft);
  fail = false;
  await editor.press("Enter");
  await settle();
  await show({});
  assert.equal(await editor.inputValue(), "");
  await editor.fill(draft);
  await show(question("world"));
  await editor.press("Enter");
  await settle();
  assert.equal(requests.at(-1).op, "answer_room_question");
  assert.equal(requests.at(-1).question, "world");
  assert.equal(requests.at(-1).optionId, undefined);
  assert.equal(requests.at(-1).text, draft);
  await show({});
  assert.equal(await editor.inputValue(), "");
  const receipt = Promise.withResolvers();
  const pending = Promise.withResolvers();
  await page.route("**/api/command", async route => {
    pending.resolve(route.request().postDataJSON());
    await receipt.promise;
    await route.fulfill({ json: {} });
  }, { times: 1 });
  await editor.fill("Old message");
  await editor.press("Enter");
  try {
    assert.equal((await pending.promise).question, "");
    await show(question("replacement"));
    await editor.fill("New answer");
  } finally {
    receipt.resolve();
  }
  await settle();
  assert.equal(await editor.inputValue(), "New answer");
  await show({});
  const upload = Promise.withResolvers();
  await page.route("**/api/attachments", route => upload.resolve(route), { times: 1 });
  const uploading = page.evaluate(() => window.uploadFile());
  const route = await upload.promise;
  await show(question("world"));
  await route.fulfill({ json: { files: [{ id: "delayed", name: "draft.txt", mime: "text/plain" }] } });
  await uploading;
  await page.getByText("draft.txt", { exact: true }).first().waitFor({ state: "attached" });
  await page.locator(".copilot-choice").first().click();
  await settle();
  assert.equal(requests.at(-1).op, "answer_room_question");
  assert.equal(requests.at(-1).question, "world");
  assert.equal(requests.at(-1).optionId, "north");
  assert.deepEqual(requests.at(-1).attachments, []);
  await page.getByText("draft.txt", { exact: true }).first().waitFor({ state: "attached" });

  const beforePause = requests.length;
  await editor.fill(draft);
  await show(question("first"), "room", true, "preset", true);
  const pausedChoice = page.locator(".copilot-choice").first();
  assert.equal(await pausedChoice.isDisabled(), true);
  assert.equal(await editor.isDisabled(), true);
  assert.equal(await page.locator(".composer .attach-button").isDisabled(), true);
  assert.equal(await page.locator(".composer .send-action").isDisabled(), true);
  assert.equal(await page.getByText("Resume the room before sending another message.", { exact: true }).count(), 1);
  assert.equal(await page.locator(".composer [aria-disabled='true']").count(), 0);
  await pausedChoice.evaluate(button => button.click());
  await editor.evaluate(field => field.dispatchEvent(new Event("input", { bubbles: true })));
  assert.equal(requests.length, beforePause);
  assert.equal(await editor.inputValue(), draft);
  await show(question("world"), "room", true, "preset", true);
  assert.equal(await page.locator(".copilot-choice").first().isDisabled(), true);
  assert.equal(await page.getByText("Resume the room before sending another message.", { exact: true }).count(), 1);
  await show(question("first"), "room", true, "preset", false);
  assert.equal(await page.locator(".copilot-choice").first().isDisabled(), false);
  assert.equal(await editor.isDisabled(), false);
  await page.locator(".copilot-choice").first().click();
  await settle();
  assert.equal(requests.at(-1).op, "answer_room_question");
  assert.equal(requests.at(-1).question, "first");
  assert.equal(requests.at(-1).optionId, "north");
  console.log("Copilot draft passed all " + states.length * (states.length - 1) + " directed transitions and submissions.");
});
