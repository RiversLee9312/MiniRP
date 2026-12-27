import assert from "node:assert/strict";
import test from "node:test";
import { conversationSubmission } from "./conversationSubmission.js";

function fixture(options) {
  const calls = [];
  const actions = conversationSubmission({
    connected: true, role: "chat", draft: { text: "next", files: [] },
    context: value => value, run: work => work(), setSending() {},
    clearSentDraft: () => calls.push("cleared"), send: async operation => calls.push(operation),
    ...options,
  });
  return { calls, ...actions };
}

test("paused conversations use message, while only a running turn takes steer", async () => {
  for (const role of ["chat", "env", "preset"]) {
    for (const generating of [false, true]) {
      const flow = fixture({ role, generating });
      await flow.submit();
      assert.deepEqual(flow.calls, [generating ? "steer" : "message", "cleared"]);
    }
  }
});

test("manual pause protects scene, private, card and Copilot drafts and blocks question answers", async () => {
  for (const options of [{}, { privateChat: true }, { copilotInput: true }]) {
    const flow = fixture({ ensembleRoom: true, roomPaused: true, ...options });
    await flow.submit();
    await flow.submit(false, { text: "card action" });
    assert.deepEqual(flow.calls, []);
  }
  const answer = fixture({ ensembleRoom: true, roomPaused: true, copilotInput: true, question: { id: "question" } });
  await answer.sendCopilot("yes");
  await answer.sendCopilot("", "north");
  const room = fixture({ ensembleRoom: true, roomPaused: true, roomQuestion: { id: "room" } });
  await room.submit();
  await room.sendRoomAnswer("", "north");
  assert.deepEqual(answer.calls, []);
  assert.deepEqual(room.calls, []);
  const active = fixture({ ensembleRoom: true, generating: true });
  await active.submit();
  assert.deepEqual(active.calls, ["message", "cleared"]);
});

test("question answers share answer_room_question with stable option ids and free text", async () => {
  const recorded = [];
  const send = async (op, data) => recorded.push([op, data]);
  const options = { preset: "p", chat: "c", locale: "en", send };
  const files = [{ id: "file" }];
  const copilot = fixture({ ...options, copilotInput: true, question: { id: "q1" },
    draft: { text: "answer", files } });
  await copilot.sendCopilot("answer", undefined, files);
  assert.deepEqual(recorded.pop(), ["answer_room_question",
    { preset: "p", chat: "c", question: "q1", attachments: files, locale: "en", text: "answer" }]);
  await copilot.sendCopilot("", "north", files);
  assert.deepEqual(recorded.pop(), ["answer_room_question",
    { preset: "p", chat: "c", question: "q1", attachments: files, locale: "en", optionId: "north" }]);
  const ordinary = fixture({ ...options, copilotInput: true, draft: { text: "steer", files: [] } });
  await ordinary.sendCopilot("steer", undefined, []);
  assert.deepEqual(recorded.pop(), ["copilot_input",
    { preset: "p", chat: "c", text: "steer", attachments: [], question: "", locale: "en" }]);
  const room = fixture({ ...options, roomQuestion: { id: "r1" }, draft: { text: "room answer", files } });
  await room.submit();
  assert.deepEqual(recorded.pop(), ["answer_room_question",
    { preset: "p", chat: "c", question: "r1", attachments: files, locale: "en", text: "room answer" }]);
  await room.sendRoomAnswer("", "east", []);
  assert.deepEqual(recorded.pop(), ["answer_room_question",
    { preset: "p", chat: "c", question: "r1", attachments: [], locale: "en", optionId: "east" }]);
  const failed = fixture({ ...options, copilotInput: true, question: { id: "q1" },
    send: async () => { throw new Error("offline"); } });
  await assert.rejects(failed.sendCopilot("answer"), /offline/);
  assert.deepEqual(failed.calls, []);
});

test("edited upgrades use one normal preset message with the user's attachments", async () => {
  const messages = [];
  const draft = { upgrade: true, text: "edited request", files: [{ id: "image" }] };
  const options = { role: "preset", draft, upgradeAvailable: true,
    send: async (op, data) => messages.push([op, data]) };
  for (const block of [{ generating: true }, { connected: false }, { sending: true }, { upgradeAvailable: false }]) {
    const blocked = fixture({ ...options, ...block });
    await blocked.submit();
    assert.deepEqual(blocked.calls, []);
  }
  assert.deepEqual(messages, []);
  const flow = fixture(options);
  await flow.submit();
  assert.deepEqual(flow.calls, ["cleared"]);
  assert.equal(messages.length, 1);
  const [[op, data]] = messages;
  assert.equal(op, "message");
  assert.equal(data.preset_upgrade, true);
  assert.equal(data.editor_turn, true);
  assert.equal(data.text, draft.text);
  assert.deepEqual(data.attachments, draft.files);
  const failed = fixture({ ...options, send: async () => { throw new Error("offline"); } });
  await assert.rejects(failed.submit(), /offline/);
  assert.deepEqual(failed.calls, []);
});

test("ordinary input, cards and other agents do not inherit upgrade authority", async () => {
  const send = async (_, data) => assert.equal(data.preset_upgrade, undefined);
  const options = { role: "preset", send, upgradeAvailable: true };
  await fixture(options).submit();
  const draft = { upgrade: true, text: "edited", files: [] };
  await fixture({ ...options, draft }).submit(false, { text: "card" });
  await fixture({ ...options, draft, role: "chat" }).submit();
  await fixture({ ...options, draft }).submit(true);
});
