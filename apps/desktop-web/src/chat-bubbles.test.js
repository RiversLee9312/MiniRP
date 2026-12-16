import assert from "node:assert/strict";
import test from "node:test";
import { bubbleReply, bubbleScenes, hasUpdates, readCursors } from "./chatBubbles.js";
import { applyEvents, initial } from "./workspace.js";

const scope = { preset: "campaign", chat: "ship" };
const speech = (id, role = "assistant") => ({ id, role, speaker: "Ari", participant: "a", content: id });
const scene = id => ({ id, name: id, bubble_eligible: true, player_joined: true, recent_messages: [speech(id)] });
const scenes = [scene("deck"), scene("galley"), { ...scene("hold"), player_joined: false },
  { ...scene("private"), private_participant: "a" }, { ...scene("away"), bubble_eligible: undefined }];
const load = (items = scenes) => applyEvents(initial, [
  { kind: "loaded", preset: scope.preset, config: {}, chat: { id: scope.chat, blocks: [] }, ensemble_chats: items },
  { kind: "ensemble_chat_loaded", ...scope, conversation: "deck", blocks: [] },
]);
const post = (id, extra = {}, overrides = {}) => ({
  kind: "ensemble_message", ...scope, conversation: "galley", item: { ...speech(id), ...extra }, ...overrides,
});
const ids = items => items.map(item => item.id);

test("bubbles require explicit presence, exclude debugging and the visible scene, and defer to background Copilot", () => {
  const { ensemble } = load();
  assert.deepEqual(ids(bubbleScenes(ensemble, "", false)), ["deck", "galley"]);
  assert.deepEqual(ids(bubbleScenes(ensemble, "deck", false)), ["galley"]);
  assert.deepEqual(ids(bubbleScenes(ensemble, "galley", true)), ["deck"]);
  assert.deepEqual(bubbleScenes(ensemble, "", true), []);
  assert.deepEqual(bubbleScenes(null, "", false), []);
  assert.deepEqual(bubbleScenes([{ id: "old", player_joined: true }], "", false), []);
  for (const scene of ensemble.slice(2)) assert.equal(scene.recent_messages, undefined);
});

test("background posts are projected without changing the transcript and cannot cross privacy boundaries", () => {
  const state = load();
  const ignored = applyEvents(state, [
    post("other preset", {}, { preset: "other" }), post("other room", {}, { chat: "other" }),
    post("out", {}, { conversation: "away" }), post("debug", {}, { private_participant: "a" }),
    post("hidden", { _harness_hidden: true }), post("tool", { tool: "notes" }),
    post("mail", { plugin_run: "run" }), post("internal", { compaction: true }),
  ]);
  assert.equal(ignored, state);
  const text = "x".repeat(358) + "🚢🚢";
  const updated = applyEvents(state, [post("incoming", {
    content: text, reasoning: "secret", attachments: [{ id: "secret" }], open_ui: "private state",
  })]);
  assert.equal(updated.panes, state.panes);
  assert.equal(state.ensemble[1].recent_messages.length, 1);
  assert.deepEqual(updated.ensemble[1].recent_messages.at(-1), { ...speech("incoming"), content: "x".repeat(358) + "…" });
  const full = applyEvents(updated, [post("visible", { content: text }, { conversation: "deck" })]);
  assert.equal(full.panes.ensemble.at(-1).content, text);
  assert.equal(full.ensemble[0].recent_messages.at(-1).content.length, 359);
});

test("snapshots and live updates stay bounded, refresh without duplicating, and drop departed scenes", () => {
  const events = Array.from({ length: 200 }, (_, index) => post("line" + index));
  const state = applyEvents(load(), [...events, post("line196", { content: "updated" })]);
  const expected = ["line195", "line196", "line197", "line198", "line199"];
  const recent = state.ensemble[1].recent_messages;
  assert.deepEqual(ids(recent), expected);
  assert.equal(recent[1].content, "updated");
  const refresh = items => ({ ...scope, kind: "ensemble_chats", items });
  const hydrated = applyEvents(state, [refresh([{ ...scene("galley"), recent_messages: events.map(item => item.item) }])]);
  assert.deepEqual(ids(hydrated.ensemble[0].recent_messages), expected);
  const left = applyEvents(hydrated, [refresh([{ ...scene("galley"), bubble_eligible: false }]), post("late")]);
  assert.equal(left.ensemble[0].recent_messages, undefined);
  assert.deepEqual(bubbleScenes(left.ensemble, "", false), []);
  assert.deepEqual(bubbleScenes(applyEvents(left, [{ kind: "home", preset: "other" }]).ensemble, "", false), []);
});

