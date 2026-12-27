import assert from "node:assert/strict";
import test from "node:test";
import { applyEvents, clearSubmittedDraft, initial, pluginPermissions, prependHistory } from "./workspace.js";
import { roomDisplayTitle } from "./workspaceRoom.js";

test("plugin permission confirmation compares typed origins by value", () => {
  const installed = { permissions: ["http"], network: [{type: "web", href: "https://fixture.invalid"}] };
  const incoming = { permissions: ["http"], network: [
    {type: "web", href: "https://fixture.invalid"}, {type: "web", href: "https://other.invalid"}
  ] };
  const existing = new Set(pluginPermissions(installed));
  assert.deepEqual(pluginPermissions(incoming), ["http", "https://fixture.invalid", "https://other.invalid"]);
  assert.deepEqual(pluginPermissions(incoming).filter(permission => !existing.has(permission)), ["https://other.invalid"]);
});

const block = (id, agent = "ChatAgent") => ({ id, agent, content: id });
const loaded = (id, blocks) => ({ kind: "loaded", preset: "fixture-preset", config: {}, chat: { id, blocks },
  history: { chat: "before-chat", env: "before-env", preset: null } });

test("room titles come from the saved name and title events rather than drafts or message previews", () => {
  const first = loaded("room", [{ id: "first", kind: "user", content: "Private message preview" }]);
  first.chat.name = "";
  first.chat.display_name = "Private message preview";
  first.chat.untitled_branch = true;
  first.draft = { text: "Private branch draft" };
  const opened = applyEvents(initial, [first]);
  const t = (key, name) => ({ new_chat: "New chat", new_room: "New room", branch_title: `Branch of ${name}` })[key];
  assert.equal(opened.title, "");
  assert.equal(Object.hasOwn(opened, "chatPreview"), false);
  assert.equal(roomDisplayTitle(opened.title, false, opened.untitledBranch, t), "Branch of New chat");
  assert.equal(roomDisplayTitle("", true, true, t), "Branch of New room");
  assert.equal(roomDisplayTitle("", false, false, t), "New chat");
  const named = applyEvents(opened, [{ kind: "title", id: "room", name: "Generated topic" }]);
  assert.equal(named.title, "Generated topic");
  assert.equal(named.untitledBranch, false);
  const branch = loaded("branch", first.chat.blocks);
  branch.chat.name = "Branch of Generated topic";
  branch.draft = first.draft;
  const branched = applyEvents(named, [branch]);
  assert.equal(branched.title, "Branch of Generated topic");
  assert.equal(roomDisplayTitle(branched.title, false, branched.untitledBranch, t), "Branch of Generated topic");
  const reopened = applyEvents(branched, [first]);
  assert.equal(reopened.title, "");
});

test("mixed room rows use each room's mode for localized unnamed branch titles", () => {
  const t = (key, name) => ({ new_chat: "New chat", new_room: "New room", branch_title: `Branch of ${name}` })[key];
  const ensemble = { id: "room", name: "", ensemble: true, untitled_branch: true };
  const ordinary = { id: "chat", name: "", ensemble: false, untitled_branch: false };
  const opened = loaded(ensemble.id, []);
  opened.chat.name = ensemble.name;
  opened.chat.untitled_branch = ensemble.untitled_branch;
  opened.ensemble_chats = [];
  const state = applyEvents(initial, [opened, { kind: "chats", preset: opened.preset, items: [ensemble, ordinary] }]);
  const display = item => roomDisplayTitle(item.name, item.ensemble, item.untitled_branch, t);
  assert.deepEqual(state.chats.map(display), ["Branch of New room", "New chat"]);
  assert.equal(roomDisplayTitle(state.title, state.ensemble !== null, state.untitledBranch, t), display(state.chats[0]));
  const named = applyEvents(state, [{ kind: "title", id: ordinary.id, name: "Saved chat" }]);
  assert.deepEqual(named.chats.map(display), ["Branch of New room", "Saved chat"]);
});

