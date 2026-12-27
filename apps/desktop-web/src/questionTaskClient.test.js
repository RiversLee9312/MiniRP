import assert from "node:assert/strict";
import test from "node:test";
import { conversationSubmission } from "./conversationSubmission.js";

// This is a synthetic client/transport test, not a substitute for a host smoke.
function questionFixture(pauseType) {
  const questionId = "question-1";
  const taskId = "task-1";
  const execId = "exec-1";
  const events = [];
  let resolveAnswer;
  let state = "asking";
  const answer = new Promise(resolve => { resolveAnswer = resolve; });
  const task = {
    controller: {
      async waitForAnswer() {
        events.push("wait");
        return answer;
      },
      async proceed() {
        assert.equal(state, "answered");
        events.push("proceed");
        state = "proceeded";
      },
    },
  };
  const outbox = {
    async getTask({ id }) {
      assert.equal(id, taskId);
      events.push("getTask");
      return task;
    },
  };
  const api = { Skills: { async open(name) {
    assert.equal(name, "Outbox");
    return outbox;
  } } };
  const files = [{ id: "file-1", name: "notes.txt" }];
  const commands = [];
  const send = async (op, payload) => {
    commands.push({ op, payload });
    if (op !== "answer_room_question") return;
    assert.equal(state, "asking");
    assert.equal(payload.question, questionId);
    state = "answered";
    resolveAnswer({
      kind: "provided", optionId: payload.optionId, text: "North",
      attachments: payload.attachments.map(file => ({ type: "asset", href: `minirp://assets/minirp.attachments/${file.id}` })),
    });
  };
  const actions = conversationSubmission({
    connected: true, role: "chat", copilotInput: true, question: { id: questionId },
    preset: "preset", chat: "room", locale: "en", draft: { text: "unsent", files },
    run: work => work(), setSending() {}, clearSentDraft() {}, send,
  });
  return { questionId, taskId, execId, pauseType, events, api, actions, files, commands,
    get state() { return state; } };
}

for (const pauseType of ["visible", "invisible"]) {
  test(`synthetic ${pauseType} question waits for a decision before proceeding`, async () => {
    const fixture = questionFixture(pauseType);
    // askQuestion returns its task identity; it is distinct from the UI question identity.
    const askResult = { id: fixture.taskId, kind: "question" };
    assert.notEqual(askResult.id, fixture.questionId);
    const outbox = await fixture.api.Skills.open("Outbox");
    const task = await outbox.getTask({ id: askResult.id });
    const waiting = task.controller.waitForAnswer();
    assert.equal(fixture.state, "asking");
    await assert.rejects(task.controller.proceed(), assert.AssertionError);
    await fixture.actions.sendCopilot("", "north", fixture.files);
    const decision = await waiting;
    assert.deepEqual(decision, {
      kind: "provided", optionId: "north", text: "North",
      attachments: [{ type: "asset", href: "minirp://assets/minirp.attachments/file-1" }],
    });
    assert.equal(fixture.commands[0].op, "answer_room_question");
    assert.equal("option" in fixture.commands[0].payload, false);
    assert.equal(fixture.state, "answered");
    await task.controller.proceed();
    assert.equal(fixture.state, "proceeded");
    assert.deepEqual(fixture.events, ["getTask", "wait", "proceed"]);
  });
}

test("synthetic soft-wait continuation reads the matching exec output once before proceed", async () => {
  const fixture = questionFixture("visible");
  const outbox = await fixture.api.Skills.open("Outbox");
  const task = await outbox.getTask({ id: fixture.taskId });
  const waiting = task.controller.waitForAnswer();
  const receipt = { status: "running", timed_out: true, id: fixture.execId, exec: fixture.execId, cursor: 0 };
  assert.equal(receipt.id, receipt.exec);
  await fixture.actions.sendCopilot("", "north", fixture.files);
  const output = [{ type: "result", value: await waiting }];
  const locator = { exec: fixture.execId, cursor: 0, next_cursor: 1 };
  const execOutbox = { async getTask({ id }) {
    assert.equal(id, receipt.id);
    return { async readHistory({ cursor, limit }) {
      const start = Number(cursor);
      return { cursor, items: output.slice(start, start + limit) };
    } };
  } };
  let cursor = receipt.cursor;
  let processed = false;
  async function continueExec(notice) {
    assert.equal(notice.exec, receipt.id);
    assert.equal(notice.cursor, cursor);
    assert.ok(notice.next_cursor >= notice.cursor && notice.next_cursor <= output.length);
    const exec = await execOutbox.getTask({ id: notice.exec });
    const page = await exec.readHistory({ cursor: String(notice.cursor), limit: notice.next_cursor - notice.cursor });
    assert.equal(page.cursor, String(notice.cursor));
    assert.equal(page.items.length, notice.next_cursor - notice.cursor);
    cursor = notice.next_cursor;
    for (const block of page.items) {
      assert.equal(processed, false);
      assert.equal(block.type, "result");
      assert.equal(block.value.optionId, "north");
      assert.equal(block.value.text, "North");
      assert.equal(block.value.attachments[0].href, "minirp://assets/minirp.attachments/file-1");
      processed = true;
      await task.controller.proceed();
    }
  }
  await assert.rejects(continueExec({ ...locator, exec: "other" }), assert.AssertionError);
  await continueExec(locator);
  await assert.rejects(continueExec(locator), assert.AssertionError);
  assert.equal(fixture.state, "proceeded");
  assert.deepEqual(fixture.events, ["getTask", "wait", "proceed"]);
});
