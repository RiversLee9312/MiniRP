import assert from "node:assert/strict";
import { once } from "node:events";
import { mkdir, readFile } from "node:fs/promises";
import { createServer } from "node:http";
import { extname, resolve, sep } from "node:path";
import { chromium } from "playwright";

const webRoot = resolve(process.argv[2] || "artifacts/desktop/win-x64/wwwroot");
const visualDirectory = process.env.MINIRP_TRACE_VISUAL;
const wallpaper = process.env.MINIRP_TRACE_WALLPAPER && await readFile(process.env.MINIRP_TRACE_WALLPAPER);
async function captureTrace(page, name) {
  if (!visualDirectory) return;
  await mkdir(visualDirectory, { recursive: true });
  await page.screenshot({ path: resolve(visualDirectory, name + ".png") });
}
async function waitForPinnedEdge(summary) {
  await summary.page().waitForFunction(heading => {
    const shell = heading.closest(".transcript-shell");
    const edge = getComputedStyle(shell, "::before");
    const expectedTop = heading.getBoundingClientRect().bottom - shell.getBoundingClientRect().top;
    const workspace = shell.closest(".main");
    const glass = workspace.querySelector(".workspace-heading-glass");
    if (glass) {
      const style = getComputedStyle(glass);
      const tint = getComputedStyle(workspace.querySelector(".workspace-heading-tint"));
      const gap = glass.getBoundingClientRect().bottom - heading.getBoundingClientRect().bottom;
      const fade = Number.parseFloat(style.getPropertyValue("--trace-edge-fade"));
      if (Math.abs(gap - fade) > 1 || !glass.classList.contains("frosted-glass") ||
          !style.backdropFilter.includes("blur(20px)") || !style.maskImage.startsWith("linear-gradient") ||
          !tint.backgroundImage.startsWith("linear-gradient")) return false;
    }
    return heading.parentElement.hasAttribute("data-trace-pinned") &&
      Math.abs(parseFloat(edge.top) - expectedTop) <= 1 &&
      edge.backdropFilter === "blur(10px)" && edge.maskImage.startsWith("linear-gradient") &&
      edge.pointerEvents === "none";
  }, await summary.elementHandle());
}
const preset = "6821369b-7690-4db7-84c9-dbb20a8dfb0c";
const config = { name: "Trace fixture", appearance: { theme_color: "#166957" } };
if (wallpaper) {
  config.appearance.background_url = { type: "asset", href: "minirp://assets/test.appearance/still" };
  config.appearance.background_blur = false;
}
const phrase = "A long field can be inspected without covering adjacent values. ".repeat(72);
const json = '{"precision":1234567890123456789012345,"short":"Nearby","long":' + JSON.stringify(phrase) + ',"precision":2}';
const responseText = "Quote this sentence from the assistant.";
const presentation = {
  program: 'root = Col([Title("Presentation fixture", "md"), Text($data.short)])',
  title: "Display-only fixture", state: { data: { short: "Data from the tool" }, tool: "tool_card", phase: "result" },
};
const blocks = [
  { id: "reasoning", reasoning: ("Fixture thought. 文本 · مثال عربي\n").repeat(92) },
  { id: "between", content: "The next steps use tools." },
  { id: "tool-lead", reasoning: "Preparing the tool.\n".repeat(6) },
  { id: "fallback", tool: "tool_json", arguments: json },
  { id: "presented", tool: "configure_date", tool_title: "Configure the date", skill_title: "Calendar", result: json, tool_result_ui: presentation },
  { id: "restricted", tool: "tool_restricted", result: json, tool_result_ui: {
    ...presentation, program: 'root = Image("/forbidden-image")', title: "Forbidden component fixture",
  } },
  { id: "reply", content: responseText },
];
const events = [
  { kind: "ready", preset, config },
  { kind: "loaded", preset, config, chat: { id: preset, name: "Trace fixture", blocks }, ensemble_chats: null },
];
if (wallpaper) events.unshift({ kind: "plugins", items: [
  { id: "wallpaper", enabled: true, packageName: "test.appearance", presetId: preset, generation: "fixture" },
] });
const commandRequests = [];
const eventClients = new Set();
const publish = (update) => {
  for (const client of eventClients) client.write("data: " + JSON.stringify(update) + "\n\n");
};
let unwantedImageRequest = false;
const types = { ".html": "text/html", ".css": "text/css", ".js": "text/javascript", ".woff2": "font/woff2", ".png": "image/png" };
const server = createServer(async (request, response) => {
  const path = new URL(request.url, "http://localhost").pathname;
  if (path === "/api/events") {
    response.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-cache" });
    response.write("data: " + JSON.stringify(events) + "\n\n");
    eventClients.add(response);
    response.on("close", () => eventClients.delete(response));
    return;
  }
  if (path === "/api/settings") return response.writeHead(200, { "Content-Type": "application/json" }).end("{}");
  if (path === "/api/asset" && wallpaper)
    return response.writeHead(200, { "Content-Type": "image/png" }).end(wallpaper);
  if (path === "/api/command") {
    let body = "";
    for await (const part of request) body += part;
    commandRequests.push(JSON.parse(body).op);
    return response.writeHead(200, { "Content-Type": "application/json" }).end('{"ok":true}');
  }
  if (path === "/forbidden-image") unwantedImageRequest = true;
  if (path.startsWith("/openui/") || path.startsWith("/fonts/")) response.setHeader("Access-Control-Allow-Origin", "*");
  const file = resolve(webRoot, "." + (path === "/" ? "/index.html" : path));
  if (!file.startsWith(webRoot + sep)) return response.writeHead(404).end();
  try {
    const contents = await readFile(file);
    response.writeHead(200, { "Content-Type": types[extname(file)] || "application/octet-stream" }).end(contents);
  } catch { response.writeHead(404).end(); }
});
server.listen(0, "127.0.0.1");
await once(server, "listening");
// Sample rendered heights in both directions; checking only the open attribute
// misses a body that disappears on the first frame of a closing transition.
async function checkToggleMotion(control, target = null) {
  for (let direction = 0; direction < 2; direction++) {
    const samples = await control.evaluate(async (button, selector) => {
      const details = button.parentElement;
      const box = selector ? button.closest(".open-ui-card").querySelector(selector) : details;
      const height = () => selector ? box.getBoundingClientRect().height :
        parseFloat(getComputedStyle(box, "::details-content").blockSize);
      const sizes = [height()];
      button.click();
      const start = performance.now();
      do {
        await new Promise(requestAnimationFrame);
        sizes.push(height());
      } while (performance.now() - start < 650);
      return sizes;
    }, target);
    const low = Math.min(samples[0], samples.at(-1)), high = Math.max(samples[0], samples.at(-1));
    assert.ok(new Set(samples.filter(h => h > low + 1 && h < high - 1)).size >= 3,
      "Expected intermediate trace heights: " + JSON.stringify(samples));
  }
}

