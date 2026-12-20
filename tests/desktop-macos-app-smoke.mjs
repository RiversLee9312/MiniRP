import assert from "node:assert/strict";
import { execFile, spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { existsSync, mkdirSync } from "node:fs";
import { join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { promisify } from "node:util";
import { connectDesktopWeb, desktopEvents } from "./desktop-web-client.mjs";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

if (process.platform !== "darwin" || process.arch !== "arm64") {
  console.log("Run this smoke test in a logged-in Apple Silicon desktop session.");
  process.exit(0);
}

const run = promisify(execFile);
const binary = resolve(process.argv[2] ?? "artifacts/installers/MiniRP.app/Contents/MacOS/minirp");
const workspace = await createSmokeWorkspace("minirp app smoke-");
const env = { ...process.env };
for (const name of Object.keys(env)) {
  if (name.startsWith("MINIRP_") || name.startsWith("MINICHAT_")) delete env[name];
}
env.HOME = join(workspace, "home");
mkdirSync(env.HOME);
env.XDG_CONFIG_HOME = join(env.HOME, "config");
env.XDG_DATA_HOME = join(env.HOME, "data");
env.XDG_CACHE_HOME = join(env.HOME, "cache");
env.MINIRP_BROWSER_DATA_DIR = workspace;
const start = args => spawn(binary, [...args, workspace], { cwd: workspace, env, stdio: ["ignore", "pipe", "pipe"] });

function bounded(task, message, milliseconds = 30000) {
  return Promise.race([task, delay(milliseconds, undefined, { ref: false }).then(() => { throw new Error(message); })]);
}

let window = start([]);
let exited = once(window, "exit");
try {
  const ready = Promise.withResolvers();
  let output = "";
  for (const stream of [window.stdout, window.stderr]) {
    stream.setEncoding("utf8");
    stream.on("data", chunk => {
      output += chunk;
      if (output.includes("MiniRP window ready\n")) ready.resolve();
    });
  }
  await bounded(Promise.race([ready.promise, exited.then(() => { throw new Error("MiniRP closed before its native window loaded."); })]),
    "MiniRP did not load its native window.");
  assert.doesNotMatch(output, /\/connect\/[0-9a-f]{64}/, "Window startup leaked the local access link.");
  const catalog = join(workspace, "catalog-uuid.sqlite");
  const deadline = Date.now() + 15000;
  while (!existsSync(catalog) && Date.now() < deadline) await delay(100);
  assert.ok(existsSync(catalog), "The native window did not initialize its workspace catalog.");

  const inspection = await run("/bin/ps", ["-axo", "ppid=,command="]);
  for (const line of inspection.stdout.trim().split("\n")) {
    const [, parent, command] = /^\s*(\d+)\s+(.*)$/.exec(line) ?? [];
    assert.ok(Number(parent) !== window.pid || !command.includes("--desktop-backend"), "The main app started a backend child.");
  }
  await assert.rejects(run(binary, ["--web", "--no-open", workspace], { cwd: workspace, env, timeout: 15000 }), error => {
    assert.equal(error.code, 1);
    assert.match(error.stderr, /already have an active desktop frontend/);
    assert.doesNotMatch(error.stdout, /MiniRP WebUI:/);
    return true;
  });

  window.kill("SIGTERM");
  assert.deepEqual(await bounded(exited, "MiniRP did not finish closing its native window and backend."), [0, null]);
  window = start(["--web", "--no-open"]);
  exited = once(window, "exit");
  window.stderr.resume();
  const request = await connectDesktopWeb(window, AbortSignal.timeout(30000));
  assert.equal((await request("/api/settings")).status, 200);
  const client = randomUUID();
  const events = desktopEvents(await request(`/api/events?surface=1&client=${client}`));
  try {
    const { value: surface } = await events.next();
    assert.equal(surface.kind, "surface");
    await request("/api/command", { client, command: { op: "agent_foreground", surface: surface.id, revision: 1, visible: true } });
    let ready = false;
    for await (const event of events) {
      assert.ok(event.kind !== "storage_migration" || !event.failed, "The reopened workspace migration failed.");
      if (event.kind === "ready") { ready = true; break; }
    }
    assert.ok(ready, "The reopened workspace did not become ready.");
  } finally { await events.return(); }
  assert.ok(existsSync(catalog), "The reopened service did not retain its workspace catalog.");
  window.kill("SIGINT");
  assert.deepEqual(await bounded(exited, "The reopened service did not shut down."), [0, null]);
  console.log("macOS native app loaded, kept its login private, released its workspace and reopened.");
} finally {
  if (window.exitCode === null && window.signalCode === null) window.kill("SIGKILL");
  await exited;
}
