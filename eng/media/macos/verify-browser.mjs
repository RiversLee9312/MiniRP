import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { mkdirSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { once } from 'node:events';

// Exercise the same sandboxed MCP CLI and disposable profile as BrowserHost.
const root = resolve(process.argv[2]);
const executable = resolve(process.argv[3]);
const scratch = mkdtempSync(join(tmpdir(), 'minirp-chromium-'));
const profile = join(scratch, 'profile');
const output = join(scratch, 'output');
mkdirSync(profile);
mkdirSync(output);
const child = spawn(process.execPath, [join(root, 'node_modules', '@playwright', 'mcp', 'cli.js'),
    '--no-webmcp', '--image-responses', 'omit', '--output-dir', output,
    '--headless', '--sandbox', '--browser', 'chromium', '--executable-path', executable,
    '--user-data-dir', profile], { stdio: ['pipe', 'pipe', 'inherit'] });
const lines = createInterface({ input: child.stdout });
const pending = new Map();
let next = 1;
function fail(error) {
    for (const entry of pending.values()) entry.reject(error);
    pending.clear();
}
child.on('error', fail);
child.on('exit', code => fail(new Error(`MCP exited: ${code}`)));
lines.on('line', line => {
    let message;
    try { message = JSON.parse(line); } catch { return; }
    if (!pending.has(message.id)) return;
    const entry = pending.get(message.id);
    pending.delete(message.id);
    if (message.error) entry.reject(new Error(message.error.message));
    else entry.resolve(message.result);
});
function rpc(method, params) {
    const id = next++;
    return new Promise((resolve, reject) => {
        const timer = setTimeout(() => {
            pending.delete(id);
            reject(new Error(`${method} timed out`));
        }, 45_000);
        pending.set(id, { resolve: value => { clearTimeout(timer); resolve(value); },
            reject: error => { clearTimeout(timer); reject(error); } });
        child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    });
}
async function tool(name, args) {
    const result = await rpc('tools/call', { name, arguments: args });
    const text = result.content.map(item => item.text ?? '').join('\n');
    assert.equal(result.isError ?? false, false, text);
    return text;
}
try {
    await rpc('initialize', { protocolVersion: '2025-03-26', capabilities: {}, clientInfo: { name: 'minirp-mac-probe', version: '1' } });
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n');
    await tool('browser_navigate', { url: 'about:blank' });
    assert.match(await tool('browser_evaluate', { function: "() => 'MiniRP browser capability test'" }), /MiniRP browser capability test/);
    await tool('browser_close', {});
    console.log('Sandboxed Chromium MCP navigate/evaluate/close: PASS');
} finally {
    child.stdin.end();
    if (child.exitCode === null && child.signalCode === null) {
        const timeout = setTimeout(() => child.kill('SIGKILL'), 5000);
        await once(child, 'exit').catch(() => {});
        clearTimeout(timeout);
    }
    lines.close();
    rmSync(scratch, { recursive: true, force: true });
}
