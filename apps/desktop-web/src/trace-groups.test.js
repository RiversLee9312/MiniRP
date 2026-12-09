import assert from "node:assert/strict";
import test from "node:test";
import { groupTraceRows } from "./trace-groups.js";

test("neighboring activity shares one group across loaded pages and role aliases", () => {
  const prior = [{ id: "think", reasoning: "Check the harbor", agent: "ChatAgent" }];
  const latest = [
    { id: "lookup", tool: "search_library", agent: "chat" },
    { id: "compact", compaction: true, agent: "chat" },
    { id: "answer", reasoning: "Confirmed against the manifest.", content: "The ship arrived.", agent: "ChatAgent" },
  ];
  const rows = groupTraceRows([...prior, ...latest]);
  assert.deepEqual(rows[0].trace.map(block => block.id), ["think", "lookup", "compact", "answer"]);
  assert.equal(rows[1].row.id, "answer");
  assert.equal(rows[1].suppressTrace, true);
});

test("a timestamp, room, character or visible reply ends an activity group", () => {
  const frames = [
    { id: "first", block: { id: "a", tool: "search", participant: "ada" }, branch_conversation: "bridge" },
    { id: "new-time", block: { id: "b", tool: "search", participant: "ada" }, branch_conversation: "bridge" },
    { id: "new-character", block: { id: "c", tool: "search", participant: "bryn" }, branch_conversation: "bridge" },
    { id: "new-scene", block: { id: "d", tool: "search", participant: "bryn" }, branch_conversation: "lab" },
    { id: "mixed", block: { id: "e", reasoning: "Private note", content: "Visible reply", participant: "bryn" }, branch_conversation: "lab" },
  ];
  const rows = groupTraceRows(frames, (frame) => frame.block, (frame) => frame.id === "new-time");
  assert.equal(rows.length, 5);
  assert.deepEqual(rows[3].trace.map(block => block.id), ["d", "e"]);
  assert.equal(rows[4].row.id, "mixed");
});

test("an empty live turn does not split activity after replay", () => {
  const first = { id: "first", agent: "chat", tool: "search" };
  const second = { id: "second", agent: "chat", tool: "fetch" };
  assert.deepEqual(groupTraceRows([first, { id: "blank", agent: "chat", streaming: false }, second]),
    groupTraceRows([first, second]));
});