let browser;
try {
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  const width = Number(process.env.MINIRP_TRACE_WIDTH) || 640;
  const context = await browser.newContext({ locale: "en-US", viewport: { width, height: 760 },
    colorScheme: process.env.MINIRP_TRACE_DARK ? "dark" : "light",
    permissions: ["clipboard-read", "clipboard-write"] });
  const page = await context.newPage();
  await page.goto("http://127.0.0.1:" + server.address().port);
  if (wallpaper) await page.waitForFunction(() => {
    const image = document.querySelector(".main[data-background=true] .workspace-background:not([hidden])");
    return image?.naturalWidth > 0;
  });
  const trace = page.locator(".trace").filter({ hasText: "Fixture thought." });
  const jumpSequence = await trace.locator(":scope > summary").evaluate(async summary => {
    const scroller = summary.closest(".transcript");
    const shell = scroller.parentElement;
    const visible = () => Boolean(shell.querySelector(".jump"));
    const states = [visible()];
    summary.click();
    for (let frame = 0; frame < 32; frame++) {
      await new Promise(requestAnimationFrame);
      if (states.at(-1) !== visible()) states.push(visible());
    }
    return states;
  });
  assert.deepEqual(jumpSequence, [false, true], "Expanding the latest trace should reveal the button once.");
  await page.locator(".jump").click();
  await page.locator(".jump").waitFor({ state: "hidden" });
  await page.waitForFunction(() => document.querySelector(".trace").clientHeight > 1000);
  assert.equal(await trace.evaluate((details) => {
    const transcript = details.closest(".transcript");
    const viewport = transcript.getBoundingClientRect();
    transcript.scrollTop += details.getBoundingClientRect().top - viewport.top + 180;
    return Math.abs(details.querySelector("summary").getBoundingClientRect().top - viewport.top) < 2;
  }), true);
  const pinnedHeader = trace.locator(":scope > summary");
  await waitForPinnedEdge(pinnedHeader);
  await page.locator(".jump").waitFor();
  assert.equal(await pinnedHeader.evaluate(heading => {
    const transcript = heading.closest(".transcript");
    const shell = transcript.closest(".transcript-shell");
    const footer = getComputedStyle(shell, "::after");
    const composer = shell.parentElement.querySelector(".composer");
    const jump = shell.querySelector(".jump");
    const blurBottom = shell.getBoundingClientRect().bottom - parseFloat(footer.bottom);
    return Math.abs(blurBottom - transcript.getBoundingClientRect().bottom) <= 1 &&
      blurBottom - parseFloat(footer.height) < composer.getBoundingClientRect().top &&
      Number(getComputedStyle(jump).zIndex) > Number(footer.zIndex);
  }), true);
  await captureTrace(page, "pinned-reasoning");
  const pinnedScroll = await trace.evaluate(card => card.closest(".transcript").scrollTop);
  await trace.evaluate(card => { card.closest(".transcript").scrollTop = 0; });
  await page.waitForFunction(card => !card.hasAttribute("data-trace-pinned"), await trace.elementHandle());
  assert.equal(await pinnedHeader.evaluate(summary => getComputedStyle(summary.closest(".transcript-shell"), "::before").content), "none");
  await trace.evaluate((card, top) => { card.closest(".transcript").scrollTop = top; }, pinnedScroll);
  assert.equal(await trace.locator(".trace-reasoning").evaluate((text) =>
    getComputedStyle(text).fontFamily === getComputedStyle(document.body).fontFamily), true);

  await checkToggleMotion(trace.locator(":scope > summary"));

  const group = page.locator(".trace-group");
  await group.locator(":scope > summary").getByText("3 actions", { exact: true }).waitFor();
  assert.equal(await group.locator(".trace-step").count(), 3);
  assert.equal(await group.getAttribute("open"), null);
  await page.locator(".transcript").evaluate((element) => { element.scrollTop = element.scrollHeight; });
  await page.locator(".jump").waitFor({ state: "hidden" });
  const groupedBottom = await group.locator(":scope > summary").evaluate(async (summary) => {
    const list = summary.closest(".transcript");
    let flashed = false;
    summary.click();
    const start = performance.now();
    do {
      await new Promise(requestAnimationFrame);
      flashed ||= Boolean(list.parentElement.querySelector(".jump"));
    } while (performance.now() - start < 500);
    return { flashed, distance: list.scrollHeight - list.clientHeight - list.scrollTop };
  });
  assert.equal(groupedBottom.flashed, false);
  assert.ok(groupedBottom.distance <= 1);
  const fallback = page.locator('[data-trace-step="fallback"]');
  await fallback.locator(":scope > summary").click();
  await page.locator(".transcript").evaluate(node => { node.scrollTop = 0; });
  // Put the tool heading under the floating button and exercise the actual hit target.
  await page.waitForFunction(() => {
    const jump = document.querySelector(".jump");
    const heading = document.querySelector('[data-trace-step="fallback"] > summary');
    if (!jump || !heading) return false;
    const button = jump.getBoundingClientRect();
    const rect = heading.getBoundingClientRect();
    const y = button.top + button.height / 2;
    if (rect.right <= button.left || rect.left >= button.right)
      return jump.contains(document.elementFromPoint(button.left + button.width / 2, y));
    const x = (Math.max(rect.left, button.left) + Math.min(rect.right, button.right)) / 2;
    heading.closest(".transcript").scrollTop += rect.top + rect.height / 2 - y;
    const stack = document.elementsFromPoint(x, y);
    return jump.contains(stack[0]) && stack.includes(heading);
  });
  await page.locator(".jump").click();
  await page.locator(".jump").waitFor({ state: "hidden" });
  const tool = fallback.getByRole("region", { name: "Arguments" });
  assert.equal(await tool.locator(".trace-json").evaluate((element) => getComputedStyle(element).userSelect), "text");
  await tool.getByText("1234567890123456789012345", { exact: true }).waitFor();
  assert.equal(await tool.locator(".trace-json-key").filter({ hasText: '"precision"' }).count(), 2);
  await tool.getByText('"Nearby"', { exact: true }).waitFor();
  const long = tool.locator(".trace-json-field");
  assert.equal(await long.getAttribute("open"), null);
  await checkToggleMotion(long.locator("summary"));
  await long.locator("summary").click();
  await long.locator(".trace-json-token").filter({ hasText: phrase.trim() }).waitFor();
  await fallback.evaluate(card => {
    const list = card.closest(".transcript");
    const heading = card.closest(".trace-group").firstElementChild;
    list.scrollTop += card.getBoundingClientRect().top - list.getBoundingClientRect().top -
      heading.getBoundingClientRect().height - 8;
  });
  await page.waitForFunction(heading => {
    const group = heading.closest(".trace-group");
    return group.hasAttribute("data-trace-pinned") && !heading.parentElement.hasAttribute("data-trace-pinned") &&
      heading.getBoundingClientRect().top > group.firstElementChild.getBoundingClientRect().bottom &&
      getComputedStyle(heading).getPropertyValue("--trace-heading-fill") === getComputedStyle(heading).getPropertyValue("--surface-low");
  }, await fallback.locator(":scope > summary").elementHandle());
  await captureTrace(page, "approaching-tool-heading");
  await fallback.evaluate(card => {
    const list = card.closest(".transcript");
    list.scrollTop += card.getBoundingClientRect().top - list.getBoundingClientRect().top + 24;
  });
  await waitForPinnedEdge(fallback.locator(":scope > summary"));
  assert.equal(await group.getAttribute("data-trace-pinned"), "");
  assert.equal(await fallback.evaluate(card => {
    const group = card.closest(".trace-group");
    const groupBody = group.lastElementChild;
    const stepBody = card.lastElementChild;
    const revealStart = body => body.getBoundingClientRect().top +
      Number.parseFloat(getComputedStyle(body).getPropertyValue("--trace-body-start"));
    return card.firstElementChild.getBoundingClientRect().top >= group.firstElementChild.getBoundingClientRect().bottom - 1 &&
      Math.abs(revealStart(groupBody) - revealStart(stepBody)) <= 1 &&
      getComputedStyle(stepBody).backgroundColor === "rgba(0, 0, 0, 0)" &&
      getComputedStyle(group.querySelector(".trace-group-steps"), "::before").maskImage.startsWith("linear-gradient") &&
      getComputedStyle(group.querySelector('[data-trace-step="tool-lead"]')).visibility === "hidden";
  }), true);
  await captureTrace(page, "pinned-tool-stack");
  await tool.getByRole("button", { name: "Copy" }).click();
  await page.waitForFunction(async (original) => await navigator.clipboard.readText() === original, json);

  const formatted = page.locator('[data-trace-step="presented"]');
  await formatted.locator(".trace-title").getByText("Configure the date", { exact: true }).waitFor();
  await formatted.locator(".trace-skill").getByText("Calendar", { exact: true }).waitFor();
  assert.equal(await formatted.locator(".trace-caption").getAttribute("title"), "configure_date");
  await formatted.locator(":scope > summary").click();
  await formatted.locator(".open-ui-card").scrollIntoViewIfNeeded();
  await formatted.frameLocator('iframe[src="/openui/tool.html"]').getByText("Data from the tool", { exact: true }).waitFor();
  const raw = formatted.locator(".trace-json-source");
  assert.equal(await raw.getAttribute("open"), null);
  await checkToggleMotion(raw.locator(":scope > summary"));
  await raw.locator(":scope > summary").click();
  await raw.getByText('"Nearby"', { exact: true }).waitFor();
  if (process.env.MINIRP_TRACE_SCREENSHOT) await page.screenshot({ path: process.env.MINIRP_TRACE_SCREENSHOT });

  const detail = "请保留完整的设定值并验证可选取。\n".repeat(30) + "完整文本结尾。";
  const toolFacts = {
    program: "root = ToolFacts($rows, $status, $note, $more, $less)", title: "配置日期结果",
    state: { locale: "zh-Hans", status: "", note: "", more: "展开", less: "收起", rows: [
      { label: "日历来源", value: "由插件管理" }, { label: "设置值", value: detail, mono: true },
    ] },
  };
  publish([{ kind: "tool_trace_update", preset, chat: preset, agent: "ChatAgent", block: "presented",
    tool_title: "配置日期", skill_title: "日历", tool_result_ui: toolFacts }]);
  await formatted.locator(".trace-title").getByText("配置日期", { exact: true }).waitFor();
  await formatted.locator(".trace-skill").getByText("日历", { exact: true }).waitFor();
  assert.equal(await formatted.getAttribute("open"), "");
  const toolFrame = formatted.frameLocator('iframe[src="/openui/tool.html"]');
  await toolFrame.getByText("日历来源", { exact: true }).waitFor();
  await toolFrame.getByText("由插件管理", { exact: true }).waitFor();
  const fact = toolFrame.locator(".tool-fact-details");
  const entireValue = fact.locator(".tool-fact-full");
  assert.equal(await fact.getAttribute("open"), null);
  assert.equal(await entireValue.isVisible(), false);
  assert.match(await fact.locator(".tool-fact-preview").textContent(), /…$/);
  await checkToggleMotion(fact.locator("summary"));
  await fact.locator("summary").click();
  await entireValue.getByText(detail, { exact: true }).waitFor();
  assert.equal(await entireValue.evaluate((node) => {
    node.scrollTop = node.scrollHeight;
    const style = getComputedStyle(node);
    return node.scrollTop > 0 && node.scrollHeight - node.scrollTop - node.clientHeight < 2 &&
      style.scrollbarWidth !== "none" && style.overscrollBehaviorY === "contain" &&
      (!CSS.supports("selector(::-webkit-scrollbar)") || getComputedStyle(node, "::-webkit-scrollbar-button").display === "none");
  }), true);
  assert.equal(await entireValue.evaluate((node) => {
    const range = document.createRange();
    range.selectNodeContents(node);
    const selection = getSelection();
    selection.removeAllRanges();
    selection.addRange(range);
    return getComputedStyle(node).userSelect === "text" && selection.toString() === node.textContent;
  }), true);
  await fact.locator("summary").click();
  await entireValue.waitFor({ state: "hidden" });
  await page.emulateMedia({ reducedMotion: "reduce" });
  for (const disclosure of [trace, long, raw, fact]) {
    assert.equal(await disclosure.evaluate(el => getComputedStyle(el, "::details-content").transitionDuration), "0s");
  }
  await page.emulateMedia({ reducedMotion: "no-preference" });
  await formatted.getByRole("button", { name: "Copy", exact: true }).click();
  await page.waitForFunction(async (original) => await navigator.clipboard.readText() === original, json);
  publish([{ kind: "tool_trace_update", preset, chat: preset, agent: "ChatAgent", block: "presented",
    tool_result_ui: { ...toolFacts, state: { ...toolFacts.state,
      rows: [{ ...toolFacts.state.rows[0], value: "由宿主管理" }, toolFacts.state.rows[1]],
    } } }]);
  await toolFrame.getByText("由宿主管理", { exact: true }).waitFor();
  assert.equal(await toolFrame.getByText("由插件管理", { exact: true }).count(), 0);
  publish([{ kind: "tool_trace_update", preset, chat: preset, agent: "ChatAgent", block: "presented",
    tool_result_ui: { ...toolFacts, state: { ...toolFacts.state,
      rows: Array.from({ length: 28 }, (_, i) => ({ label: "Field " + i, value: "Value " + i })),
    } } }]);
  const cardToggle = formatted.locator(".open-ui-toggle");
  await cardToggle.waitFor();
  await checkToggleMotion(cardToggle, "iframe");
  await page.emulateMedia({ reducedMotion: "reduce" });
  assert.equal(await formatted.locator("iframe").evaluate(el => getComputedStyle(el).transitionDuration), "0s");
  await page.emulateMedia({ reducedMotion: "no-preference" });

  publish([{ kind: "tool_trace_update", preset, chat: preset, agent: "ChatAgent", block: "presented",
    tool_title: null, skill_title: null, tool_result_ui: null }]);
  await formatted.locator(".trace-title").getByText("configure_date", { exact: true }).waitFor();
  assert.equal(await formatted.locator(".trace-skill").count(), 0);
  await formatted.locator(".trace-json").getByText('"Nearby"', { exact: true }).waitFor();
  assert.equal(await formatted.locator("iframe").count(), 0);

  const blocked = page.locator('[data-trace-step="restricted"]');
  await blocked.locator(":scope > summary").click();
  await blocked.getByText('"Nearby"', { exact: true }).waitFor();
  assert.equal(unwantedImageRequest, false);

  const paragraph = page.getByText(responseText, { exact: true });
  await paragraph.scrollIntoViewIfNeeded();
  assert.equal(await paragraph.evaluate((node) => {
    const sample = document.createElement("span");
    sample.style.backgroundColor = "var(--primary)";
    sample.style.color = "var(--on-primary)";
    document.body.append(sample);
    const accent = getComputedStyle(sample);
    const selected = getComputedStyle(node, "::selection");
    const matches = selected.backgroundColor === accent.backgroundColor && selected.color === accent.color;
    sample.remove();
    return matches;
  }), true);
  const draft = page.locator(".composer textarea");
  await draft.fill("Existing draft.");
  await paragraph.evaluate((node) => {
    const range = document.createRange();
    range.selectNodeContents(node);
    document.getSelection().removeAllRanges();
    document.getSelection().addRange(range);
  });
  await paragraph.dispatchEvent("contextmenu", { bubbles: true, cancelable: true });
  await page.getByRole("menuitem", { name: "Quote", exact: true }).click();
  const quote = page.locator(".composer .quote-attachment");
  const removeQuote = quote.getByRole("button", { name: "Remove Quote" });
  await removeQuote.waitFor();
  assert.equal(await quote.locator(".quote-preview").textContent(), responseText);
  assert.equal(await draft.inputValue(), "Existing draft.");
  await removeQuote.click();
  await quote.waitFor({ state: "detached" });
  assert.equal(await draft.inputValue(), "Existing draft.");
  assert.ok(!commandRequests.includes("message"));
  publish([{ kind: "delta", agent: "ChatAgent", block: "following-trace",
    text: "Following reply.\n\n".repeat(60) + "End of following reply." }]);
  await page.getByText("End of following reply.", { exact: true }).waitFor({ state: "attached" });
  await trace.evaluate((details) => { details.open = true; });
  const height = await trace.locator("summary").evaluate((summary) => summary.getBoundingClientRect().height);
  async function placeTraceEnd(distance) {
    return trace.evaluate((details, distance) => {
      const transcript = details.closest(".transcript");
      const edge = transcript.getBoundingClientRect().top;
      transcript.scrollTop += details.getBoundingClientRect().bottom - edge - distance;
      const header = details.querySelector("summary").getBoundingClientRect();
      return { top: header.top - edge, bottom: header.bottom - edge };
    }, distance);
  }
  const pinned = await placeTraceEnd(height * 2);
  assert.ok(Math.abs(pinned.top) < 2);
  for (const distance of [height / 2, height / 4]) {
    const leaving = await placeTraceEnd(distance);
    assert.ok(leaving.top < 0 && Math.abs(leaving.bottom - distance) < 2);
  }
  if (visualDirectory) {
    await trace.evaluate((card, top) => { card.closest(".transcript").scrollTop = top; }, pinnedScroll);
    await waitForPinnedEdge(pinnedHeader);
    await pinnedHeader.evaluate(async summary => {
      const details = summary.parentElement;
      summary.click();
      await new Promise(requestAnimationFrame);
      const animations = document.getAnimations().filter(animation => animation.effect.target === details &&
        animation.transitionProperty);
      for (const animation of animations) {
        animation.pause();
        animation.currentTime = animation.effect.getComputedTiming().duration * .45;
      }
    });
    await captureTrace(page, "reasoning-closing");
  }
  console.log("Trace pinning and push-out, localized titles and ToolFacts, exact JSON copy and fallback, display-only card restrictions, selection and quoting passed.");
} finally {
  await browser?.close();
  server.closeAllConnections();
  await new Promise((resolve) => server.close(resolve));
}
