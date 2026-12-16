import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFileSync, readdirSync } from "node:fs";
import { test } from "node:test";

const root = new URL("../../../", import.meta.url);
const manifest = JSON.parse(readFileSync(new URL("assets/branding/material-symbols-source.json", root), "utf8"));

test("Android and Web package the recorded Material Symbols fonts", () => {
  for (const [file, expected] of [[manifest.web.source, manifest.sha256],
    ["apps/desktop-web/src/fonts/material-symbols-rounded.woff2", manifest.web.sha256]]) {
    assert.equal(createHash("sha256").update(readFileSync(new URL(file, root))).digest("hex"), expected, file);
  }
});

test("icon call sites use names in the shared offline font subset", () => {
  const available = new Set(manifest.icons);
  const missing = new Set();
  function check(file, name) {
    if (!available.has(name)) missing.add(file + " / " + name);
  }
  for (const dir of ["apps/android/app/src/main/java/com/minirp/app/ui/", "apps/desktop-web/src/"]) {
    const base = new URL(dir, root);
    for (const file of readdirSync(base)) {
      if (!/\.(kt|jsx|css)$/.test(file)) continue;
      const code = readFileSync(new URL(file, base), "utf8");
      for (const [, name] of code.matchAll(/(?:\bSymbol\(\s*|<Icon name=|\bicon=|\bToolbarAction\([^,\n]+,\s*|\baction\("[^"]+",\s*|content:\s*)"([a-z0-9_]+)"/g))
        check(file, name);
      for (const [, expression] of code.matchAll(/(?:<Icon name=|\bicon=)\{([^{}\n]+)\}/g))
        for (const [, name] of expression.matchAll(/[?:]\s*"([a-z0-9_]+)"/g)) check(file, name);
      for (const [, map] of code.matchAll(/const roleIcons = \{([^}]+)\}/g))
        for (const [, name] of map.matchAll(/:\s*"([a-z0-9_]+)"/g)) check(file, name);
      for (const [, name] of code.matchAll(/AgentRole\.\w+ -> "([a-z0-9_]+)"/g))
        if (file === "ModelSettings.kt") check(file, name);
    }
  }
  assert.deepEqual([...missing], []);
});
