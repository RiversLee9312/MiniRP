import assert from "node:assert/strict";
import { execFile, spawn } from "node:child_process";
import { once } from "node:events";
import { resolve } from "node:path";
import { createInterface } from "node:readline";
import { setTimeout as delay } from "node:timers/promises";
import { promisify } from "node:util";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

if (process.platform !== "win32") {
  console.log("This smoke test inspects the Windows process modules in the packaged desktop app.");
  process.exit(0);
}

const run = promisify(execFile);
const binary = resolve(process.argv[2] ?? "artifacts/desktop/win-x64/minirp.exe");
const workspace = await createSmokeWorkspace("minirp-desktop-process-");
const launcher = spawn(binary, ["--stdio", workspace], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
const closed = once(launcher, "exit");
const lines = createInterface({ input: launcher.stdout });
launcher.stderr.resume();

try {
  const presets = new Promise((resolve) => lines.on("line", (line) => {
    if (JSON.parse(line).kind === "presets") resolve();
  }));
  launcher.stdin.write('{"op":"list_presets"}\n');
  await Promise.race([
    presets,
    closed.then(([code]) => { throw new Error(`Terminal frontend exited (${code}).`); }),
    delay(15_000, null, { ref: false }).then(() => { throw new Error("The backend did not answer the terminal frontend."); }),
  ]);
  const pid = launcher.pid;
  const inspection = await run("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `
    $backend = @(Get-CimInstance Win32_Process -Filter 'ParentProcessId=${pid}' | Where-Object { $_.CommandLine -match '--desktop-backend' })
    if ($backend.Count -ne 1) { throw 'Expected exactly one backend child' }
    if (Get-Process -Id ${pid} -Module | Where-Object ModuleName -EQ 'libminirpcore.dll') { throw 'Harness is loaded in the terminal frontend' }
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
  launcher.stdin.end();
  assert.equal((await closed)[0], 0);
  assert.throws(() => process.kill(backendPid, 0), { code: "ESRCH" });
  console.log("Harness runs only in the backend child. The workspace rejects an overlapping frontend and shuts down with its owner.");
} finally {
  lines.close();
  if (launcher.exitCode === null) launcher.kill();
  await closed;
}
