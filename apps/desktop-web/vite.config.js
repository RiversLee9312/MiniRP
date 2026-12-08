import { cpSync, readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { XMLParser } from "fast-xml-parser";
import { defineConfig } from "vite";

const android = fileURLToPath(new URL("../android/app/src/main/res/", import.meta.url));
const pdfPackage = fileURLToPath(new URL("./node_modules/pdfjs-dist/", import.meta.url));
const parser = new XMLParser({
  ignoreAttributes: false,
  parseTagValue: false,
  processEntities: true,
  isArray: (name) => ["string", "plurals", "item"].includes(name),
});

let languages;

function loadLanguages() {
  const directories = readdirSync(android).filter((name) => name === "values" || name.startsWith("values-b+"));
  return Object.fromEntries(directories.map((name) => {
    const locale = name === "values" ? "en" : name.slice(9).replaceAll("+", "-");
    const source = readFileSync(join(android, name, "strings.xml"), "utf8");
    const resources = parser.parse(source).resources;
    const entries = [...resources.string, ...(resources.plurals || [])
      .filter((plural) => plural["@_name"] === "trace_actions")
      .flatMap((plural) => plural.item.map((entry) => ({
        ...entry, "@_name": plural["@_name"] + "_" + entry["@_quantity"],
      })))];
    return [locale, Object.fromEntries(entries.map((entry) => {
      const message = String(entry["#text"] ?? "").replace(/^"|"$/g, "")
        .replace(/\\u([0-9a-fA-F]{4})|\\([nrt'"\\@?])/g, (_, hex, value) =>
          hex ? String.fromCharCode(Number.parseInt(hex, 16)) : ({ n: "\n", r: "\r", t: "\t" })[value] ?? value);
      return [entry["@_name"], message];
    }))];
  }));
}

export default defineConfig({
  define: { __MINIRP_VERSION__: JSON.stringify([parser.parse(readFileSync(
    new URL("../../src/MiniRP.Cli/MiniRP.Cli.csproj", import.meta.url), "utf8")).Project.PropertyGroup].flat().find(group => group.Version).Version) },
  esbuild: { jsx: "automatic" },
  build: {
    emptyOutDir: true,
    // The WebUI's Content Security Policy serves fonts from its own origin.
    assetsInlineLimit: (path) => /\.(?:woff2?|ttf)$/i.test(path) ? false : undefined,
  },
  plugins: [{
    name: "minirp-pdf-preview-resources",
    apply: "build",
    writeBundle({ dir }) {
      for (const folder of ["cmaps", "standard_fonts"]) {
        cpSync(join(pdfPackage, folder), join(dir, "pdf-preview", folder), { recursive: true });
      }
    },
  }, {
    name: "minirp-shared-resources",
    resolveId(id) { return id.startsWith("virtual:minirp-languages") ? "\0" + id : null; },
    buildStart() { languages = loadLanguages(); },
    load(id) {
      const prefix = "\0virtual:minirp-languages";
      if (id.startsWith(prefix + "/")) return "export default " + JSON.stringify(languages[id.slice(prefix.length + 1)]);
      if (id !== prefix) return null;
      const locales = Object.keys(languages);
      if (locales.length < 50 || !locales.includes("zh-Hans") || !locales.includes("ur"))
        throw new Error("Desktop WebUI requires the Android language catalog.");
      const names = Object.fromEntries(locales.map(locale =>
        [locale, new Intl.DisplayNames([locale], { type: "language" }).of(locale)]));
      return "export const names = " + JSON.stringify(names) + "; export const english = " + JSON.stringify(languages.en) + "; export const loaders = {" +
        locales.filter(name => name !== "en").map(name => JSON.stringify(name) +
          ": () => import(" + JSON.stringify("virtual:minirp-languages/" + name) + ")").join(",") + "};";
    },
  }],
});
