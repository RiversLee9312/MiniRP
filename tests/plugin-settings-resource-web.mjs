import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
  import { useState } from "react";
  import { createRoot } from "react-dom/client";
  import { Settings } from "./Settings.jsx";
  import { Plugins } from "./WorkspaceTools.jsx";
  import { loadLanguage, setDocumentLocale, translator } from "./i18n.js";
  import "./styles.css";

  const root = createRoot(document.getElementById("app"));
  const settings = { providers: [], agents: {}, default_research: {}, environment: {} };

  function Fixture({ initialLocale }) {
    const [locale, setLocale] = useState(initialLocale);
    const [programAsset, setProgramAsset] = useState("minirp://assets/fixture.openui/program");
    const t = translator(locale);
    const workspace = {
      preset: "fixture-preset",
      presets: [{ id: "fixture-preset", name: "Fixture preset" }],
      plugins: [
        { id: "fixture.markdown", name: "Markdown fixture", packageName: "fixture.markdown",
          enabled: true, builtIn: false, signer: "fixture", scope: { mode: "global", presets: [] } },
        { id: "fixture.openui", name: "OpenUI fixture", packageName: "fixture.openui",
          enabled: true, builtIn: false, signer: "fixture", scope: { mode: "global", presets: [] } },
      ],
      pluginSettings: [
        { plugin: "base", key: "plugins", type: "link", title: "Plugins", label: "plugins", icon: "extension",
          url: { type: "hook", href: "minirp://hooks/minirp.app/plugins" } },
        { plugin: "fixture.markdown", key: "long", type: "page", title: "Long Markdown" },
        { plugin: "fixture.markdown", key: "error", type: "page", title: "Oversized Markdown" },
        { plugin: "fixture.openui", key: "program", type: "openui", title: "Long OpenUI",
          assetUrl: { type: "asset", href: programAsset } },
        { plugin: "fixture.openui", key: "limit", type: "openui", title: "Oversized OpenUI",
          assetUrl: { type: "asset", href: "minirp://assets/fixture.openui/limit" } },
        { plugin: "fixture.openui", key: "network", type: "openui", title: "Offline OpenUI",
          assetUrl: { type: "asset", href: "minirp://assets/fixture.openui/network" } },
      ],
    };
    window.setLocale = async (next) => {
      await loadLanguage(next);
      setDocumentLocale(next);
      setLocale(next);
    };
    window.setOpenUiAsset = setProgramAsset;
    return <Settings settings={settings} workspace={workspace} preferences={{ locale }} setPreferences={() => {}}
      update={async () => {}} locale={locale} t={t} close={() => {}} subscribeModelHelp={() => () => {}}
      renderPlugins={(close) => <Plugins workspace={workspace} locale={locale} t={t} close={close} />} />;
  }

  window.show = async (locale) => {
    await loadLanguage(locale);
    setDocumentLocale(locale);
    root.render(<Fixture initialLocale={locale} />);
  };
