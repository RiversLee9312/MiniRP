import assert from "node:assert/strict";
import test from "node:test";
import { applyEvents, initial, prependHistory } from "./workspace.js";

const scope = { preset: "preset", chat: "room" };
const scene = "kitchen";
const privateChat = "private-alice";
test("opening a single chat without ensemble metadata clears the previous room", () => {
  const next = applyEvents(initial, [room(), { kind: "loaded", preset: scope.preset, config: {}, chat: { id: "single", blocks: [] } }]);
  assert.equal(next.ensemble, null);
});
const speech = (id, content = id) => ({ id, role: "assistant", agent: "chat", content });
const room = (privateInStory = true) => ({
  kind: "loaded", preset: scope.preset, config: { chat_mode: "ensemble" },
  chat: { id: scope.chat, blocks: [] },
  ensemble_chats: [{ id: scene }, { id: "porch" }], private_in_story: privateInStory,
});
const opened = (id, fields = {}) => ({
  kind: "ensemble_chat_loaded", ...scope, conversation: id, blocks: [], ...fields,
});
const activity = (participant, conversation, running = true) => ({
  kind: "ensemble_activity", ...scope, conversation, participant, speaker: participant, running,
});
const speakers = (state, conversation) => Object.values(state.ensembleActivity[conversation] || {}).map((person) => person.speaker);

test("public scenes show posted words while excluding trace snapshots, live frames, and older trace rows", () => {
  const start = applyEvents(initial, [room(), opened(scene, {
    blocks: [speech("opening"), { id: "initial-tool", tool: "inspect" }, { ...speech("retained"), reasoning: "private" }],
    history: { ensemble: "before" },
  })]);
  const live = applyEvents(start, [
    { kind: "delta", ...scope, conversation: scene, block: "streamed", agent: "ChatAgent", text: "unposted" },
    { kind: "tool_end", ...scope, conversation: scene, block: "tool", agent: "ChatAgent", text: "diagnostics" },
    { kind: "ensemble_message", ...scope, conversation: scene, item: speech("said", "Hello there!") },
  ]);
  const next = prependHistory(live, "ensemble", live.history.ensemble.version, "before", {
    blocks: [{ id: "old-tool", tool: "read_notes" }, speech("older")], before: null,
  });
  assert.deepEqual(next.panes.ensemble, [speech("opening"), speech("retained"), speech("said", "Hello there!")]);
  assert.deepEqual(next.history.ensemble.pages, [[speech("older")]]);
  assert.equal(next.history.ensemble.before, null);
});

test("actor status follows the selected scene and clears when an actor finishes or opens a new room", () => {
  const first = applyEvents(initial, [
    room(), activity("Ari", scene), activity("Kai", "porch"),
    activity("Dana", privateChat),
    { ...activity("Unrelated", scene), chat: "other-room" },
  ]);
  assert.deepEqual(speakers(first, scene), ["Ari"]);
  assert.deepEqual(speakers(first, "porch"), ["Kai"]);
  const current = applyEvents(first, [
    opened(scene, { activity: [activity("Luz", scene)] }),
    activity("Ari", scene, false),
    activity("Kai", "porch", false),
  ]);
  assert.deepEqual(speakers(current, current.conversation), ["Luz"]);
  const idle = applyEvents(current, [activity("Luz", scene, false)]);
  assert.deepEqual(speakers(idle, idle.conversation), []);
  assert.deepEqual(applyEvents(first, [room()]).ensembleActivity, {});
});

test("a private chat shows messages using the same projection as other chats", () => {
  const start = applyEvents(initial, [room(false), opened(scene, { blocks: [speech("public")] })]);
  const direct = applyEvents(start, [
    opened(privateChat, { private_participant: "alice", private_in_story: false, blocks: [{ id: "tool", tool: "inspect" }] }),
    { kind: "delta", ...scope, conversation: privateChat, block: "thought", type: "reasoning", text: "Debugging" },
    { kind: "ensemble_message", ...scope, conversation: scene, item: speech("not-private") },
    { kind: "ensemble_message", ...scope, conversation: privateChat, item: speech("in-chat") },
  ]);
  assert.equal(direct.privateParticipant, "alice");
  assert.deepEqual(direct.panes.ensemble.map((block) => block.id), ["in-chat"]);
  const back = applyEvents(direct, [opened("")]);
  assert.equal(back.privateParticipant, "");
  assert.deepEqual(back.panes.ensemble, []);
});

test("world activity survives camera switches and live reveals keep their elapsed time", () => {
  const live = { ...speech("live", "Check the relay"), reveal_ms: 3000, reveal_elapsed_ms: 1200 };
  const current = applyEvents(initial, [room(), activity("EnvAgent", ""), opened(scene, {
    copilot_camera: true, blocks: [live],
  })]);
  const message = current.panes.ensemble[0];
  const elapsed = performance.now() - message.reveal_started;
  assert.ok(elapsed >= 1200 && elapsed < 2500);
  assert.deepEqual(speakers(current, ""), ["EnvAgent"]);
  const otherScene = applyEvents(current, [opened("porch", { activity: [] })]);
  assert.deepEqual(speakers(otherScene, ""), ["EnvAgent"]);
  assert.deepEqual(speakers(applyEvents(otherScene, [activity("EnvAgent", "", false)]), ""), []);
});

test("network recovery belongs to one loaded room independently of manual pause", () => {
  const state = applyEvents(initial, [room(), { kind: "room_pause", ...scope, paused: true },
    { kind: "room_network", ...scope, state: "failed" }]);
  assert.equal(state.roomNetwork, "failed");
  const ignored = applyEvents(state, [{ kind: "room_network", ...scope, chat: "other", state: "" }]);
  assert.equal(ignored.roomNetwork, "failed");
  const recovered = applyEvents(ignored, [{ kind: "room_network", ...scope, state: "retrying" },
    { kind: "room_network", ...scope, state: "" }]);
  assert.equal(recovered.roomNetwork, "");
  assert.equal(recovered.roomPause.paused, true);
});
