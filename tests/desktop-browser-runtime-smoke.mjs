import { catalog, codeCall } from "./code-mode-fixture.mjs";
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { mkdir, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { createSmokeWorkspace } from "./smoke-storage.mjs";
import { join, resolve } from "node:path";
import { chromium } from "playwright";

const program = resolve(process.argv[2]);
const existingRuntime = process.env.MINIRP_TEST_CEF_CACHE;
const scenarios = existingRuntime ? ["reuse"] : process.argv.includes("--consent-only") ? ["later", "cancel"]
  : process.argv.includes("--cef") ? ["later", "download", "reuse"] : ["system"];
const browserPreference = scenarios[0] === "system" ? (process.env.MINIRP_BROWSER ?? "") : "cef";

function parseExecResult(content) {
  const text = String(content ?? "").trim();
  if (!text) throw new Error("The exec tool returned no result.");
  let value;
  try {
    value = JSON.parse(text);
  } catch {
    const blocks = text.split(/\r?\n/).filter(Boolean).map((line) => JSON.parse(line));
    const result = blocks.findLast((block) => block?.type === "result");
    if (!result || !("value" in result)) throw new Error("The exec JSONL output did not contain a result block.");
    value = result.value;
  }
  if (value && typeof value === "object" && value.type === "result" && "value" in value) value = value.value;
  return value;
}
const fixture = await createSmokeWorkspace("minirp-runtime-test-");
const workspace = join(fixture, "workspace");
const preset = "4f6145d1-dcad-4477-8c43-7bf8f632cc5b";
const revealed = "Full fixture article revealed.";
const failures = [];
let modelRound, scenario, article, failure, submittedPage;
const server = createServer(async (request, response) => {
  if (request.url === "/favicon.ico") {
    response.writeHead(204).end();
    return;
  }
  if (request.url === "/article") {
    response.setHeader("Content-Type", "text/html");
    response.end(`<!doctype html><title>Fixture article</title>
      <main><h1>Fixture article</h1><p id="content"></p></main>
      <script>document.getElementById("content").textContent = ${JSON.stringify(revealed)}</script>`);
    return;
  }
  try {
    assert.equal(request.url, "/v1/chat/completions");
    let body = "";
    for await (const bytes of request) body += bytes;
    const model = JSON.parse(body);
    if (!model.stream) {
      response.setHeader("Content-Type", "application/json");
      response.end(JSON.stringify({ choices: [{ message: { content: "Fixture chat" } }] }));
      return;
    }
    const active = catalog(model);
    const tools = Object.values(active).flat();
    const message = model.messages.findLast(item => item.role === "tool");
    const round = ++modelRound;
    const call = (name, args = {}) => {
      assert.ok(tools.includes(name), `Round ${round} must offer ${name}.`);
      return codeCall(active, name, args, "fixture_" + round);
    };
    const delta = (() => {
      if (round === 1) return call("openUrl", { url: {type: "web", href: article}, backend: "local" });
      if (scenario === "later" || scenario === "cancel") {
        assert.match(message.content, scenario === "later" ? /deferred|unavailable|failed/i : /cancel/i);
        return { content: "Fixture download stopped." };
      }
      const result = parseExecResult(message.content);
      assert.equal(result?.error, undefined, `Search.openUrl(local) failed: ${JSON.stringify(result)}`);
      assert.deepEqual(result.url, {type: "web", href: article});
      assert.deepEqual(result.resolvedUrl, {type: "web", href: article});
      assert.equal(result.completeness, "complete");
      assert.ok(result.content?.includes(revealed), "The Search Skill must return the complete rendered page.");
      assert.equal(result.assetUrl?.type, "asset");
      assert.ok(result.assetUrl?.href?.startsWith("minirp://assets/"), "The page must have a managed cache Asset URL.");
      submittedPage = true;
      return { content: "Fixture native page captured." };
    })();
    response.setHeader("Content-Type", "text/event-stream");
    response.end("data: " + JSON.stringify({ choices: [{ delta }] }) + "\n\ndata: [DONE]\n\n");
  } catch (error) {
    failures.push(error);
    failure?.resolve(error);
    response.writeHead(500).end("Fixture error");
  }
});
server.listen(0, "127.0.0.1");
await once(server, "listening");
const base = "http://127.0.0.1:" + server.address().port;
article = base + "/article";
await mkdir(join(workspace, "presets"), { recursive: true });
await writeFile(join(workspace, "presets", preset + ".json"), JSON.stringify({
  name: "Browser fixture", chat_mode: "character", search_enabled: true,
}));
await writeFile(join(workspace, ".env"), [
  "DEEPSEEK_BASE_URL=" + base + "/v1", "DEEPSEEK_API_KEY=fixture", "DEEPSEEK_MODEL=fixture",
  "MINIRP_FETCH_BACKEND=local", "MINIRP_BROWSER=" + browserPreference,
].join("\n"));

let browser;
try {
  browser = await chromium.launch(process.env.MINIRP_TEST_BROWSER ? { channel: process.env.MINIRP_TEST_BROWSER } : {});
  for (const phase of scenarios) {
    modelRound = 0;
    scenario = phase;
    submittedPage = false;
    failure = Promise.withResolvers();
    const child = spawn(program, ["--web", "--no-open", workspace], {
      env: { ...process.env, MINIRP_BROWSER_DATA_DIR: existingRuntime || join(fixture, "runtime"),
        MINIRP_CONTAINER_IMAGE: join(fixture, "no-container") },
      stdio: ["ignore", "pipe", "pipe"],
    });
    const exit = once(child, "exit");
    const page = await browser.newPage({ locale: "en-US" });
    let diagnostics = "";
    child.stderr.on("data", (bytes) => {
      diagnostics = (diagnostics + bytes.toString().replace(/\/connect\/[a-f0-9]+/g, "/connect/<redacted>")).slice(-1800);
    });
    try {
      const url = await new Promise((success, fail) => {
        const timeout = setTimeout(() => fail(new Error("The native host did not start.")), 30000);
        let output = "";
        child.stdout.on("data", (bytes) => {
          output += bytes.toString();
          const address = output.match(/MiniRP WebUI: (\S+)/)?.[1];
          if (address) { clearTimeout(timeout); success(address); }
        });
        child.once("error", (error) => { clearTimeout(timeout); fail(error); });
        child.once("exit", (code) => {
          clearTimeout(timeout);
          fail(new Error("The native host exited with code " + code + ". " + diagnostics));
        });
      });
      await page.goto(url);
      await page.getByRole("heading", { name: "Browser fixture" }).waitFor();
      const response = await page.request.post(new URL("/api/command", url).href, { data: { op: "message", agent: "chat",
        preset, text: "Read the fixture article." } });
      assert.ok(response.ok());
      const dialog = page.getByRole("dialog", { name: "Browser runtime" });
      if (phase === "later") await dialog.getByRole("button", { name: "Later", exact: true }).click();
      if (phase === "download" || phase === "cancel") {
        await dialog.getByRole("button", { name: "Download and continue", exact: true }).click();
        await dialog.getByRole("progressbar").waitFor();
        if (phase === "cancel") await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
      }
      const expected = phase === "later" || phase === "cancel" ? "Fixture download stopped." : "Fixture native page captured.";
      const outcome = [
        page.locator(".transcript").getByText(expected, { exact: true }).waitFor({ timeout: phase === "download" ? 900000 : 50000 }),
        failure.promise.then((error) => { throw error; }),
      ];
      if (phase === "system" || phase === "reuse") {
        outcome.push(dialog.waitFor({ timeout: 0 }).then(() => {
          assert.fail("The selected browser is already available. MiniRP must not offer a download.");
        }));
      }
      await Promise.race(outcome);
      assert.deepEqual(failures, []);
      if (phase !== "later" && phase !== "cancel") assert.ok(submittedPage, "The page submission result must reach the model.");
      if (phase === "reuse") assert.equal(await dialog.count(), 0);
      console.log("Desktop browser runtime verified:", phase);
    } catch (error) {
      if (failures.length > 0) throw failures[0];
      throw error;
    } finally {
      await page.close();
      child.kill();
      await exit;
    }
  }
} finally {
  await browser?.close();
  server.closeAllConnections();
  server.close();
  await rm(fixture, { recursive: true, force: true, maxRetries: 6 }).catch((error) => {
    if (error.code !== "EBUSY" && error.code !== "EPERM") throw error;
    console.error("The isolated browser fixture is still in use.");
  });
}
