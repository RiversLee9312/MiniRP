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

const macService = process.platform === "darwin" && process.arch === "arm64";
if (process.platform !== "win32" && !macService) {
  console.log("This smoke test checks the Windows launcher or the macOS ARM64 foreground WebUI service.");
  process.exit(0);
}

const run = promisify(execFile);
const binary = resolve(process.argv[2] ?? (macService ? "artifacts/desktop/osx-arm64/minirp" : "artifacts/desktop/win-x64/minirp.exe"));
const workspace = await createSmokeWorkspace("minirp-desktop-process-");
const env = { ...process.env, MINIRP_BROWSER_DATA_DIR: workspace };
if (macService) {
  for (const name of Object.keys(env)) {
    if (name.startsWith("MINIRP_") || name.startsWith("MINICHAT_")) delete env[name];
  }
  env.HOME = join(workspace, "home");
  mkdirSync(env.HOME);
  env.XDG_CONFIG_HOME = join(env.HOME, "config");
  env.XDG_DATA_HOME = join(env.HOME, "data");
  env.XDG_CACHE_HOME = join(env.HOME, "cache");
  env.MINIRP_BROWSER_DATA_DIR = workspace;
}
const launcher = spawn(binary, macService ? ["--no-open", workspace] : ["--no-open"],
  { cwd: workspace, env, stdio: ["ignore", "pipe", "pipe"], windowsHide: true });
const closed = once(launcher, "exit");
launcher.stderr.resume();

try {
  const request = await connectDesktopWeb(launcher, AbortSignal.timeout(30_000));
  assert.equal((await request("/api/settings")).status, 200);
  if (macService) {
    assert.match(await (await request("/")).text(), /MiniRP/);
    await assert.rejects(request("/api/settings", { headers: {} }), /failed with 401/);
  }
  const client = randomUUID();
  const events = desktopEvents(await request(`/api/events?surface=1&client=${client}`));
  try {
    const { value: surface } = await events.next();
    assert.equal(surface.kind, "surface");
    await request("/api/command", { client, command: { op: "agent_foreground", surface: surface.id, revision: 1, visible: true } });
    let ready = false;
    for await (const event of events) {
      assert.ok(event.kind !== "storage_migration" || !event.failed, "The workspace storage migration failed.");
      if (event.kind === "ready") { ready = true; break; }
    }
    assert.ok(ready, "The WebUI did not receive the workspace readiness event.");
  } finally { await events.return(); }
  assert.ok(existsSync(join(workspace, "catalog-uuid.sqlite")), "The workspace catalog was not created.");
  const pid = launcher.pid;
  let backendPid;
  if (macService) {
    const inspection = await run("/bin/ps", ["-axo", "ppid=,command="]);
    for (const line of inspection.stdout.trim().split("\n")) {
      const [parent, command] = /^\s*(\d+)\s+(.*)$/.exec(line)?.slice(1) ?? [];
      assert.ok(Number(parent) !== pid || !command.includes("--desktop-backend"), "The foreground service started a backend child.");
    }
  } else {
    const inspection = await run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `
    $backend = @(Get-CimInstance Win32_Process -Filter 'ParentProcessId=${pid}' | Where-Object { $_.CommandLine -match '--desktop-backend' })
    if ($backend.Count -ne 1) { throw 'Expected exactly one backend child' }
    if (Get-Process -Id ${pid} -Module | Where-Object ModuleName -EQ 'libminirpcore.dll') { throw 'Harness is loaded in the launcher' }
    if (!(Get-Process -Id $backend[0].ProcessId -Module | Where-Object ModuleName -EQ 'libminirpcore.dll')) { throw 'The backend did not load Harness' }
    $backend[0].ProcessId
  `]);
    backendPid = Number(inspection.stdout.trim());
    assert.ok(Number.isInteger(backendPid) && backendPid > 0);
  }

  await assert.rejects(run(binary, ["--web", "--no-open", workspace], { env, timeout: 35_000, windowsHide: true }), (error) => {
    assert.equal(error.code, 1);
    assert.match(error.stderr, /already have an active desktop frontend/);
    assert.doesNotMatch(error.stdout, /MiniRP WebUI:/);
    return true;
  });
  await assert.rejects(run(binary, ["--stdio", workspace], { env, timeout: 5000, windowsHide: true }), { code: 2 });
  launcher.kill();
  await closed;
  if (macService) {
    assert.equal(launcher.exitCode, 0, "The service did not shut down gracefully on SIGTERM.");
    await assert.rejects(request("/api/settings"), TypeError);
    const restarted = spawn(binary, ["--web", "--no-open", workspace], { env, stdio: ["ignore", "pipe", "pipe"] });
    const stopped = once(restarted, "exit");
    restarted.stderr.resume();
    try {
      const reopened = await connectDesktopWeb(restarted, AbortSignal.timeout(30_000));
      assert.equal((await reopened("/api/settings")).status, 200);
    } finally {
      if (restarted.exitCode === null && restarted.signalCode === null) restarted.kill("SIGINT");
      await stopped;
    }
    assert.equal(restarted.exitCode, 0, "The restarted service did not shut down gracefully on SIGINT.");
    console.log("The macOS foreground WebUI authenticates requests, rejects an overlapping instance and releases the workspace on shutdown.");
  } else {
    const deadline = Date.now() + 15000;
    for (;;) {
      try { process.kill(backendPid, 0); }
      catch (error) { assert.equal(error.code, "ESRCH"); break; }
      assert.ok(Date.now() < deadline, "The backend outlived its launcher.");
      await delay(100);
    }
    console.log("The WebUI uses a private backend, rejects an overlapping instance and shuts down with its launcher.");
  }
} finally {
  if (launcher.exitCode === null && launcher.signalCode === null) launcher.kill();
  await closed;
}
