import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { spawnSync } from 'node:child_process';
import { inflateSync } from 'node:zlib';

// Synthetic, two-page PDF with a rotated/cropped second page and no external resources.
const helper = resolve(process.argv[2]);
const scratch = mkdtempSync(join(tmpdir(), 'minirp-pdf-'));
function run(...args) {
    const result = spawnSync(helper, args, { encoding: 'utf8', timeout: 20_000 });
    if (result.error) throw result.error;
    return result;
}
function call(...args) {
    const result = run(...args);
    assert.equal(result.status, 0, result.stderr);
    return result.stdout;
}
function pdfText(text) {
    if (/^[\x20-\x7e]*$/.test(text) && !/[()\\]/.test(text)) return `(${text})`;
    const little = Buffer.from(text, 'utf16le');
    const bytes = Buffer.alloc(little.length + 2);
    bytes[0] = 0xfe; bytes[1] = 0xff;
    for (let i = 0; i < little.length; i += 2) {
        bytes[i + 2] = little[i + 1];
        bytes[i + 3] = little[i];
    }
    return `<${bytes.toString('hex').toUpperCase()}>`;
}
const longTitle = '界😀 PDF fixture-' + 'T'.repeat(520) + '-Tail';
const longAuthor = '作者-' + 'é'.repeat(520) + '-End';
function fixture(path) {
    const stream = '1 0 0 rg 0 0 200 100 re f\n0 0 1 rg 200 0 200 100 re f\n';
    const objects = [
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 100] /Contents 5 0 R >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 100] /CropBox [20 10 380 90] /Rotate 90 /Contents 5 0 R >>',
        `<< /Length ${Buffer.byteLength(stream)} >>\nstream\n${stream}endstream`,
        `<< /Title ${pdfText(longTitle)} /Author ${pdfText(longAuthor)} >>`
    ];
    let pdf = '%PDF-1.4\n';
    const offsets = [];
    for (const [index, object] of objects.entries()) {
        offsets.push(Buffer.byteLength(pdf));
        pdf += `${index + 1} 0 obj\n${object}\nendobj\n`;
    }
    const xref = Buffer.byteLength(pdf);
    pdf += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n`;
    for (const offset of offsets) pdf += `${String(offset).padStart(10, '0')} 00000 n \n`;
    pdf += `trailer\n<< /Root 1 0 R /Info 6 0 R /Size ${objects.length + 1} >>\nstartxref\n${xref}\n%%EOF\n`;
    writeFileSync(path, pdf, 'ascii');
}
function image(path) {
    const png = readFileSync(path);
    assert.deepEqual(png.subarray(0, 8), Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]));
    const width = png.readUInt32BE(16), height = png.readUInt32BE(20);
    assert.equal(png[24], 8);
    const channels = png[25] === 6 ? 4 : 3;
    assert.ok(png[25] === 2 || png[25] === 6);
    assert.equal(png[28], 0, 'PDF previews use non-interlaced PNG.');
    const chunks = [];
    for (let cursor = 8; cursor < png.length;) {
        const length = png.readUInt32BE(cursor);
        if (png.toString('ascii', cursor + 4, cursor + 8) === 'IDAT') chunks.push(png.subarray(cursor + 8, cursor + 8 + length));
        cursor += 12 + length;
    }
    const raw = inflateSync(Buffer.concat(chunks));
    const stride = width * channels;
    const decoded = Buffer.alloc(stride * height);
    assert.equal(raw.length, (stride + 1) * height);
    function paeth(a, b, c) {
        const p = a + b - c;
        const da = Math.abs(p - a), db = Math.abs(p - b), dc = Math.abs(p - c);
        return da <= db && da <= dc ? a : db <= dc ? b : c;
    }
    for (let y = 0; y < height; y++) {
        const filter = raw[y * (stride + 1)];
        assert.ok(filter <= 4);
        for (let x = 0; x < stride; x++) {
            const i = y * stride + x;
            const a = x >= channels ? decoded[i - channels] : 0;
            const b = y > 0 ? decoded[i - stride] : 0;
            const c = y > 0 && x >= channels ? decoded[i - stride - channels] : 0;
            const prediction = [0, a, b, Math.floor((a + b) / 2), paeth(a, b, c)][filter];
            decoded[i] = (raw[y * (stride + 1) + x + 1] + prediction) & 255;
        }
    }
    return { size: [width, height], pixel: (x, y) => decoded.subarray((y * width + x) * channels, (y * width + x) * channels + 3) };
}
function red(pixel) { assert.ok(pixel[0] > 200 && pixel[1] < 60 && pixel[2] < 60); }
function blue(pixel) { assert.ok(pixel[2] > 200 && pixel[0] < 60 && pixel[1] < 60); }
try {
    const pdf = join(scratch, 'sample.pdf');
    const png = join(scratch, 'render.png');
    const crop = join(scratch, 'crop.png');
    const generated = join(scratch, 'generated.pdf');
    fixture(pdf);
    const metadata = JSON.parse(call('metadata', pdf));
    assert.equal(metadata.page_count, 2);
    assert.equal(metadata.title, longTitle);
    assert.equal(metadata.author, longAuthor);
    assert.ok(metadata.title.length > 512);
    assert.equal(metadata.pdf_version, '1.4');
    assert.equal(metadata.encrypted, 'no');
    assert.deepEqual(JSON.parse(call('page', pdf, '1')), { width: 400, height: 100 });
    assert.deepEqual(JSON.parse(call('page', pdf, '2')), { width: 80, height: 360 });
    call('render', pdf, '1', png, '0', '0', '400', '100', '1400', '350');
    const whole = image(png);
    assert.deepEqual(whole.size, [1400, 350]);
    red(whole.pixel(100, 100));
    blue(whole.pixel(1300, 100));
    call('render', pdf, '2', crop, '0', '20', '80', '100', '320', '400');
    const cropped = image(crop);
    assert.deepEqual(cropped.size, [320, 400]);
    red(cropped.pixel(160, 200));
    call('create', crop, generated);
    assert.equal(JSON.parse(call('metadata', generated)).page_count, 1);
    assert.deepEqual(JSON.parse(call('page', generated, '1')), { width: 320, height: 400 });
    assert.notEqual(run('page', pdf, '3').status, 0);
    assert.notEqual(run('render', pdf, '1', join(scratch, 'invalid'), '399', '0', '2', '1', '32', '16').status, 0);
    assert.notEqual(run('metadata', crop).status, 0);
    console.log('PDF metadata, page rotation/crop, raster size, image-to-PDF and invalid input: PASS');
} finally {
    rmSync(scratch, { recursive: true, force: true });
}