test("a send receipt clears only the submitted draft contents", () => {
  const file = { id: "first" };
  const newFile = { id: "second" };
  const other = { text: "Other room", files: [], action: null };
  const sent = { text: "First draft", files: [file], action: { type: "first" } };
  const latest = { text: "New draft", files: [file, newFile], action: { type: "second" } };
  assert.deepEqual(clearSubmittedDraft({ a: latest, b: other }, "a", sent), {
    a: { ...latest, files: [newFile] }, b: other,
  });
  assert.deepEqual(clearSubmittedDraft({ a: sent }, "a", { ...sent, text: null, action: null }),
    { a: { ...sent, files: [] } });
  assert.deepEqual(clearSubmittedDraft({ a: sent }, "a", sent), { a: { text: "", files: [], action: null } });
});

test("one room agent finishing preserves the other agent's active turn", () => {
  const state = applyEvents(initial, [
    { kind: "generating", agent: "chat", value: true },
    { kind: "generating", agent: "env", value: true },
    { kind: "generating", agent: "env", value: false },
  ]);
  assert.deepEqual(state.generating, { chat: true, env: false });
});

test("a live world announcement keeps its preset speaker in the chat pane", () => {
  const first = applyEvents(initial, [loaded("room", [])]);
  const state = applyEvents(first, [
    { kind: "system", agent: "chat", block: "announcement", speaker: "Narrator", text: "The shutters open." },
  ]);
  assert.equal(state.panes.chat[0].speaker, "Narrator");
  assert.equal(state.panes.chat[0].content, "The shutters open.");
});

test("older pages retain chronological order, reject stale scope and overlap, and keep live blocks separate", () => {
  const first = applyEvents(initial, [loaded("room", [block("last"), block("env", "EnvAgent")])]);
  const version = first.history.chat.version;
  assert.equal(first.history.env.before, "before-env");
  const middle = prependHistory(first, "chat", version, "before-chat", {
    blocks: [block("middle"), block("last"), block("middle")], before: "before-middle",
  });
  const complete = prependHistory(middle, "chat", version, "before-middle", { blocks: [block("first")], before: null });
  assert.deepEqual(complete.history.chat.pages.map((items) => items.map((item) => item.id)), [["first"], ["middle"]]);
  assert.equal(complete.history.chat.before, null);
  assert.equal(complete.panes.chat, first.panes.chat);
  assert.equal(complete.panes.env, first.panes.env);
  assert.equal(prependHistory(complete, "chat", version, "before-middle", { blocks: [], before: null }), complete);

  const switched = applyEvents(middle, [loaded("other-room", [block("other")])]);
  assert.equal(prependHistory(switched, "chat", version, "before-chat", { blocks: [block("stale")], before: null }), switched);
  assert.deepEqual(switched.history.chat.pages, []);
});

test("one streamed batch retains untouched items and updates loaded historical cards without duplicating live rows", () => {
  const first = applyEvents(initial, [loaded("room", [block("open"), block("live")])]);
  const history = prependHistory(first, "chat", first.history.chat.version, "before-chat", {
    blocks: [{ ...block("card"), open_ui: "fixture", open_ui_state: { value: "before" } }], before: null,
  });
  const second = applyEvents(history, [
    { kind: "delta", block: "live", text: " a", agent: "ChatAgent" },
    { kind: "delta", block: "live", text: " b", agent: "ChatAgent" },
    { kind: "delta", block: "new", text: "new", agent: "ChatAgent" },
    { kind: "delta", block: "new", text: " reply", agent: "ChatAgent" },
    { kind: "open_ui_card_update", block: "card", open_ui_state: { value: "updated" }, agent: "ChatAgent" },
    { kind: "open_ui_card_update", block: "unloaded", open_ui_state: { value: "unseen" }, agent: "ChatAgent" },
  ]);
  assert.deepEqual(second.panes.chat.map((item) => item.content), ["open", "live a b", "new reply"]);
  assert.equal(second.panes.chat[0], history.panes.chat[0]);
  assert.equal(history.panes.chat[1].content, "live");
  assert.deepEqual(second.history.chat.pages[0][0].open_ui_state, { value: "updated" });
  assert.deepEqual(history.history.chat.pages[0][0].open_ui_state, { value: "before" });
});

