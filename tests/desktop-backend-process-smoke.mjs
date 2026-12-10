import assert from "node:assert/strict";
import { execFile, spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { promisify } from "node:util";
import { connectDesktopWeb, desktopEvents } from "./desktop-web-client.mjs";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

if (process.platform !== "win32") {
  console.log("This smoke test inspects the Windows process modules in the packaged desktop app.");
  process.exit(0);
}

const run = promisify(execFile);
const binary = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const workspace = await createSmokeWorkspace("minirp-desktop-process-");
const launcher = spawn(binary, ["--no-open"], { cwd: workspace, stdio: ["ignore", "pipe", "pipe"], windowsHide: true });
const closed = once(launcher, "exit");
launcher.stderr.resume();

try {
  const request = await connectDesktopWeb(launcher, AbortSignal.timeout(30_000));
  assert.equal((await request("/api/settings")).status, 200);
  const client = randomUUID();
  const events = desktopEvents(await request(`/api/events?surface=1&client=${client}`));
  try {
    const { value: surface } = await events.next();
    assert.equal(surface.kind, "surface");
    await request("/api/command", { client, command: { op: "agent_foreground", surface: surface.id, revision: 1, visible: true } });
    let ready = false;
    for await (const event of events) {
      if (event.kind === "ready") { ready = true; break; }
    }
    assert.ok(ready, "The WebUI did not receive the workspace readiness event.");
  } finally { await events.return(); }
  const pid = launcher.pid;
  const inspection = await run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `
    $backend = @(Get-CimInstance Win32_Process -Filter 'ParentProcessId=${pid}' | Where-Object { $_.CommandLine -match '--desktop-backend' })
    if ($backend.Count -ne 1) { throw 'Expected exactly one backend child' }
    if (Get-Process -Id ${pid} -Module | Where-Object ModuleName -EQ 'libminirpcore.dll') { throw 'Harness is loaded in the launcher' }
    if (!(Get-Process -Id $backend[0].ProcessId -Module | Where-Object ModuleName -EQ 'libminirpcore.dll')) { throw 'The backend did not load Harness' }
    $backend[0].ProcessId
  `]);
  const backendPid = Number(inspection.stdout.trim());
  assert.ok(Number.isInteger(backendPid) && backendPid > 0);

  await assert.rejects(run(binary, ["--web", "--no-open", workspace], { timeout: 35_000, windowsHide: true }), (error) => {
    assert.equal(error.code, 1);
    assert.match(error.stderr, /already have an active desktop frontend/);
    assert.doesNotMatch(error.stdout, /MiniRP WebUI:/);
    return true;
  });
  await assert.rejects(run(binary, ["--stdio", workspace], { timeout: 5000, windowsHide: true }), { code: 2 });
  launcher.kill();
  await closed;
  const deadline = Date.now() + 15000;
  for (;;) {
    try { process.kill(backendPid, 0); }
    catch (error) { assert.equal(error.code, "ESRCH"); break; }
    assert.ok(Date.now() < deadline, "The backend outlived its launcher.");
    await delay(100);
  }
  console.log("The WebUI uses a private backend, rejects an overlapping instance and shuts down with its launcher.");
} finally {
  if (launcher.exitCode === null && launcher.signalCode === null) launcher.kill();
  await closed;
}
