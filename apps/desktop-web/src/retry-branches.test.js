import assert from "node:assert/strict";
import test from "node:test";
import { retryBranches, retryStep, retryCandidates } from "./retry-branches.js";

const row = { id: "input", version: "snapshot", retry_index: 1, retry_branches: ["a", "b", "c"] };
const scope = { agent: "chat", room: "b", preset: "preset", conversation: "scene" };

test("retry navigation uses the room, independent of the scene or displayed agent", () => {
  for (const agent of ["chat", "env", "copilot"]) {
    assert.deepEqual(retryBranches(row, { ...scope, agent }), {
      current: "b", index: 1, count: 3, previous: "a", next: "c",
    });
  }
});

test("preset navigation uses the preset and never wraps around", () => {
  const preset = { ...scope, agent: "preset" };
  assert.equal(retryBranches(row, preset), null);
  for (const index of [0, 2]) {
    const current = row.retry_branches[index];
    const branches = retryBranches({ ...row, retry_index: index }, { ...preset, preset: current });
    assert.equal(branches.previous, index === 0 ? undefined : "b");
    assert.equal(branches.next, index === 2 ? undefined : "b");
  }
});

test("incomplete, stale or ambiguous branch metadata never enables navigation", () => {
  for (const retry_branches of [undefined, {}, "abc", ["b"], ["a", "b", "a"], [null, "b"], ["a", "b", 1]])
    assert.equal(retryBranches({ ...row, retry_branches }, scope), null);
  for (const retry_index of [undefined, 0, 3, -1, "1", 1.5])
    assert.equal(retryBranches({ ...row, retry_index }, scope), null);
  for (const key of ["id", "version"])
    assert.equal(retryBranches({ ...row, [key]: "" }, scope), null);
  assert.equal(retryBranches(row, { ...scope, room: "a" }), null);
});

test("navigation keys follow the visual direction, leaving native button keys alone", () => {
  for (const rtl of [false, true]) {
    assert.equal(retryStep("ArrowRight", rtl), rtl ? -1 : 1);
    assert.equal(retryStep("ArrowLeft", rtl), rtl ? 1 : -1);
    for (const key of [" ", "Enter", "PageDown", "Escape", "Tab"]) assert.equal(retryStep(key, rtl), 0);
  }
});

test("retry focus prefers the corresponding footer across page boundaries and rejects unrelated rows", () => {
  const input = { ...row, kind: "user" };
  const footer = { ...row, id: "end", kind: "reply_end", retry_block: input.id };
  const pages = [[input], [footer, { ...row, retry_branches: ["other", "b"] }], [{ id: "tail" }]];
  const anchor = { current: "a", input: false };
  assert.deepEqual(retryCandidates(pages, scope, anchor), [footer, input]);
  assert.deepEqual(retryCandidates(pages, scope, { ...anchor, input: true }), [input, footer]);
  assert.deepEqual(retryCandidates(pages, { ...scope, room: "a" }, anchor), []);
});
