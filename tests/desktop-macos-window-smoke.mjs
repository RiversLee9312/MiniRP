import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { once } from "node:events";
import { mkdtempSync, rmSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath } from "node:url";

// Run the actual native window library on its main thread in an isolated fixture.
const library = resolve(process.argv[2] ?? "artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib");
const directory = mkdtempSync(join(tmpdir(), "minirp-webkit-fixture-"));
const helper = join(directory, "window-fixture");
execFileSync("xcrun", ["clang", "-arch", "arm64", fileURLToPath(new URL("./desktop-macos-window-fixture.c", import.meta.url)), "-o", helper]);
const token = randomBytes(32).toString("hex");
const cookie = "MiniRPFixture=connected";
let externalRequests = 0;
const external = createServer((request, response) => {
  externalRequests++;
  response.end("Unexpected cross-origin navigation");
});
external.listen(0, "127.0.0.1");
await once(external, "listening");

const ready = Promise.withResolvers();
const frameReady = Promise.withResolvers();
const server = createServer((request, response) => {
  if (request.url === `/connect/${token}`) {
    response.writeHead(302, { Location: "/", "Set-Cookie": `${cookie}; HttpOnly; SameSite=Strict; Path=/` });
    response.end();
    return;
  }
  if (request.url !== "/frame" && request.headers.cookie !== cookie) {
    response.writeHead(401).end();
    return;
  }
  if (request.url === "/") {
    response.writeHead(200, { "Content-Type": "text/html" });
    response.end(`<!doctype html><title>MiniRP window fixture</title>
      <script>
        window.addEventListener('message', event => {
          if (event.data === 'frame ready') fetch('/frame-ready');
        });
        fetch('/ready');
      </script><iframe sandbox="allow-scripts" src="/frame"></iframe>`);
  } else if (request.url === "/frame") {
    response.writeHead(200, { "Content-Type": "text/html" });
    response.end(`<script>
      parent.postMessage('frame ready', '*');
      location.href = 'http://127.0.0.1:${external.address().port}/blocked';
    </script>`);
  } else if (request.url === "/ready") {
    ready.resolve();
    response.writeHead(204).end();
  } else if (request.url === "/frame-ready") {
    frameReady.resolve();
    response.writeHead(204).end();
  } else response.writeHead(404).end();
});
server.listen(0, "127.0.0.1");
await once(server, "listening");

function start() {
  return spawn(helper, [library], { stdio: ["pipe", "pipe", "pipe"] });
}

let child;
try {
  // Invalid origins and access path formats are rejected before entering the application event loop.
  const invalid = start();
  invalid.stdin.end("http://example.invalid/connect/" + token + "\n");
  const [invalidExit] = await once(invalid, "exit");
  assert.equal(invalidExit, 2);

  child = start();
  let leaked = false;
  for (const stream of [child.stdout, child.stderr]) {
    stream.setEncoding("utf8");
    stream.on("data", data => { if (data.includes(token)) leaked = true; });
  }
  const exited = once(child, "exit");
  child.stdin.write(`http://127.0.0.1:${server.address().port}/connect/${token}\n`);
  await Promise.race([
    Promise.all([ready.promise, frameReady.promise]),
    exited.then(() => { throw new Error("The window exited before the fixture loaded."); }),
    delay(20000, undefined, { ref: false }).then(() => { throw new Error("The native WebView did not load the fixture."); }),
  ]);
  await delay(500);
  assert.equal(externalRequests, 0, "A sandboxed frame must stay on the local UI origin.");
  assert.equal(child.exitCode, null);
  child.stdin.end();
  const [code] = await Promise.race([
    exited,
    delay(10000, undefined, { ref: false }).then(() => { throw new Error("The window survived closure of the backend pipe."); }),
  ]);
  assert.equal(code, 0);
  assert.equal(leaked, false, "The native window must not log its access URL.");

  // The backend may cancel before the native loop starts.
  const cancelled = start();
  cancelled.stdin.end(`http://127.0.0.1:${server.address().port}/connect/${token}\n`);
  try {
    const [cancelledExit] = await Promise.race([once(cancelled, "exit"),
      delay(10000, undefined, { ref: false }).then(() => { throw new Error("Early cancellation did not close the window."); })]);
    assert.equal(cancelledExit, 0);
  } finally { cancelled.kill(); }
  console.log("macOS WebKit window smoke test passed.");
} finally {
  child?.kill();
  server.closeAllConnections();
  external.closeAllConnections();
  server.close();
  external.close();
  rmSync(directory, { recursive: true, force: true });
}
