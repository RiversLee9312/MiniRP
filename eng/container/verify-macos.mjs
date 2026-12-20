import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { mkdtempSync, mkdirSync, rmSync, truncateSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

// Probe the required ARM64 machine, TCG and VirtIO devices without
// accessing a user's workspace or exposing a listener.
const executable = resolve(process.argv[2]);
const launcher = process.argv[3] ? resolve(process.argv[3]) : null;
const scratch = mkdtempSync(join(tmpdir(), 'minirp-qemu-'));
const disk = join(scratch, 'disk.raw');
writeFileSync(disk, '');
truncateSync(disk, 1024 * 1024);
mkdirSync(join(scratch, 'working'));
const args = ['-machine', 'virt,gic-version=3', '-cpu', 'cortex-a72',
    '-accel', 'tcg,tb-size=32', '-smp', '2', '-m', '128', '-nodefaults', '-no-user-config',
    '-display', 'none', '-S', '-qmp', 'stdio', '-netdev', 'user,id=test,restrict=on',
    '-device', 'virtio-net-device,netdev=test',
    '-drive', 'if=none,id=testdisk,format=raw,readonly=on,file=disk.raw',
    '-device', 'virtio-blk-device,drive=testdisk,serial=minirp-root',
    '-fsdev', 'local,id=workspace,path=working,security_model=mapped-xattr,multidevs=forbid',
    '-device', 'virtio-9p-device,fsdev=workspace,mount_tag=minirp-workspace'];
const child = spawn(launcher ?? executable, launcher ? [executable, ...args] : args,
    { cwd: scratch, stdio: ['pipe', 'pipe', 'inherit'] });
// Capture the outcome before reading QMP. A signal exit has a null exitCode
// even after the exit event, so consulting exitCode alone can wait forever.
const completion = new Promise(resolve => {
    child.once('error', error => resolve({ error }));
    child.once('exit', (code, signal) => resolve({ code, signal }));
});
const lines = createInterface({ input: child.stdout });
let timedOut = false;
const timeout = setTimeout(() => {
    timedOut = true;
    child.kill('SIGKILL');
    lines.close();
    child.stdout.destroy();
}, 30_000);
let inputError;
child.stdin.on('error', error => { inputError = error; });
let greeting = false, status = false;
try {
    for await (const line of lines) {
        const message = JSON.parse(line);
        if (message.QMP) {
            greeting = true;
            child.stdin.write(JSON.stringify({ execute: 'qmp_capabilities', id: 'capabilities' }) + '\n');
        } else if (message.id === 'capabilities') {
            assert.ok(message.return);
            child.stdin.write(JSON.stringify({ execute: 'query-status', id: 'status' }) + '\n');
        } else if (message.id === 'status') {
            assert.equal(message.return.running, false);
            status = true;
            child.stdin.write(JSON.stringify({ execute: 'quit' }) + '\n');
        } else if (message.error) throw new Error(message.error.desc);
    }
    const { code, signal, error } = await completion;
    if (error) throw error;
    assert.ok(!timedOut, 'QEMU QMP probe timed out.');
    assert.equal(code, 0, signal ? `QEMU terminated by ${signal}.` : 'QEMU exited unsuccessfully.');
    if (inputError) throw inputError;
    assert.ok(greeting && status);
    console.log('QEMU ARM64 virt, TCG, QMP, VirtIO block, 9p and isolated user network: PASS');
} finally {
    clearTimeout(timeout);
    if (child.exitCode === null && child.signalCode === null) child.kill('SIGKILL');
    await completion;
    lines.close();
    child.stdin.destroy();
    child.stdout.destroy();
    rmSync(scratch, { recursive: true, force: true });
}