test("updates clear only in the active preview or visible scene and never on the player's own reply", () => {
  const start = load();
  const cursors = readCursors(new Map(), start.ensemble);
  assert.equal(hasUpdates(cursors, start.ensemble[1]), false);
  const next = applyEvents(start, [post("incoming"), post("mine", { role: "user" })]);
  const galley = next.ensemble[1];
  assert.equal(hasUpdates(cursors, galley), true);
  assert.equal(readCursors(cursors, next.ensemble, "deck", ""), cursors);
  assert.notEqual(readCursors(cursors, next.ensemble, "deck", "galley"), cursors);
  assert.notEqual(readCursors(cursors, [], "", ""), cursors);
  assert.equal(hasUpdates(readCursors(cursors, next.ensemble, "deck", ""), galley), true);
  assert.equal(hasUpdates(readCursors(cursors, next.ensemble, "deck", "galley"), galley), false);
  assert.equal(hasUpdates(readCursors(cursors, next.ensemble, "galley", ""), galley), false);
  assert.equal(hasUpdates(readCursors(cursors, [], "", ""), galley), false);
  const own = applyEvents(start, [post("mine", { role: "user" })]);
  assert.equal(hasUpdates(cursors, own.ensemble[1]), false);
});

test("quick replies have explicit scope, never transfer drafts or actions and recheck permission before sending", () => {
  const state = { ...load(), draft: { text: "keep", files: [1], action: {} }, busy: true, generating: { chat: true } };
  const command = (changes = {}, id = "galley", text = "  Hello  ", connected = true) =>
    bubbleReply({ ...state, ...changes }, "deck", id, text, "en", connected);
  const expected = { ...scope, agent: "chat", role: "user", conversation: "galley", text: "Hello", locale: "en", quick_reply: true };
  assert.deepEqual(command(), expected);
  assert.deepEqual(command({ roomPause: { room: "other", paused: true } }), expected);
  for (const changes of [
    { roomPause: { room: "ship", paused: true } }, { copilot: { enabled: true } },
    { roomQuestion: { room: "ship" } }, { presetUpgrade: true }, { ensemble: [] }, { chat: "" },
  ]) assert.equal(command(changes), null);
  for (const id of ["private", "hold", "away", "deck", "missing"]) assert.equal(command({}, id), null);
  assert.equal(command({}, "galley", "   "), null);
  assert.equal(command({}, "galley", "Hello", false), null);
  assert.equal(state.draft.text, "keep");
});

test("chat pictures follow the room and scene, including hidden Bubble previews and reset", () => {
  const room = { id: "room-image", mime: "image/png" };
  const picture = { id: "scene-image", mime: "image/png" };
  const sceneUpdate = { kind: "chat_avatar_changed", ...scope, conversation: "galley", avatar: picture };
  const original = load();
  const state = applyEvents(original, [
    { kind: "chats", preset: scope.preset, items: [{ id: scope.chat }] },
    { kind: "chat_avatar_changed", ...scope, avatar: room }, sceneUpdate,
  ]);
  assert.equal(state.avatar, room);
  assert.equal(state.chats[0].avatar, room);
  assert.equal(bubbleScenes(state.ensemble, state.conversation, false)[0].avatar, picture);
  assert.equal(state.ensemble[0], original.ensemble[0]);
  assert.equal(applyEvents(state, [{ ...sceneUpdate, preset: "different" }]), state);
  assert.equal(applyEvents(state, [{ ...sceneUpdate, chat: "different" }]), state);
  const cleared = applyEvents(state, [{ ...sceneUpdate, avatar: null }]);
  assert.equal(cleared.ensemble[1].avatar, null);
  assert.equal(cleared.avatar, room);
  const reopened = applyEvents(cleared, [{ ...sceneUpdate, kind: "ensemble_chat_loaded", blocks: [] }]);
  assert.equal(reopened.ensemble[1].avatar, picture);
  assert.equal(applyEvents(reopened, [{ kind: "loaded", preset: scope.preset, chat: { id: "other", blocks: [] } }]).avatar, null);
});
