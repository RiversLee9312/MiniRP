import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { fileURLToPath, pathToFileURL } from "node:url";
import { chromium } from "playwright";

const web = new URL("../apps/desktop-web/", import.meta.url);
const resolveWeb = createRequire(new URL("package.json", web));
const { createServer } = await import(pathToFileURL(resolveWeb.resolve("vite")));
const fixtureId = "virtual:open-ui-scroll-fixture";
const vite = await createServer({
  root: fileURLToPath(web), server: { host: "127.0.0.1", port: 0, ws: false },
  plugins: [{
    name: "open-ui-scroll-test",
    resolveId(id) { if (id === fixtureId) return "\0" + id; },
    load(id) {
      if (id !== "\0" + fixtureId) return;
      return `import { createElement } from "react";
        import { createRoot } from "react-dom/client";
        import { OpenUi } from "/src/OpenUi.jsx";
        import { MessageBlock } from "/src/MessageBlock.jsx";
        import "/src/styles.css";
        window.fixtureActions = 0;
        window.fixtureReplies = 0;
        window.addEventListener("message", ({data}) => {
          if (data?.minirp?.type === "reply") window.fixtureReplies++;
        });
        const isPreview = location.search.includes("collapsed");
        const root = createRoot(document.getElementById("fixture"));
        const card = createElement(OpenUi, {
          block: { id: "card", open_ui: "fixture", open_ui_title: "Read-only card", open_ui_collapsed: isPreview },
          scope: {}, identity: "card", locale: "en", theme: {}, t: key => key,
          readOnly: !isPreview, onAction: () => window.fixtureActions++,
        });
        root.render(card);
        window.fixtureReveal = () => root.render(createElement(MessageBlock, {
          scope: { conversation: "scene" }, t: key => key,
          block: { id: "paced", speaker: "Fixture", content: "# Scene heading\\n\\nA **formatted** paragraph.\\n\\n> Example quote.",
            reveal_ms: 3300, reveal_started: performance.now() },
        }));`;
    },
    configureServer(server) {
      server.middlewares.use(async (request, response, next) => {
        if (request.url?.split("?", 1)[0] === "/fixture") {
          response.setHeader("Content-Type", "text/html");
          response.end(await server.transformIndexHtml("/fixture", `<!doctype html>
            <main id="fixture"></main><script type="module">import "${fixtureId}";</script>`));
        } else if (request.url === "/openui/index.html") {
          response.setHeader("Content-Type", "text/html");
          response.end(`<!doctype html><div id="port" style="width:240px;overflow-x:auto">
            <div style="width:900px;height:50px">Wide card content</div></div>
            <script>
              const post = (type, data) => parent.postMessage({minirp:{type,...data}}, location.origin);
              window.addEventListener("message", ({data}) => {
                const state = data?.minirpRender?.state;
                if (!state) return;
                document.body.dataset.readOnly = state.readOnly;
                post("height", {height: 90});
                post("rendered");
              });
              post("ready");
            </script>`);
        } else next();
      });
    },
  }],
});

let browser;
try {
  await vite.listen();
  browser = await chromium.launch({ channel: process.env.MINIRP_TEST_BROWSER || undefined });
  const page = await browser.newPage();
  for (const path of ["fixture", "fixture?collapsed"]) {
    await page.goto(new URL(path, vite.resolvedUrls.local[0]).href);
    const iframe = page.locator('iframe[title="Read-only card"]');
    const frame = iframe.contentFrame();
    await frame.locator('body[data-read-only="true"]').waitFor();
    await frame.locator("#port").hover();
    await page.mouse.wheel(180, 0);
    await frame.locator('body').evaluate(async () => {
      const end = performance.now() + 3000;
      while (document.getElementById("port").scrollLeft < 80 && performance.now() < end)
        await new Promise(requestAnimationFrame);
      if (document.getElementById("port").scrollLeft < 80) throw new Error("The iframe did not scroll.");
      parent.postMessage({ minirp: { type: "reply", text: "Fixture action" } }, location.origin);
    });
    await page.waitForFunction(() => window.fixtureReplies === 1);
    assert.equal(await iframe.evaluate(element => element.inert), false);
    assert.equal(await page.evaluate(() => window.fixtureActions), 0);
  }
  await page.evaluate(() => window.fixtureReveal());
  const reply = page.locator(".assistant-reply");
  await reply.getByText("A formatted", { exact: false }).waitFor();
  assert.equal(await reply.getByText("Example quote.", { exact: true }).count(), 0);
  const measure = element => ["h1", "p"].map(selector => getComputedStyle(element.querySelector(selector)).fontSize);
  const during = await reply.evaluate(measure);
  await reply.getByText("Example quote.", { exact: true }).waitFor();
  assert.deepEqual(await reply.evaluate(measure), during);
  console.log("Embedded card scrolling and paced Markdown typography verified.");
} finally {
  await browser?.close();
  await vite.close();
}
