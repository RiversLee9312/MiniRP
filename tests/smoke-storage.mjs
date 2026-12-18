import { rmSync } from "node:fs";
import { mkdir, mkdtemp, realpath, statfs } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";

export async function smokeScratch() {
  const directory = process.env.MINIRP_BUILD_SCRATCH || tmpdir();
  await mkdir(directory, { recursive: true });
  return realpath(directory);
}

export async function createSmokeWorkspace(prefix, {cleanupOnExit = true} = {}) {
  const root = await smokeScratch();
  const toolTemp = await realpath(tmpdir());
  for (const directory of new Set([root, toolTemp])) {
    const { bavail, bsize } = await statfs(directory, { bigint: true });
    const availableMiB = bavail * bsize / 1048576n;
    if (availableMiB < 3072n) {
      throw new Error(`Insufficient disk space for smoke tests at ${directory}. ${availableMiB} MiB free, 3072 MiB required.`);
    }
  }
  const workspace = await mkdtemp(join(root, prefix));
  // Some scripts prepare fixtures before their try/finally block.
  if (cleanupOnExit) process.once("exit", () => {
    try {
      rmSync(workspace, { recursive: true, force: true, maxRetries: 10 });
    } catch (error) {
      console.warn(`Could not clean smoke test workspace ${workspace}: ${error.message}`);
    }
  });
  return workspace;
}
