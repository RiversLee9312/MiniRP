import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, readFile, readdir, stat, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { basename, join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { catalog, codeCall } from "./code-mode-fixture.mjs";
import { connectDesktopWeb, desktopEvents } from "./desktop-web-client.mjs";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

const program = resolve(process.argv[2]);
const verifyReopen = process.argv.includes("--reopen");
const workspace = await createSmokeWorkspace("minirp-native-arm-container-");
const preset = randomUUID();
const marker = `fixture-${randomUUID()}`;
const fixtures = [
  { prompt: "Run the isolated ARM64 workspace fixture.", command: `printf %s ${marker} > native-fixture; cat native-fixture`, expected: marker },
  { prompt: "Read the previous ARM64 fixture after the host was restarted.", command: "cat native-fixture", expected: marker },
  { prompt: "Verify a separate ARM64 workspace cannot read the first fixture.", command: "test ! -e native-fixture; printf isolated", expected: "isolated" },
];
let fixtureIndex = 0;
let verified = false;
let calls = 0;
let modelFailure;
const server = createServer(async (request, response) => {
  try {
    if (request.url.endsWith("/models")) {
      response.writeHead(200, { "content-type": "application/json" });
      response.end(JSON.stringify({ data: [{ id: "workspace-fixture", input_modalities: ["text"] }] }));
      return;
    }
    let body = "";
    for await (const chunk of request) body += chunk;
    const completion = JSON.parse(body);
    const { prompt, command, expected } = fixtures[fixtureIndex];
    const user = completion.messages.findLastIndex(item => item.role === "user" && item.content === prompt);
    const active = catalog(completion);
    const names = Object.values(active).flat();
    let delta = { content: "" };
    if (user >= 0 && completion.messages.findLast(item => item.role === "user")?.content === prompt &&
        completion.tools?.length) {
      const latest = completion.messages.slice(user + 1).findLast(item => item.role === "tool");
      let result = latest ? JSON.parse(latest.content) : null;
      while (result?.status === "completed" && result.result !== undefined)
        result = typeof result.result === "string" ? JSON.parse(result.result) : result.result;
      const id = `arm-fixture-${++calls}`;
      if (result?.status === "pending" || result?.status === "running") {
        delta = codeCall(active, "outboxStatus", { id: result.id }, id);
      } else if (result && !result.skills) {
        assert.equal(result.exitCode, 0, `The actual native guest shell failed: ${result.error ?? result.status ?? "no exit code"}`);
        assert.equal(result.output, `aarch64\n1000\n1000\n${expected}`);
        verified = true;
        delta = { content: "ARM64 workspace verified." };
      } else if (!names.includes("shell")) {
        delta = { tool_calls: [{ index: 0, id, type: "function", function: {
          name: "activateSkill", arguments: JSON.stringify({ names: [{ type: "skill", href: "minirp://skills/minirp.api/Workspace" }] }),
        } }] };
      } else {
        delta = codeCall(active, "shell", { command: "set -e; test ! -w /etc; test ! -r /dev/minirp-mailbox; " +
          "uname -m; id -u; id -g; " + command, seconds: 60 }, id);
      }
    }
    response.writeHead(200, { "content-type": "text/event-stream" });
    response.end("data: " + JSON.stringify({ choices: [{ index: 0, delta,
      finish_reason: delta.tool_calls ? "tool_calls" : "stop" }] }) + "\n\ndata: [DONE]\n\n");
  } catch (error) {
    modelFailure ??= error;
    response.writeHead(500); response.end("Fixture failed");
  }
});
await new Promise(done => server.listen(0, "127.0.0.1", done));
await mkdir(join(workspace, "presets"));
await mkdir(join(workspace, "home"));
await writeFile(join(workspace, "presets", preset + ".json"), JSON.stringify({ id: preset, name: "Native workspace fixture" }));
const provider = { id: "fixture", name: "Local fixture", url: { type: "web", href: `http://127.0.0.1:${server.address().port}/v1` },
  protocol: "openai", key: "local-fixture-key", models: ["workspace-fixture"] };
await writeFile(join(workspace, ".minirp-desktop.json"), JSON.stringify({ providers: [provider],
  agents: { chat: { provider: provider.id, model: provider.models[0] } }, preferences: { locale: "en" } }));
const env = { ...process.env };
for (const key of Object.keys(env)) if ((key.startsWith("MINIRP_") || key.startsWith("MINICHAT_")) &&
    !["MINIRP_QEMU", "MINIRP_CONTAINER_IMAGE"].includes(key)) delete env[key];
env.HOME = join(workspace, "home");
env.XDG_CONFIG_HOME = join(env.HOME, "config");
env.XDG_DATA_HOME = join(env.HOME, "data");
env.XDG_CACHE_HOME = join(env.HOME, "cache");
env.MINIRP_BROWSER_DATA_DIR = join(workspace, "browser");
async function runFixture(index, room, createAnother = false) {
  fixtureIndex = index;
  verified = false;
  const host = spawn(program, ["--web", "--no-open", workspace], {
    cwd: workspace, env, stdio: ["ignore", "pipe", "pipe"], windowsHide: true,
  });
  const closed = once(host, "exit");
  host.stderr.resume();
  let events;
  try {
    const request = await connectDesktopWeb(host, AbortSignal.timeout(180_000));
    assert.match(await (await request("/")).text(), /MiniRP/);
    await assert.rejects(request("/api/settings", { headers: {} }), /failed with 401/);
    const client = randomUUID();
    events = desktopEvents(await request(`/api/events?surface=1&client=${client}`));
    const { value: surface } = await events.next();
    assert.equal(surface.kind, "surface");
    const send = command => request("/api/command", { client, command });
    await send({ op: "agent_foreground", surface: surface.id, revision: 1, visible: true });
    async function waitFor(predicate) {
      while (true) {
        const { value, done } = await events.next();
        if (modelFailure) throw modelFailure;
        assert.ok(!done, "The native app event stream ended.");
        assert.notEqual(value.kind, "error", "The native app reported a fixture error.");
        if (predicate(value)) return value;
      }
    }
    await waitFor(event => event.kind === "ready");
    await send({ op: "select_chat", preset, ...(room && !createAnother ? { id: room } : {}) });
    const loaded = await waitFor(event => event.kind === "loaded" && event.preset === preset &&
      (createAnother ? event.chat?.id !== room : !room || event.chat?.id === room));
    assert.ok(loaded.chat?.id);
    await send({ op: "message", agent: "chat", text: fixtures[index].prompt, preset });
    const completed = await waitFor(event => event.kind === "completed" && event.agent === "chat");
    assert.equal(completed.text, "ARM64 workspace verified.");
    assert.ok(verified);
    assert.equal(host.exitCode, null, "The desktop service stopped before shutdown.");
    assert.equal(host.signalCode, null, "The desktop service received an unexpected signal.");
    const runs = await readdir(join(workspace, "container-runs"), { withFileTypes: true });
    assert.ok(runs.some(entry => entry.isDirectory()), "The verified guest did not remain open.");
    for (const run of runs.filter(entry => entry.isDirectory())) {
      assert.ok(!(await readdir(join(workspace, "container-runs", run.name))).includes("workspace.raw"),
        "A running workspace used the retired raw disk format.");
    }
    return loaded.chat.id;
  } finally {
    await events?.return().catch(() => {});
    const active = host.exitCode === null && host.signalCode === null;
    if (active) host.kill(verifyReopen && process.platform !== "win32" ? "SIGINT" : "SIGTERM");
    if (active && verifyReopen && process.platform !== "win32") {
      const exited = await Promise.race([closed.then(() => true), delay(45_000, false, { ref: false })]);
      if (!exited) {
        host.kill("SIGKILL");
        await closed;
      }
      assert.ok(exited, "The desktop launcher did not shut down after SIGINT.");
      assert.equal(host.exitCode, 0, "The desktop launcher did not exit gracefully.");
    } else await closed.catch(() => {});
  }
}

try {
  const room = await runFixture(0);
  if (verifyReopen) {
    const persistent = join(workspace, "workspace-layerfs", "working", preset, room);
    const path = join(persistent, "guest-workspace", "native-fixture");
    const first = await stat(path, { bigint: true });
    assert.equal(await readFile(path, "utf8"), marker);
    assert.equal(JSON.parse(await readFile(join(persistent, "state.json"), "utf8")).phase, "clean");
    await runFixture(1, room);
    const second = await stat(path, { bigint: true });
    assert.equal(second.ino, first.ino, "A clean reopen replaced the persistent workspace file.");
    assert.equal(second.mtimeNs, first.mtimeNs, "A clean reopen rewrote the workspace file.");
    assert.equal(JSON.parse(await readFile(join(persistent, "state.json"), "utf8")).phase, "clean");
    assert.notEqual(await runFixture(2, room, true), room, "A new workspace reused the original room.");
    assert.equal(await readFile(path, "utf8"), marker);
    console.log("Graceful shutdown, persistent LayerFS workspace file identity on reopening, and independent rooms verified.");
  }
  console.log(`${basename(program)}: native Core, WebUI, genuine ARM64 guest shell, UID/GID, isolated writable disk and protected devices verified.`);
} finally {
  server.closeAllConnections();
  server.close();
}
