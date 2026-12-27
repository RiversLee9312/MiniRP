import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdtemp, readFile, rm } from "node:fs/promises";
import http from "node:http";
import { tmpdir } from "node:os";
import { extname, join, normalize } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright";

const root = fileURLToPath(new URL("..", import.meta.url));
const output = await mkdtemp(join(tmpdir(), "minirp-openui-bridge-"));
const build = spawnSync(process.execPath, [join(root, "apps/android/genui/build.mjs"), output], {
  cwd: root, stdio: "inherit",
});
assert.equal(build.status, 0, "GenUI asset build failed.");
const staticRoot = output;
const types = {
  ".html": "text/html; charset=utf-8", ".js": "text/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8", ".woff2": "font/woff2", ".woff": "font/woff",
  ".ttf": "font/ttf", ".txt": "text/plain; charset=utf-8",
};
const server = http.createServer(async (request, response) => {
  try {
    const path = normalize(decodeURIComponent(new URL(request.url, "http://x").pathname)).replace(/^[/\\]+/, "");
    const file = join(staticRoot, path);
    if (!file.startsWith(staticRoot)) { response.writeHead(403); response.end(); return; }
    const data = await readFile(file);
    response.writeHead(200, { "content-type": types[extname(file)] || "application/octet-stream" });
    response.end(data);
  } catch { if (!response.headersSent) response.writeHead(404); response.end(); }
});
await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
const launch = process.env.MINIRP_CHROMIUM
  ? { executablePath: process.env.MINIRP_CHROMIUM, headless: true }
  : { channel: process.env.MINIRP_TEST_BROWSER || undefined, headless: true };
let browser;
try {
  browser = await chromium.launch(launch);
  const page = await browser.newPage({ viewport: { width: 800, height: 900 } });
  const pageErrors = [];
  page.on("pageerror", (error) => pageErrors.push(String(error)));
  await page.addInitScript(() => {
    const limit = 40000;
    const streams = new Map();
    const completed = new Set();
    window.__frames = [];
    window.__messages = [];
    const dispatch = (event) => {
      window.__messages.push(event);
      if (event.type === "ready" && window.__render) window.renderOpenUi(window.__render);
    };
    window.MiniRPSurface = {
      postMessage(raw) {
        const event = JSON.parse(raw);
        if (event.type !== "__minirp_frame") { dispatch(event); return; }
        if (raw.length > limit) throw new Error("frame exceeds the WebView message limit");
        window.__frames.push(event);
        if (completed.has(event.stream)) throw new Error("duplicate preview stream");
        if (event.index === 0) {
          if (streams.has(event.stream)) throw new Error("duplicate active preview stream");
          streams.set(event.stream, {
            total: event.total, next: 0, data: "", document: event.document,
            previewInvocation: event.previewInvocation,
          });
        }
        const entry = streams.get(event.stream);
        if (!entry || entry.next !== event.index || entry.total !== event.total)
          throw new Error("preview frames arrived out of order");
        entry.data += event.data;
        entry.next++;
        if (entry.next !== entry.total) return;
        streams.delete(event.stream);
        completed.add(event.stream);
        const rebuilt = JSON.parse(entry.data);
        if (rebuilt.document !== entry.document ||
            rebuilt.previewInvocation !== entry.previewInvocation)
          throw new Error("reassembled preview is outside its invocation scope");
        dispatch(rebuilt);
      },
    };
  });
  const port = server.address().port;
  await page.goto(`http://127.0.0.1:${port}/openui/index.html?document=3`);
  await page.waitForFunction(() => window.__messages.some((message) => message.type === "ready"), null, { timeout: 15000 });
  const checked = await page.evaluate(async () => {
    const longText = "长状态" + "状".repeat(45000) + "尾部😀";
    const longAction = "动作" + "动".repeat(1200) + "🌒尾";
    const label = "控件" + "标".repeat(160) + "😀";
    const program = [
      `root = Col([Title("Preview bridge check"), Text($blob), Button(${JSON.stringify(label)}, @Set($blob, ${JSON.stringify(longText)})), Button("Reply tail", @ToAssistant(${JSON.stringify(longAction)}))])`,
      `$blob = "初始😀"`,
    ].join("\n");
    window.__messages.length = 0;
    window.__frames.length = 0;
    window.__render = {
      program, previewSteps: [{ control: label }, { control: "Reply tail" }],
      previewInvocation: "inv-bridge-1", theme: {}, locale: "en",
    };
    window.renderOpenUi(window.__render);
    const deadline = Date.now() + 15000;
    while (Date.now() < deadline) {
      const found = window.__messages.find((message) => message.type === "preview_result");
      if (found) {
        return {
          result: found.result,
          frames: window.__frames.map((frame) => ({
            type: frame.type, document: frame.document, previewInvocation: frame.previewInvocation,
            stream: frame.stream, index: frame.index, total: frame.total,
          })),
        };
      }
      await new Promise((resolve) => setTimeout(resolve, 30));
    }
    throw new Error("no preview_result: " + JSON.stringify(window.__messages.map((message) => message.type)));
  });
  const { result, frames } = checked;
  assert.ok(result.ok && result.rendered && !result.incomplete, JSON.stringify(result.diagnostics));
  assert.ok(frames.length > 1, `expected multiple bridge frames, got ${frames.length}`);
  for (const frame of frames) {
    assert.equal(frame.type, "__minirp_frame");
    assert.equal(frame.document, "3");
    assert.equal(frame.previewInvocation, "inv-bridge-1");
    assert.ok(frame.stream.startsWith("inv-bridge-1:"));
  }
  const longText = "长状态" + "状".repeat(45000) + "尾部😀";
  const longAction = "动作" + "动".repeat(1200) + "🌒尾";
  const longLabel = "控件" + "标".repeat(160) + "😀";
  assert.ok(result.view.text.includes(longText), "long preview text tail was lost");
  assert.ok(Object.values(result.state ?? {}).some((value) =>
    typeof value === "string" && value.includes("尾部😀")), "long preview state tail was lost");
  assert.equal(result.actions.length, 1);
  assert.equal(result.actions[0].text, longAction);
  assert.ok(result.initial.controls.some((control) => control.label === longLabel));
  assert.deepEqual(pageErrors, []);
  console.log("OpenUI preview bridge smoke passed", JSON.stringify({
    frames: frames.length, textLength: result.view.text.length, actions: result.actions.length,
    stateKeys: Object.keys(result.state ?? {}),
  }));
} finally {
  await browser?.close();
  server.close();
  await rm(output, { recursive: true, force: true });
}
