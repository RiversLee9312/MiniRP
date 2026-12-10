import assert from "node:assert/strict";
import { createInterface } from "node:readline";
import { Readable } from "node:stream";

export async function connectDesktopWeb(host, signal) {
  const lines = createInterface({ input: host.stdout });
  const connect = await new Promise((resolve, reject) => {
    function finish(error, url) {
      host.off("error", failed);
      signal.removeEventListener("abort", cancelled);
      if (error) reject(error);
      else resolve(url);
      lines.close();
    }
    const failed = error => finish(error);
    const cancelled = () => finish(signal.reason);
    host.once("error", failed);
    lines.once("close", () => reject(new Error("The desktop host did not print a WebUI address.")));
    lines.on("line", line => {
      const match = /^MiniRP WebUI: (\S+)$/.exec(line);
      if (match) finish(null, match[1]);
    });
    signal.addEventListener("abort", cancelled, { once: true });
    if (signal.aborted) cancelled();
  });
  const origin = new URL(connect).origin;
  const opened = await fetch(connect, { redirect: "manual", signal });
  assert.equal(opened.status, 302);
  const cookie = opened.headers.get("set-cookie")?.split(";", 1)[0];
  assert.ok(cookie, "The WebUI did not issue a session cookie.");

  return async (path, { client, command, ...options } = {}) => {
    const headers = { Cookie: cookie };
    if (client) headers["X-MiniRP-Client"] = client;
    if (command) {
      options.method = "POST";
      options.body = JSON.stringify(command);
      headers["Content-Type"] = "application/json";
    }
    const response = await fetch(origin + path, { headers, signal, ...options });
    assert.ok(response.ok, `WebUI request to ${path.split("?", 1)[0]} failed with ${response.status}.`);
    return response;
  };
}

export async function* desktopEvents(response) {
  const input = Readable.fromWeb(response.body);
  const lines = createInterface({ input });
  let type = "";
  let data = "";
  try {
    for await (const line of lines) {
      if (line.startsWith("event: ")) type = line.slice(7);
      else if (line.startsWith("data: ")) data = line.slice(6);
      else if (line === "" && data) {
        if (type === "surface") yield { kind: "surface", id: data };
        else yield* JSON.parse(data);
        type = "";
        data = "";
      }
    }
  } finally {
    lines.close();
    input.destroy();
  }
}
