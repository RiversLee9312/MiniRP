import assert from "node:assert/strict";
import test from "node:test";
import { advanceRoomProgress, retargetRoomProgress } from "./roomMotion.js";

function tick(target, from, to) {
  for (let time = from + 20; time <= to; time += 20) {
    target.value = advanceRoomProgress(target, 20);
  }
  return target.value;
}

test("room progress holds at the last report", () => {
  const progress = retargetRoomProgress(null, .20);
  assert.equal(tick(progress, 0, 9000), .20);
});

test("room progress stays below full while a character is still opening the room", () => {
  const progress = retargetRoomProgress(null, .2);
  const before = tick(progress, 0, 3000);
  const reported = retargetRoomProgress(progress, .75);
  assert.equal(reported.value, before);
  const firstFrame = tick(reported, 3000, 3020);
  assert.ok(firstFrame > before && firstFrame < .75);
  assert.equal(reported.confirmed, .75);
  assert.ok(tick(reported, 3020, 10000) <= .75);
  const ready = retargetRoomProgress(reported, 1);
  assert.equal(ready.confirmed, 1);
  assert.ok(tick(ready, 10000, 12000) > .999);
});

test("plugin weights determine reported progress even when most characters are ready", () => {
  const target = retargetRoomProgress(null, 7 / 17);
  assert.equal(target.confirmed, 7 / 17);
  assert.equal(tick(target, 0, 10000), 7 / 17);
});