`;

const markdownLong = "# Long Markdown\n\n" + "Alpha beta gamma delta. ".repeat(13000) +
  "\n\n## MARKDOWN-TAIL-MARKER\n";
const openUiLong = 'root = Col([Text("' + "x".repeat(270 * 1024) + '"), Text("OPENUI-TAIL-MARKER")])';
const openUiFast = 'root = Text("OPENUI-FAST-MARKER")';
const limitError = "The interactive reply data is too large.";
const genericError = "The Asset exceeds the supported size for this operation.";
const frenchLimitError = "Les données de la réponse interactive sont trop volumineuses.";
const frenchGenericError = "MiniRP n’a pas pu terminer cette action.";
assert.ok(markdownLong.length > 256 * 1024);
assert.ok(openUiLong.length > 256 * 1024);

await withWebFixture(fixture, async (page) => {
  const pageErrors = [];
  const assetRequests = [];
  const failedRequests = [];
  const pendingSeen = Promise.withResolvers();
  const pendingRelease = Promise.withResolvers();
  const pendingAborted = Promise.withResolvers();
  page.on("pageerror", error => pageErrors.push(error.message));
  page.on("requestfailed", request => {
    failedRequests.push(request.url());
    if (decodeURIComponent(request.url()).includes("minirp://assets/fixture.openui/pending"))
      pendingAborted.resolve();
  });

  await page.route("**/api/command", async route => {
    const body = route.request().postDataJSON();
    if (body.op === "plugin_settings") {
      await route.fulfill({ json: { kind: "plugin_settings", request: "q", preset: "fixture-preset", items: [] } });
    } else if (body.op === "plugin_page") {
      const key = body.id === "fixture.markdown" ? body.key : "";
      const title = key === "long" ? "Long Markdown" : "Oversized Markdown";
      const href = key === "long" ? "minirp://assets/fixture.markdown/long" : "minirp://assets/fixture.markdown/error";
      await route.fulfill({ json: { kind: "plugin_page", request: "q", item: {
        plugin: body.id, key, type: "page", title, items: [], assetUrl: { type: "asset", href },
      } } });
    } else await route.fulfill({ json: { ok: true } });
  });

  await page.route("**/api/asset**", async route => {
    const asset = new URL(route.request().url()).searchParams.get("url");
    assetRequests.push(asset);
    if (asset === "minirp://assets/fixture.markdown/long") {
      await route.fulfill({ status: 200, contentType: "text/markdown; charset=utf-8", body: markdownLong });
    } else if (asset === "minirp://assets/fixture.markdown/error") {
      await route.fulfill({ status: 400, contentType: "application/json",
        body: JSON.stringify({ error: genericError, message_key: "core_error_operation" }) });
    } else if (asset === "minirp://assets/fixture.openui/program") {
      await route.fulfill({ status: 200, contentType: "text/plain; charset=utf-8", body: openUiLong });
    } else if (asset === "minirp://assets/fixture.openui/limit") {
      await route.fulfill({ status: 413, contentType: "application/json",
        body: JSON.stringify({ error: limitError, message_key: "core_error_interaction_size" }) });
    } else if (asset === "minirp://assets/fixture.openui/network") {
      await route.abort("failed");
    } else if (asset === "minirp://assets/fixture.openui/pending") {
      pendingSeen.resolve();
      await pendingRelease.promise;
      await route.fulfill({ status: 200, contentType: "text/plain; charset=utf-8",
        body: 'root = Text("OPENUI-PENDING-MARKER")' }).catch(() => {});
    } else if (asset === "minirp://assets/fixture.openui/fast") {
      await route.fulfill({ status: 200, contentType: "text/plain; charset=utf-8", body: openUiFast });
    } else await route.fulfill({ status: 404, contentType: "application/json",
      body: JSON.stringify({ error: "Unexpected fixture asset: " + asset }) });
  });

  const openUiStub = `<!doctype html><meta charset="utf-8"><body>OpenUI fixture</body><script>
    const report = (type, data = {}) => parent.postMessage({ minirp: { type, ...data } }, "*");
    const timer = setInterval(() => report("ready"), 25);
    addEventListener("message", event => {
      const render = event.data?.minirpRender;
      if (!render) return;
      clearInterval(timer);
      const program = render.state?.program ?? "";
      document.body.dataset.programLength = String(program.length);
      document.body.dataset.programTail = program.slice(-120);
      document.body.dataset.locale = render.state?.locale ?? "";
      report("height", { height: 140 });
      report("rendered");
    });
  </script>`;
  await page.route("**/openui/index.html", route => route.fulfill({
    status: 200, contentType: "text/html; charset=utf-8", body: openUiStub,
  }));

  await page.evaluate(() => window.show("en"));
  const settings = page.locator("dialog.settings-modal");
  await settings.getByRole("button", { name: "Plugins", exact: true }).click();
  const plugins = page.locator("dialog.workspace-tools:modal");
  await plugins.waitFor();

  // Enter through Settings, open the Markdown plugin page, and confirm the complete >256 KiB resource renders.
  await plugins.getByRole("button", { name: /Markdown fixture/ }).click();
  await plugins.getByRole("button", { name: "Long Markdown", exact: true }).click();
  await plugins.getByRole("heading", { name: "MARKDOWN-TAIL-MARKER", exact: true }).waitFor();
  assert.ok(markdownLong.indexOf("MARKDOWN-TAIL-MARKER") > 256 * 1024);
  assert.equal(await plugins.getByRole("alert").count(), 0);

  // A real non-OK limit response must not fall back to empty text or a legacy inline body.
  await plugins.getByRole("button", { name: "Back", exact: true }).click();
  await plugins.getByRole("button", { name: "Oversized Markdown", exact: true }).click();
  const markdownAlert = plugins.getByRole("alert");
  await markdownAlert.waitFor();
  assert.equal(await markdownAlert.textContent(), genericError);
  assert.equal(await plugins.locator(".workspace-plugin-markdown").count(), 0);
  const markdownFailureRequests = assetRequests.filter(asset => asset === "minirp://assets/fixture.markdown/error").length;

  // Switching language updates the existing localized failure through the shared interface message path.
  await page.evaluate(() => window.setLocale("fr"));
  const frenchMarkdownError = frenchGenericError + "\n" + genericError;
  await page.waitForFunction(expected => document.querySelector("dialog.workspace-tools [role=alert]")?.textContent === expected,
    frenchMarkdownError);
  assert.equal(assetRequests.filter(asset => asset === "minirp://assets/fixture.markdown/error").length,
    markdownFailureRequests, "Changing locale must not refetch the failed resource.");
  await page.evaluate(() => window.setLocale("en"));
  await markdownAlert.filter({ hasText: genericError }).waitFor();
  await plugins.getByRole("button", { name: "Back", exact: true }).click();
  await plugins.getByRole("button", { name: "Back", exact: true }).click();

  // Open the OpenUI plugin in French; verify the complete long program and localized errors.
  await page.evaluate(() => window.setLocale("fr"));
  await plugins.getByRole("button", { name: /OpenUI fixture/ }).click();
  const frame = plugins.frameLocator(".open-ui-card iframe");
  await frame.locator("body[data-program-length]").waitFor();
  const longInfo = await frame.locator("body").evaluate(element => ({
    length: Number(element.dataset.programLength),
    tail: element.dataset.programTail,
    locale: element.dataset.locale,
  }));
  assert.equal(longInfo.length, openUiLong.length, "The complete OpenUI program must reach the surface.");
  assert.ok(longInfo.tail.includes("OPENUI-TAIL-MARKER"), "The OpenUI program tail must not be dropped.");
  assert.equal(longInfo.locale, "fr");
  assert.equal(await plugins.locator(".open-ui-card").count(), 1,
    "Failed OpenUI resources must not mount an OpenUI surface.");
  await page.waitForFunction(({ limit, generic }) => {
    const alerts = [...document.querySelectorAll("dialog.workspace-tools .setting-error[role=alert]")]
      .map(element => element.textContent);
    return alerts.length === 2 && alerts.includes(limit) && alerts.includes(generic);
  }, { limit: frenchLimitError, generic: frenchGenericError });

  // Changing the source clears the previous program, aborts the pending read, and shows only the new program.
  await page.evaluate(() => window.setOpenUiAsset("minirp://assets/fixture.openui/pending"));
  await pendingSeen.promise;
  await page.waitForFunction(() => !document.querySelector("dialog.workspace-tools .open-ui-card iframe"));
  await page.evaluate(() => window.setOpenUiAsset("minirp://assets/fixture.openui/fast"));
  const fastInfo = await frame.locator("body").evaluate(async (element, expected) => {
    const deadline = Date.now() + 10000;
    while (Date.now() < deadline) {
      if (Number(element.dataset.programLength) === expected)
        return { length: Number(element.dataset.programLength), tail: element.dataset.programTail };
      await new Promise(resolve => setTimeout(resolve, 25));
    }
    throw new Error("The replacement OpenUI program was not rendered.");
  }, openUiFast.length);
  assert.equal(fastInfo.length, openUiFast.length);
  assert.ok(fastInfo.tail.includes("OPENUI-FAST-MARKER"));
  assert.equal(fastInfo.tail.includes("OPENUI-TAIL-MARKER"), false);
  await Promise.race([
    pendingAborted.promise,
    new Promise((_, reject) => setTimeout(() => reject(new Error("The stale OpenUI asset request was not aborted.")), 5000)),
  ]);
  pendingRelease.resolve();
  assert.ok(failedRequests.some(url => decodeURIComponent(url).includes("minirp://assets/fixture.openui/pending")));
  assert.equal(await plugins.locator(".open-ui-card").count(), 1);
  assert.deepEqual(pageErrors, []);
  console.log("Plugin settings resource test passed: full Markdown/OpenUI resources, localized limit/network/non-OK errors, and source-change abort.");
});