test("tool titles and cards refresh only known scoped rows while stable tool data stays intact", () => {
  const first = applyEvents(initial, [loaded("room", [])]);
  const history = prependHistory(first, "chat", first.history.chat.version, "before-chat", {
    blocks: [{ id: "tool", agent: "ChatAgent", tool: "set_value", arguments: '{"path":"name"}', result: "old",
      tool_title: "Edit preset field", skill_title: "Settings", plugin_sequence: 7 }], before: null,
  });
  const updated = applyEvents(history, [
    { kind: "tool_start", block: "live", name: "configure_date", tool_title: "Configure date", skill_title: "Calendar",
      arguments: "{}", agent: "ChatAgent" },
    { kind: "tool_end", block: "live", name: "configure_date", text: "{\"ok\":true}", agent: "ChatAgent" },
    { kind: "tool_trace_update", block: "tool", chat: "room", preset: "fixture-preset", agent: "ChatAgent", plugin_sequence: 7,
      tool_title: "Modifier le champ", skill_title: "Paramètres", tool_arguments_ui: { title: "Champ" }, tool_result_ui: null },
    { kind: "tool_trace_update", block: "tool", chat: "wrong", preset: "fixture-preset", agent: "ChatAgent", tool_title: "Wrong room" },
    { kind: "tool_trace_update", block: "unknown", chat: "room", preset: "fixture-preset", agent: "ChatAgent", tool_title: "Unknown" },
  ]);
  assert.deepEqual(updated.history.chat.pages[0][0], {
    id: "tool", agent: "ChatAgent", tool: "set_value", arguments: '{"path":"name"}', result: "old",
    tool_title: "Modifier le champ", skill_title: "Paramètres", plugin_sequence: 7,
    tool_arguments_ui: { title: "Champ" }, tool_result_ui: null,
  });
  assert.equal(updated.panes.chat.length, 1);
  assert.equal(updated.panes.chat[0].tool_title, "Configure date");
  assert.equal(updated.panes.chat[0].skill_title, "Calendar");
  assert.equal(updated.panes.chat[0].result, '{"ok":true}');
});

test("live worker traces stay in preset activity and a late start cannot reopen a completed tool", () => {
  const first = applyEvents(initial, [loaded("room", [])]);
  const live = applyEvents(first, [
    { kind: "tool_start", block: "chat-worker", agent: "TemporaryAgent", plugin_run: "chat-run",
      plugin_agent: "chat-worker-id", parent_agent: "ChatAgent", name: "search", arguments: "{}" },
    { kind: "tool_start", block: "preset-worker", agent: "TemporaryAgent", plugin_run: "preset-run",
      plugin_agent: "preset-worker-id", parent_agent: "PresetAgent", name: "search", arguments: "{}" },
    { kind: "tool_end", block: "late-end", agent: "ChatAgent", name: "search", text: "{\"total\":0}" },
    { kind: "tool_start", block: "late-end", agent: "ChatAgent", name: "search", arguments: "{}" },
  ]);
  assert.deepEqual(live.panes.chat.map((item) => item.id), ["late-end"]);
  assert.deepEqual(live.panes.preset.map((item) => item.id), ["chat-worker", "preset-worker"]);
  assert.equal(live.panes.chat[0].tool, "search");
  assert.equal(live.panes.chat[0].running, false);
  assert.equal(live.panes.chat[0].result, '{"total":0}');
});

test("live retry metadata reaches both the input and the reply before a reload", () => {
  const variants = { retry_branches: ["origin", "room"], retry_index: 1, agent: "chat", chat: "room" };
  for (const kind of ["user", "system"]) {
    const workspace = applyEvents(initial, [loaded("room", []),
      { ...variants, kind, block: "input", text: "A turn", version: "before" },
      { ...variants, kind: "reply_end", block: "reply", retry_block: "input", version: "after" },
    ]);
    assert.equal(workspace.panes.chat.length, 2);
    for (const row of workspace.panes.chat) {
      assert.deepEqual(row.retry_branches, variants.retry_branches);
      assert.equal(row.retry_index, 1);
    }
  }
});

