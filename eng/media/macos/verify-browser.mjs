import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { mkdirSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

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
// This probe sends one request at a time. Keep the terminal error even
// between calls so a broken pipe cannot leave the next request waiting.
function probeClient(child) {
    const lines = createInterface({ input: child.stdout });
    const closed = new Promise(resolve => child.once('close', resolve));
    let failure, pending, next = 1;
    function stop(error) {
        failure ??= error;
        pending?.reject(failure);
    }
    child.on('error', stop);
    child.stdin.on('error', stop);
    lines.on('error', stop);
    lines.on('close', () => stop(new Error('MCP closed its output')));
    lines.on('line', line => {
        let message;
        try { message = JSON.parse(line); } catch { return; }
        if (!pending || message?.id !== pending.id) return;
        if (message.error) pending.reject(new Error(message.error.message));
        else pending.resolve(message.result);
    });
    function send(method, params, id) {
        if (failure) throw failure;
        child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    }
    async function rpc(method, params) {
        if (pending) throw new Error('MCP probe calls must be sequential');
        const id = next++;
        const request = Promise.withResolvers();
        pending = { id, ...request };
        const timer = setTimeout(() => stop(new Error(`${method} timed out`)), 45_000);
        try {
            send(method, params, id);
            return await request.promise;
        } finally {
            clearTimeout(timer);
            pending = null;
        }
    }
    async function close() {
        const timeout = setTimeout(() => child.kill('SIGKILL'), 5000);
        try {
            child.stdin.end();
            await closed;
        } finally {
            clearTimeout(timeout);
            lines.close();
        }
    }
    return { rpc, notify: send, close };
}
const client = probeClient(child);
async function tool(name, args) {
    const result = await client.rpc('tools/call', { name, arguments: args });
    const text = result.content.map(item => item.text ?? '').join('\n');
    assert.equal(result.isError ?? false, false, text);
    return text;
}
try {
    await client.rpc('initialize', { protocolVersion: '2025-03-26', capabilities: {}, clientInfo: { name: 'minirp-mac-probe', version: '1' } });
    client.notify('notifications/initialized');
    await tool('browser_navigate', { url: 'about:blank' });
    assert.match(await tool('browser_evaluate', { function: "() => 'MiniRP browser capability test'" }), /MiniRP browser capability test/);
    await tool('browser_close', {});
    console.log('Sandboxed Chromium MCP navigate/evaluate/close: PASS');
} finally {
    await client.close();
    rmSync(scratch, { recursive: true, force: true });
}
