import { cpSync, readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { XMLParser } from "fast-xml-parser";
import { defineConfig } from "vite";
import { buildDateFormats } from "../android/genui/locale-date-formats.mjs";
import { dateFallbackLocales, webDatePatterns } from "./src/date-format-options.js";
import { messagePlaceholderSignature } from "./src/locale-format.js";

const android = fileURLToPath(new URL("../android/app/src/main/res/", import.meta.url));
const localeCoverage = new URL("../android/locale-coverage.json", import.meta.url);
const desktopLocales = fileURLToPath(new URL("./src/locales/", import.meta.url));
const pdfPackage = fileURLToPath(new URL("./node_modules/pdfjs-dist/", import.meta.url));
const parser = new XMLParser({
  ignoreAttributes: false,
  parseTagValue: false,
  processEntities: true,
  isArray: (name) => ["string", "plurals", "item"].includes(name),
});

let languages;

export function verifyTranslations(base, translations, source) {
  const expected = Object.keys(base);
  if (Object.keys(translations).length !== expected.length || expected.some(key => !Object.hasOwn(translations, key)))
    throw new Error(`${source} must contain the same translation keys as English.`);
  for (const key of expected) {
    const message = translations[key];
    if (typeof message !== "string" || !message.trim()) throw new Error(`${source} has an empty message for ${key}.`);
    if (messagePlaceholderSignature(message) !== messagePlaceholderSignature(base[key]))
      throw new Error(`${source} has incompatible placeholders for ${key}.`);
  }
}

function readAndroidMessages(path) {
  const resources = parser.parse(readFileSync(path, "utf8")).resources;
  const entries = [...(resources.string || []), ...(resources.plurals || [])
    .filter((plural) => plural["@_name"] === "trace_actions")
    .flatMap((plural) => plural.item.map((entry) => ({
      ...entry, "@_name": plural["@_name"] + "_" + entry["@_quantity"],
    })))];
  return Object.fromEntries(entries.map((entry) => {
    const message = String(entry["#text"] ?? "").replace(/^"|"$/g, "")
      .replace(/\\u([0-9a-fA-F]{4})|\\([nrt'"\\@?])/g, (_, hex, value) =>
        hex ? String.fromCharCode(Number.parseInt(hex, 16)) : ({ n: "\n", r: "\r", t: "\t" })[value] ?? value);
    return [entry["@_name"], message];
  }));
}

function loadLanguages() {
  const directories = readdirSync(android).filter((name) => name === "values" || name.startsWith("values-b+"))
    .map(name => [name, name === "values" ? "en" : new Intl.Locale(name.slice(9).replaceAll("+", "-")).baseName]);
  const desktop = new Map(readdirSync(desktopLocales).filter((name) => name.endsWith(".json")).map((file) =>
    [file.slice(0, -5), JSON.parse(readFileSync(join(desktopLocales, file), "utf8"))]));
  const expectedLocales = directories.map(([, locale]) => locale);
  if (desktop.size !== expectedLocales.length || expectedLocales.some(locale => !desktop.has(locale)))
    throw new Error("Desktop WebUI translations must cover exactly the Android language catalog.");
  const englishCore = readAndroidMessages(join(android, "values", "core_messages.xml"));
  return Object.fromEntries(directories.map(([name, locale]) => {
    const overlay = desktop.get(locale);
    verifyTranslations(desktop.get("en"), overlay, `${locale}.json`);
    const shared = readAndroidMessages(join(android, name, "strings.xml"));
    const core = locale === "en" ? englishCore : readAndroidMessages(join(android, name, "core_messages.xml"));
    verifyTranslations(englishCore, core, `${locale}/core_messages.xml`);
    return [locale, { ...shared, ...core, ...overlay }];
  }));
}

export default defineConfig({
  define: { __MINIRP_VERSION__: JSON.stringify([parser.parse(readFileSync(
    new URL("../../src/MiniRP.Desktop/MiniRP.Desktop.csproj", import.meta.url), "utf8")).Project.PropertyGroup].flat().find(group => group.Version).Version) },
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
    resolveId(id) { return id.startsWith("virtual:minirp-languages") || id === "virtual:minirp-date-formats" ? "\0" + id : null; },
    buildStart() { languages = loadLanguages(); },
    load(id) {
      const prefix = "\0virtual:minirp-languages";
      if (id === "\0virtual:minirp-date-formats") {
        const dateFormats = Object.fromEntries(dateFallbackLocales.map(locale => [locale, buildDateFormats(locale, webDatePatterns)]));
        return "export const dateFormats = " + JSON.stringify(dateFormats);
      }
      if (id.startsWith(prefix + "/")) return "export default " + JSON.stringify(languages[id.slice(prefix.length + 1)]);
      if (id !== prefix) return null;
      const locales = Object.keys(languages);
      const coverage = JSON.parse(readFileSync(localeCoverage, "utf8"));
      if (locales.length !== coverage.total || !coverage.additional.every(locale => locales.includes(locale)))
        throw new Error("Desktop WebUI requires the Android language catalog.");
      const names = Object.fromEntries(locales.map(locale =>
        [locale, new Intl.DisplayNames([locale], { type: "language" }).of(locale)]));
      return "export const names = " + JSON.stringify(names) + "; export const english = " + JSON.stringify(languages.en) + "; export const loaders = {" +
        locales.filter(name => name !== "en").map(name => JSON.stringify(name) +
          ": () => import(" + JSON.stringify("virtual:minirp-languages/" + name) + ")").join(",") + "};";
    },
  }],
});