test("a queued interjection retains its marker when the native user block replaces the preview", () => {
  const first = applyEvents(initial, [loaded("room", [])]);
  const preview = applyEvents(first, [{ kind: "steer_queued", chat: "room", preset: "fixture-preset",
    item: { id: "steer", kind: "user", agent: "chat", content: "One more detail" } }]);
  const confirmed = applyEvents(preview, [{ kind: "user", block: "steer", text: "One more detail", agent: "chat" }]);
  assert.equal(confirmed.panes.chat.length, 1);
  assert.equal(confirmed.panes.chat[0].interjection, true);
});

test("finishing compaction settles reasoning streamed into the same block", () => {
  const workspace = applyEvents(initial, [
    { kind: "context_trace", block: "compaction", running: true },
    { kind: "delta", block: "compaction", type: "reasoning", text: "Summarizing" },
    { kind: "context_trace", block: "compaction", running: false, text: "Original history retained", compaction_failed: true },
  ]);
  const [block] = workspace.panes.chat;
  assert.equal(block.running, false);
  assert.equal(block.streaming, false);
  assert.equal(block.reasoning, "Summarizing");
  assert.equal(block.compaction_failed, true);
});

test("legacy upgrade hints follow the selected preset and installed plugins independently", () => {
  const home = (preset, upgrade_required) => ({ kind: "home", preset, config: {}, upgrade_required });
  const legacy = applyEvents(initial, [home("old", true), { kind: "plugins", upgrade_required: true }]);
  assert.equal(legacy.presetUpgrade, true);
  const verified = applyEvents(legacy, [{ kind: "preset_config", preset: "old", config: {}, upgrade_required: false }]);
  assert.equal(verified.presetUpgrade, false);
  assert.equal(verified.pluginUpgrade, true);
  const fresh = applyEvents(legacy, [home("new", false),
    { kind: "preset_config", preset: "old", config: {}, upgrade_required: true }]);
  assert.equal(fresh.presetUpgrade, false);
  assert.equal(fresh.pluginUpgrade, true);
  assert.equal(applyEvents(fresh, [{ kind: "plugins", items: [] }]).pluginUpgrade, false);
});

test("a late editor snapshot cannot redirect a different preset or unlock it", () => {
  const state = applyEvents(initial, [{ kind: "home", preset: "current", config: {}, upgrade_required: true }]);
  const opened = { kind: "preset_opened", preset: "old", request: "r1", config: {}, blocks: [] };
  assert.equal(applyEvents(state, [opened]), state);
  const pending = applyEvents(state, [{ ...opened, preset: "current", upgrade_required: true }]);
  assert.equal(pending.presetRequest, "r1");
  assert.equal(pending.presetRecoveryPending, true);
  const recovery = { kind: "run_recovery", preset: "current", agent: "preset", available: true, preset_upgrade: true };
  assert.equal(applyEvents(pending, [{ ...recovery, preset: "old" }]), pending);
  const paused = applyEvents(pending, [recovery]);
  assert.equal(paused.upgradePaused, true);
  assert.equal(paused.presetRecoveryPending, false);
  assert.equal(applyEvents(paused, [{ ...recovery, available: false }]).upgradePaused, false);
});

test("a submitted upgrade never tags the next draft", () => {
  const sent = { text: "upgrade", files: [], action: null, upgrade: true };
  const next = clearSubmittedDraft({ p: { ...sent, text: "follow-up" } }, "p", sent);
  assert.deepEqual(next.p, { text: "follow-up", files: [], action: null });
});

test("startup stays locked through failure, retry and completion until the host is ready", () => {
  const update = (completed, failed = 0) => ({ kind: "storage_migration", completed, total: 10, failed });
  let state = initial;
  for (const event of [update(0), update(5), update(10, 1), update(0), update(10)]) {
    state = applyEvents(state, [event]);
    assert.equal(state.ready, false);
    assert.deepEqual(state.migration, { completed: event.completed, total: 10, failed: event.failed });
  }
  state = applyEvents(state, [{ kind: "ready", preset: "fixture", config: {} }, update(8)]);
  assert.equal(state.ready, true);
  assert.equal(state.migration, null);
});
