import assert from "node:assert/strict";
import test from "node:test";
import { createNavigationRequest } from "./navigationRequest.js";

test("acknowledgement keeps navigation pending until the requested snapshot is shown", async () => {
  const updates = [];
  const request = createNavigationRequest(value => updates.push(value));
  const attempt = { chat: "room" };
  assert.equal(await request.start(attempt, async () => "queued"), "queued");
  assert.equal(request.current, attempt);
  request.complete(attempt);
  assert.deepEqual(updates, [attempt, null]);
});

test("a late failure, snapshot or cancellation cannot clear the next opening", async () => {
  const updates = [];
  let cancelled = 0;
  const request = createNavigationRequest(value => updates.push(value), () => cancelled++);
  const first = { chat: "one" };
  const next = { chat: "two" };
  const deferred = Promise.withResolvers();
  let signal;
  const earlier = request.start(first, initial => {
    signal = initial;
    return deferred.promise;
  });
  await request.start(next, async () => "queued");
  assert.ok(signal.aborted);
  request.cancel(first);
  request.complete(first);
  deferred.reject(new Error("stale error"));
  await earlier;
  assert.equal(cancelled, 1);
  assert.equal(request.current, next);
  assert.deepEqual(updates, [first, next]);
});

test("current errors propagate, disposal aborts without updating the unmounted view", async () => {
  const updates = [];
  const request = createNavigationRequest(value => updates.push(value));
  await assert.rejects(request.start("one", () => { throw Error("offline"); }), /offline/);
  const signal = await request.start("two", async signal => signal);
  request.dispose();
  assert.ok(signal.aborted);
  assert.equal(request.current, undefined);
  assert.deepEqual(updates, ["one", null, "two"]);
});
