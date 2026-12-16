import assert from "node:assert/strict";
import test from "node:test";
import { conversationScope, detailsPath, formatDetails, researchScope } from "./conversation-details.js";

const query = target => Object.fromEntries(new URL(detailsPath(target), "https://example.test").searchParams);
const chat = { agent: "chat", preset: "island", room: "station" };
const scene = { ...chat, conversation: "dock" };

test("details are scoped to a single transcript or reply without sending message bodies", () => {
  assert.deepEqual(query(conversationScope(chat, false)), chat);
  assert.deepEqual(query(conversationScope(chat, true)), { ...chat, agent: "room" });
  assert.deepEqual(query(conversationScope(scene, true, true)), { ...chat, agent: "copilot" });
  assert.deepEqual(query({ ...conversationScope(scene, true), block: "letter&1", content: "private" }),
    { ...scene, agent: "ensemble", block: "letter&1" });
  assert.deepEqual(query({ ...scene, agent: "archive" }), { ...scene, agent: "archive" });
  assert.deepEqual(query({ ...scene, agent: "env" }), { ...chat, agent: "env" });
  const preset = { agent: "preset", room: "", preset: "island", conversation: "" };
  assert.deepEqual(query({ ...preset, block: "reply-end" }), { agent: "preset", preset: "island", block: "reply-end" });
  const help = { agent: "model-help", run: "session" };
  assert.deepEqual(query(help), help);
});

test("browser and search details keep the parent owner and worker identity", () => {
  assert.deepEqual(query(researchScope(chat, "search")), { ...chat, owner: "chat", agent: "search" });
  assert.deepEqual(query(researchScope({ ...chat, agent: "env" }, "browser")), { ...chat, owner: "env", agent: "browser" });
  assert.deepEqual(query(researchScope({ ...scene, participant: "archivist" }, "search/browser")),
    { ...chat, owner: "member", agent: "search/browser", participant: "archivist" });
  assert.deepEqual(query(researchScope({ preset: "island", agent: "preset", run: "first" }, "plugin/browser")),
    { owner: "plugin", agent: "browser", preset: "island", run: "first" });
});

test("usage sums exclude subsets and distinguish the last context from cumulative input", () => {
  const usage = formatDetails({ input_tokens: 10000, output_tokens: 1100, cached_tokens: 100, reasoning_tokens: 50,
    context_window: 8192, context_tokens: 2048, duration_ms: 1250, first_text_ms: 0 }, "de");
  assert.equal(usage.total, "11.100");
  assert.equal(usage.ratio, 0.25);
  assert.equal(usage.used, "2.048");
  assert.equal(usage.capacity, "8.192");
  assert.equal(usage.percent, new Intl.NumberFormat("de", { style: "percent" }).format(0.25));
  assert.equal(usage.tokens[0][3], "100");
  assert.equal(usage.tokens[1][3], "50");
  assert.match(usage.rows[0][1], /^1,25/);
  assert.match(usage.rows[1][1], /^0/);
});

test("missing measurements never become zero or a full usage estimate", () => {
  const legacy = formatDetails({ messages: 1, context_window: 0, context_tokens: null, input_tokens: null,
    duration_ms: -1, first_text_ms: null }, "fa");
  assert.equal(legacy.tokens.length, 0);
  assert.equal(legacy.ratio, null);
  assert.equal(legacy.total, null);
  assert.equal(legacy.used, null);
  assert.equal(legacy.capacity, null);
  assert.deepEqual(legacy.rows, [["details_messages", "۱"]]);
  const zero = formatDetails({ input_tokens: 0, cached_tokens: 0, context_tokens: 0, context_window: 32768 }, "bn");
  assert.equal(zero.total, null);
  assert.equal(zero.ratio, 0);
  assert.equal(zero.tokens[0][1], "০");
  assert.equal(zero.tokens[0][3], "০");
});
