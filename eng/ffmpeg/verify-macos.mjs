import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const runtime = resolve(process.argv[2]);
const scratch = mkdtempSync(join(tmpdir(), 'minirp-ffmpeg-'));
const input = 'minirp://assets/minirp.fixture/input';
const output = 'minirp://assets/minirp.fixture/output';
const env = { ...process.env, MINIRP_MEDIA_URL_0: input, MINIRP_MEDIA_FILE_0: 'input', MINIRP_MEDIA_WRITE_0: '0',
    MINIRP_MEDIA_URL_1: output, MINIRP_MEDIA_FILE_1: 'output', MINIRP_MEDIA_WRITE_1: '1' };
for (const key of ['MINIRP_MEDIA_URL_2', 'MINIRP_MEDIA_SEQUENCE_0', 'MINIRP_MEDIA_SEQUENCE_1', 'FFREPORT']) delete env[key];
function run(program, ...args) {
    const result = spawnSync(join(runtime, program), args, { cwd: scratch, env, timeout: 20_000, maxBuffer: 2 * 1024 * 1024 });
    if (result.error) throw result.error;
    return result;
}
function call(program, ...args) {
    const result = run(program, ...args);
    assert.equal(result.status, 0, result.stderr.toString());
    return result.stdout;
}
try {
    writeFileSync(join(scratch, 'input'), call('ffmpeg', '-v', 'error', '-f', 'lavfi', '-i', 'color=s=32x24:d=0.4',
        '-f', 'lavfi', '-i', 'sine=d=0.4', '-c:v', 'libx264', '-c:a', 'aac', '-f', 'matroska', 'pipe:1'));
    const metadata = JSON.parse(call('ffprobe', '-v', 'error', '-show_streams', '-of', 'json', input));
    assert.equal(metadata.streams.length, 2);
    const video = metadata.streams.find(stream => stream.codec_type === 'video');
    assert.equal(video.width, 32);
    assert.equal(video.height, 24);
    assert.notEqual(run('ffprobe', '-v', 'error', 'input').status, 0);
    const sample = ['-nostdin', '-v', 'error', '-i', input, '-map', '0:v:0', '-frames:v', '1',
        '-vf', 'scale=16:12', '-f', 'image2', '-update', '1', '-c:v', 'png'];
    assert.notEqual(run('ffmpeg', ...sample, 'unregistered').status, 0);
    assert.equal(existsSync(join(scratch, 'unregistered')), false);
    call('ffmpeg', ...sample, output);
    const png = readFileSync(join(scratch, 'output'));
    assert.deepEqual(png.subarray(0, 8), Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]));
    assert.equal(png.readUInt32BE(16), 16);
    assert.equal(png.readUInt32BE(20), 12);
    env.MINIRP_MEDIA_WRITE_1 = '0';
    assert.notEqual(run('ffmpeg', '-y', ...sample, output).status, 0);
    assert.deepEqual(readFileSync(join(scratch, 'output')), png);
    console.log('FFmpeg and FFprobe synthetic media, Asset I/O, output and write-denial: PASS');
} finally {
    rmSync(scratch, { recursive: true, force: true });
}
