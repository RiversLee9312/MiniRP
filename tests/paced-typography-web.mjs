import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

// Use the real application stylesheet and message components. Control elapsed time so the
// same layout can be inspected halfway through a reveal and after the final frame.
const fixture = `
  import { useState } from "react";
  import { createRoot } from "react-dom/client";
  import { MessageBlock, ReadingAnimationSince } from "./MessageBlock.jsx";
  import { CopilotPanel, ReadingSpeedSetting } from "./CopilotWindow.jsx";
  import "./styles.css";
  import "./EnsembleRoom.css";
  const app = createRoot(document.getElementById("app"));
  const t = key => key;
  const messages = [
    ["npc", "assistant", "Guide", "（指了指北边的山口。）\\n天黑前可以到达山脚下的营地。"],
    ["heading", "assistant", "Scout", "## Follow the eastern trail to the coast"],
    ["chat", "assistant", "", "A long reply from a single conversation."],
    ["player", "user", "Player", "Check the route before we leave."],
    ["manual", "user", "", "Let's follow the marked trail."],
    ["narrator", "system", "World", "The fog slowly clears over the lake."],
  ];
  window.renderSample = (paced, since = -Infinity) => {
    const timing = { reveal_ms: paced ? 60000 : 0, reveal_started: performance.now() - 30000 };
    app.render(<ReadingAnimationSince value={since}><main data-paced={String(paced)}>
      {messages.map(([id, role, speaker, content]) =>
        <MessageBlock key={id} block={{ id, role, speaker, content, ...timing }}
          scope={{ conversation: speaker ? "scene" : "" }} t={t} />)}
      {["compact", "full", "temporary", "detailed"].map(style => <CopilotPanel key={style} t={t} info={{
        status_id: style, status_style: style, status: "Checking the route to the coast.",
        status_reveal_ms: timing.reveal_ms, statusStarted: timing.reveal_started
      }} />)}
    </main></ReadingAnimationSince>);
  };
  window.renderSample(true);
  window.readingSample = "A quiet train arrives. The family 👨‍👩‍👧‍👦 waits beside the café near the platform.";
  window.readingChanges = [];
  function ReadingFixture() {
    const [speed, setSpeed] = useState(16);
    return <ReadingSpeedSetting speed={speed} change={value => { window.readingChanges.push(value); setSpeed(value); }}
      t={key => key === "room_reading_sample" ? window.readingSample : "Reading speed"} />;
  }
  window.renderReadingSpeed = () => app.render(<ReadingFixture />);
`;
await withWebFixture(fixture, async page => {
  const selector = ".message p, .message h2, .copilot-full-reply";
  const measure = () => page.locator(selector).evaluateAll(elements => elements.map(element => {
    const { fontSize, lineHeight, fontWeight } = getComputedStyle(element);
    return { style: [fontSize, lineHeight, fontWeight], text: element.textContent };
  }));
  await page.locator(".message h2").waitFor();
  await page.evaluate(() => document.fonts.ready);
  const partial = await measure();
  await page.evaluate(() => window.renderSample(false));
  await page.locator('main[data-paced="false"]').waitFor();
  const complete = await measure();
  assert.equal(partial.length, 10);
  assert.equal(complete.length, 10);
  assert.deepEqual(complete.at(-1), complete.at(-2));
  partial.forEach(({ style, text }, i) => {
    assert.ok(text.length > 0 && text.length < complete[i].text.length, "Expected a partial message at " + i);
    assert.deepEqual(style, complete[i].style, "Typography changed at " + i);
  });
  await page.evaluate(() => window.renderSample(true, null));
  await page.locator('main[data-paced="true"]').waitFor();
  assert.deepEqual(await measure(), complete, "Disabling reading must immediately show the complete message and status");
  console.log("Paced typography passed for " + partial.length + " message and status variants.");

  await page.setViewportSize({ width: 320, height: 640 });
  await page.evaluate(() => window.renderReadingSpeed());
  const slider = page.getByRole("slider", { name: "Reading speed" });
  const preview = page.locator(".room-reading p > span:last-child");
  const sample = await page.evaluate(() => window.readingSample);
  const visible = () => preview.textContent();
  const waitPartial = () => page.waitForFunction(sample => {
    const text = document.querySelector(".room-reading p > span:last-child")?.textContent;
    return text?.length > 5 && text.length < sample.length;
  }, sample);
  const waitFull = () => page.waitForFunction(sample =>
    document.querySelector(".room-reading p > span:last-child")?.textContent === sample, sample);

  await waitPartial();
  const prefix = await visible();
  const height = (await page.locator(".room-reading p").boundingBox()).height;
  const box = await slider.boundingBox();
  const y = box.y + box.height / 2;
  await page.mouse.move(box.x + box.width * .17, y);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width * .55, y);
  await page.mouse.move(box.x + box.width * .95, y);
  assert.ok((await visible()).startsWith(prefix), "Dragging must preserve the revealed prefix");
  assert.ok(Number(await slider.inputValue()) > 60);
  assert.equal(await page.evaluate(() => window.readingChanges.length), 0);
  await waitFull();
  await page.waitForTimeout(1250);
  assert.equal(await visible(), sample, "A completed preview must remain visible during the drag");
  assert.equal((await page.locator(".room-reading p").boundingBox()).height, height);
  await page.mouse.up();
  assert.deepEqual(await page.evaluate(() => window.readingChanges), [Number(await slider.inputValue())]);
  await waitPartial();
  await waitFull();
  await waitPartial();

  await page.emulateMedia({ reducedMotion: "reduce" });
  await waitFull();
  await page.waitForTimeout(1100);
  assert.equal(await visible(), sample);
  console.log("Reading-speed preview preserves progress, holds during dragging, loops, and respects reduced motion.");
});
