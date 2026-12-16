import { createRequire } from "node:module";
import { fileURLToPath, pathToFileURL } from "node:url";
import { chromium } from "playwright";

const root = fileURLToPath(new URL("../apps/desktop-web/", import.meta.url));
const require = createRequire(new URL("../apps/desktop-web/package.json", import.meta.url));
const { createServer } = await import(pathToFileURL(require.resolve("vite")).href);

export async function withWebFixture(fixture, test) {
  const server = await createServer({ root, server: { host: "127.0.0.1", port: 0, hmr: false },
    plugins: [{ name: "component-fixture", enforce: "pre",
      load(id) { if (id.endsWith("/src/main.jsx")) return fixture; } }] });
  let browser;
  try {
    await server.listen();
    browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
    const context = await browser.newContext({ reducedMotion: "no-preference" });
    const page = await context.newPage();
    page.setDefaultTimeout(15000);
    page.on("pageerror", error => console.error(error.message));
    await page.goto(server.resolvedUrls.local[0]);
    await test(page);
  } finally {
    await browser?.close();
    await server.close();
  }
}
