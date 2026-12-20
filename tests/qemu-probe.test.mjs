import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';

const probe = fileURLToPath(new URL('../eng/container/verify-macos.mjs', import.meta.url));

function runFixture(mode, timeout = 5_000) {
    const directory = mkdtempSync(join(tmpdir(), 'minirp-qmp-test-'));
    try {
        const fixture = join(directory, 'fixture.mjs');
        writeFileSync(fixture, `
            import { createInterface } from 'node:readline';
            const mode = process.env.MINIRP_QMP_FIXTURE_MODE;
            if (mode === 'signal') {
                process.kill(process.pid, 'SIGKILL');
            } else if (mode === 'timeout') {
                // The fixture is bounded even if the parent probe regresses.
                setTimeout(() => process.exit(1), 34_000);
            } else {
                console.log(JSON.stringify({QMP:{}}));
                const lines = createInterface({input:process.stdin});
                for await (const line of lines) {
                    const {execute,id} = JSON.parse(line);
                    if (execute === 'qmp_capabilities') console.log(JSON.stringify({id,return:{}}));
                    else if (execute === 'query-status') console.log(JSON.stringify({id,return:{running:false}}));
                    else if (execute === 'quit') { lines.close(); process.exit(0); }
                }
            }
        `);
        const args = mode === 'missing' ? [join(directory, 'missing-qemu')] : [fixture, process.execPath];
        return spawnSync(process.execPath, [probe, ...args], {
            env: { ...process.env, MINIRP_QMP_FIXTURE_MODE: mode }, encoding: 'utf8', timeout,
        });
    } finally {
        rmSync(directory, { recursive: true, force: true });
    }
}

test('QMP fixture acknowledges capabilities, status, and quit', () => {
    const result = runFixture('success');
    assert.ifError(result.error);
    assert.equal(result.status, 0, result.stderr);
    assert.match(result.stdout, /QMP.*PASS/);
});

test('QMP probe fails promptly when the native process terminates by signal', () => {
    const result = runFixture('signal');
    assert.ifError(result.error);
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /QEMU (terminated|exited)/);
});

test('QMP probe reports a missing executable', () => {
    const result = runFixture('missing');
    assert.ifError(result.error);
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /ENOENT/);
});

test('QMP timeout kills a nonresponsive process and returns a failure', { timeout: 40_000 }, () => {
    const result = runFixture('timeout', 38_000);
    assert.ifError(result.error);
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /QEMU QMP probe timed out/);
});
