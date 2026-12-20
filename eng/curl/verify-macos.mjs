import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, existsSync } from 'node:fs';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { once } from 'node:events';

const executable = resolve(process.argv[2]);
const scratch = mkdtempSync(join(tmpdir(), 'minirp-curl-'));
const asset = 'minirp://assets/minirp.fixture/output';
const server = createServer((_, response) => response.end('MiniRP Curl fixture'));
server.listen(0, '127.0.0.1');
await once(server, 'listening');
const url = `http://127.0.0.1:${server.address().port}/`;
const env = { ...process.env, MINIRP_CURL_URL_0: asset, MINIRP_CURL_FILE_0: 'result', MINIRP_CURL_WRITE_0: '1' };
for (const key of ['MINIRP_CURL_URL_1', 'CURL_CA_BUNDLE', 'SSL_CERT_FILE', 'SSL_CERT_DIR', 'SSLKEYLOGFILE', 'QLOGDIR']) delete env[key];
async function curl(...args) {
    const process = spawn(executable, ['--disable', '--noproxy', '*', '--silent', '--show-error', '--max-time', '10', ...args],
        { cwd: scratch, env, stdio: ['ignore', 'ignore', 'ignore'] });
    const timer = setTimeout(() => process.kill('SIGKILL'), 15_000);
    try { return (await once(process, 'exit'))[0]; } finally { clearTimeout(timer); }
}
try {
    assert.equal(await curl('--output', asset, url), 0);
    assert.equal(readFileSync(join(scratch, 'result'), 'utf8'), 'MiniRP Curl fixture');
    assert.notEqual(await curl('--output', 'unregistered', url), 0);
    assert.equal(existsSync(join(scratch, 'unregistered')), false);
    env.MINIRP_CURL_WRITE_0 = '0';
    assert.notEqual(await curl('--output', asset, url), 0);
    assert.equal(readFileSync(join(scratch, 'result'), 'utf8'), 'MiniRP Curl fixture');
    console.log('Curl loopback download, typed Asset output and write-denial: PASS');
} finally {
    server.close();
    rmSync(scratch, { recursive: true, force: true });
}
