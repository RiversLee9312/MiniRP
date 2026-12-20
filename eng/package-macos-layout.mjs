// Relocate the self-contained publish into Apple's standard code and resource
// locations. The managed application still sees its ordinary runtime layout.
import { closeSync, existsSync, fstatSync, lstatSync, mkdirSync, openSync, readSync, readdirSync,
  realpathSync, renameSync, symlinkSync, unlinkSync } from "node:fs";
import { basename, dirname, join, relative, resolve, sep } from "node:path";

if (process.argv.length < 3 || process.argv.length > 4 || (process.argv[3] && process.argv[3] !== "--check"))
  throw new Error("Specify a staged .app and optional --check.");
const app = realpathSync(resolve(process.argv[2]));
const contents = join(app, "Contents");
const runtime = join(contents, "Resources", "runtime");
const macos = join(contents, "MacOS");
const frameworks = join(contents, "Frameworks");
const helpers = join(contents, "Helpers");
const check = process.argv[3] === "--check";
if ([macos, frameworks, helpers].some(existsSync)) throw new Error("Choose a fresh application layout.");
const moves = [];
const links = [];
const targets = new Set();

// Read Mach-O headers directly so managed assemblies, scripts and ordinary assets
// never get treated as nested native code. A universal binary must include arm64.
function nativeType(path) {
  const fd = openSync(path, "r");
  try {
    function header(position, length) {
      const bytes = Buffer.alloc(length);
      return readSync(fd, bytes, 0, length, position) === length ? bytes : null;
    }
    let bytes = header(0, 16);
    if (!bytes) return null;
    const magic = bytes.readUInt32BE(0);
    if (magic === 0xcafebabe || magic === 0xcafebabf) {
      const count = bytes.readUInt32BE(4);
      const wide = magic === 0xcafebabf;
      const width = wide ? 32 : 20;
      if (count === 0 || count > 128) return null;
      const size = fstatSync(fd).size;
      let found = false;
      for (let index = 0; index < count; index++) {
        const arch = header(8 + index * width, width);
        if (!arch) return null;
        const offset = wide ? Number(arch.readBigUInt64BE(8)) : arch.readUInt32BE(8);
        if (!Number.isSafeInteger(offset) || offset < 8 + count * width || offset + 16 > size) return null;
        if (arch.readUInt32BE(0) === 0x0100000c) {
          bytes = header(offset, 16);
          if (!bytes) throw new Error("Truncated universal Mach-O image.");
          found = true;
        }
      }
      if (!found) throw new Error("A bundled native image lacks Apple Silicon code.");
    }
    if (bytes.readUInt32LE(0) !== 0xfeedfacf) return null;
    if (bytes.readUInt32LE(4) !== 0x0100000c) throw new Error("A bundled native image lacks Apple Silicon code.");
    const type = bytes.readUInt32LE(12);
    if (type === 2) return "executable";
    if (type === 6 || type === 8) return "library";
    throw new Error("Unsupported Mach-O image in desktop payload.");
  } finally { closeSync(fd); }
}

function link(from, to) {
  if (targets.has(from)) throw new Error(`Duplicate native bundle name: ${basename(from)}`);
  targets.add(from);
  links.push({ from, to });
}

function relocate(path, destination) {
  const target = join(destination, basename(path));
  if (targets.has(target) || existsSync(target)) throw new Error(`Duplicate native bundle name: ${basename(path)}`);
  targets.add(target);
  moves.push({ from: path, to: target });
  link(path, target);
  return target;
}

const rootHost = join(runtime, "minirp");
const bundleHost = join(runtime, "minirp-bundle");
if (nativeType(bundleHost) !== "executable" || nativeType(rootHost) !== "executable")
  throw new Error("The publish must contain the normal and bundle apphosts.");
function walk(directory) {
  for (const item of readdirSync(directory, { withFileTypes: true })) {
    const path = join(directory, item.name);
    if (item.isSymbolicLink()) continue;
    if (item.isDirectory()) {
      if (item.name.endsWith(".app")) relocate(path, helpers);
      else if (item.name.endsWith(".framework")) relocate(path, frameworks);
      else walk(path);
    } else if (item.isFile()) {
      if (path === rootHost || path === bundleHost) continue;
      const type = nativeType(path);
      if (type === "executable") relocate(path, helpers);
      else if (type === "library") {
        const target = relocate(path, frameworks);
        // Native tool builds may use @loader_path alongside the tool. Preserve
        // that lookup in Helpers for libraries shipped with a tool subdirectory.
        if (directory !== runtime) link(join(helpers, basename(path)), target);
      }
    } else throw new Error("Unsupported special file in desktop payload.");
  }
}
walk(runtime);

// NativeAOT shared libraries currently probe the process entry directory for
// P/Invoke dependencies (dotnet/runtime#112290). Keep SQLite discoverable there
// while its one signed binary remains in Frameworks.
if (targets.has(join(frameworks, "libe_sqlite3.dylib")))
  link(join(macos, "libe_sqlite3.dylib"), join(frameworks, "libe_sqlite3.dylib"));

// CoreCLR finds the dump helper beside its native runtime on some deployments.
if (targets.has(join(helpers, "createdump"))) link(join(frameworks, "createdump"), join(helpers, "createdump"));

function verifyLinks(directory) {
  for (const item of readdirSync(directory)) {
    const path = join(directory, item);
    const status = lstatSync(path);
    if (status.isSymbolicLink()) {
      const target = realpathSync(path);
      if (!target.startsWith(app + sep)) throw new Error("A payload link escapes the application bundle.");
    } else if (status.isDirectory()) verifyLinks(path);
  }
}
if (check) {
  verifyLinks(contents);
  console.log(`Verified apphost and ${moves.length} native code locations; ${links.length} internal links required.`);
} else {
  for (const path of [macos, frameworks, helpers]) mkdirSync(path);
  renameSync(bundleHost, join(macos, "minirp"));
  unlinkSync(rootHost);
  for (const { from, to } of moves) renameSync(from, to);
  for (const { from, to } of links) symlinkSync(relative(dirname(from), to), from);
  verifyLinks(contents);
}
