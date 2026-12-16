import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

// Use the real application stylesheet and message components. Control elapsed time so the
// same layout can be inspected halfway through a reveal and after the final frame.
const fixture = `
  import { createRoot } from "react-dom/client";
  import { MessageBlock } from "./MessageBlock.jsx";
  import { CopilotPanel } from "./CopilotWindow.jsx";
  import "./styles.css";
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
  window.renderSample = (paced) => {
    const timing = { reveal_ms: paced ? 60000 : 0, reveal_started: performance.now() - 30000 };
    app.render(<main data-paced={String(paced)}>
      {messages.map(([id, role, speaker, content]) =>
        <MessageBlock key={id} block={{ id, role, speaker, content, ...timing }}
          scope={{ conversation: speaker ? "scene" : "" }} t={t} />)}
      {["compact", "full", "temporary", "detailed"].map(style => <CopilotPanel key={style} t={t} info={{
        status_id: style, status_style: style, status: "Checking the route to the coast.",
        status_reveal_ms: timing.reveal_ms, statusStarted: timing.reveal_started
      }} />)}
    </main>);
  };
  window.renderSample(true);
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
  console.log("Paced typography passed for " + partial.length + " message and status variants.");
});
