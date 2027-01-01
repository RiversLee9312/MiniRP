import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { mkdir, mkdtemp, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";

const browserProbe = fileURLToPath(new URL("../eng/media/macos/verify-browser.mjs", import.meta.url));
const machineProbe = fileURLToPath(new URL("../eng/container/verify-macos.mjs", import.meta.url));

// Exercise transport and cleanup independently of the real macOS Chromium run.
async function runBrowserProbe(t, server) {
  const root = await mkdtemp(join(tmpdir(), "minirp-browser-probe-test-"));
  t.after(() => rm(root, { recursive: true, force: true }));
  const cli = join(root, "node_modules", "@playwright", "mcp");
  await mkdir(cli, { recursive: true });
  await writeFile(join(cli, "cli.js"), server);
  return promisify(execFile)(process.execPath, [browserProbe, root, process.execPath], { timeout: 15_000 });
}

test("browser probe ignores notifications and unrelated replies", async t => {
  const { stdout } = await runBrowserProbe(t, `
    const input = require("node:readline").createInterface({ input: process.stdin });
    input.on("line", line => {
      const { id, method } = JSON.parse(line);
      if (!id) return;
      console.log(JSON.stringify({ method: "notifications/progress" }));
      console.log(JSON.stringify({ id: id + 1, error: { message: "unrelated" } }));
      const result = { content: [{ text: "MiniRP browser capability test" }] };
      console.log(JSON.stringify({ id, result }));
    });
  `);
  assert.match(stdout, /PASS/);
});

test("browser probe rejects immediately when MCP closes its output", async t => {
  await assert.rejects(runBrowserProbe(t, 'process.stdin.once("data", () => process.exit(0));'),
    error => !error.killed && /MCP closed its output/.test(error.stderr));
});

async function runMachineProbe(t, reply) {
  const root = await mkdtemp(join(tmpdir(), "minirp-qmp-probe-test-"));
  t.after(() => rm(root, { recursive: true, force: true }));
  const server = join(root, "server.cjs");
  await writeFile(server, `
    const input = require("node:readline").createInterface({ input: process.stdin });
    console.log(JSON.stringify({ QMP: { capabilities: [] } }));
    input.on("line", line => {
      const { id, execute } = JSON.parse(line);
      if (execute === "quit") process.exit(0);
      console.log(JSON.stringify({ event: "STOP" }));
      console.log(JSON.stringify(${reply}));
    });
  `);
  return promisify(execFile)(process.execPath, [machineProbe, server, process.execPath], { timeout: 15_000 });
}

test("QMP requires capabilities before a paused status, ignoring unsolicited events", async t => {
  const { stdout } = await runMachineProbe(t, '{ id, return: execute === "query-status" ? { running: false } : {} }');
  assert.match(stdout, /PASS/);
  await assert.rejects(runMachineProbe(t, '{ id: "status", return: { running: false } }'), /Unexpected QMP response/);
});

test("QMP reports the original error even when the response ID matches", async t => {
  await assert.rejects(runMachineProbe(t, '{ id, error: { desc: "capabilities failed" } }'), /capabilities failed/);
});
