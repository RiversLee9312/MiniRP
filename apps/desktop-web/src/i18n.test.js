import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import vite, { verifyTranslations } from "../vite.config.js";
import { formatMessage, isolateBranchName, matchLocale } from "./locale-format.js";

test("branch title interpolation isolates an opposite-direction source name", () => {
  assert.equal(isolateBranchName("Aurora", "en"), "Aurora");
  assert.equal(isolateBranchName("Aurora (2)", "ur"), "\u2068Aurora (2)\u2069");
  assert.equal(isolateBranchName("שלום (2)", "en"), "\u2068שלום (2)\u2069");
});

test("each language loads the complete Web-specific dictionary", () => {
  const catalog = vite.plugins.find((plugin) => plugin.name === "minirp-shared-resources");
  const prefix = "\0virtual:minirp-languages";
  catalog.buildStart();
  const source = catalog.load(prefix);
  const names = JSON.parse(source.slice("export const names = ".length, source.indexOf("; export const english")));
  assert.equal(Object.keys(names).length, 50);
  const readBundle = (locale) => JSON.parse(catalog.load(`${prefix}/${locale}`).slice("export default ".length));
  const english = readBundle("en");
  for (const locale of Object.keys(names)) {
    const bundle = readBundle(locale);
    const overlay = JSON.parse(readFileSync(new URL(`./locales/${locale}.json`, import.meta.url), "utf8"));
    for (const [key, value] of Object.entries(overlay)) assert.equal(bundle[key], value, `${locale} ${key}`);
    assert.ok(bundle.core_error_no_run, locale);
    for (const key of Object.keys(english).filter(key => key.startsWith("details_") || key.endsWith("_details"))) {
      assert.ok(bundle[key]?.trim(), locale + " " + key);
      assert.equal(bundle[key].includes("%"), false, locale + " " + key);
    }
    if (locale !== "en") {
      assert.notEqual(bundle.workspace_import_failed, english.workspace_import_failed, locale);
      assert.notEqual(bundle.core_error_no_run, english.core_error_no_run, locale);
    }
  }
});

test("catalog verification catches incomplete translations and mismatched arguments", () => {
  const english = { branch: "Branch · %1$s", update: "Update from %1$s to %2$s" };
  assert.doesNotThrow(() => verifyTranslations(english, { branch: "%1$s の分岐", update: "%2$s 更新 (旧: %1$s)" }, "ja"));
  assert.throws(() => verifyTranslations(english, { branch: "%1$s の分岐" }, "ja"), /same translation keys/);
  assert.throws(() => verifyTranslations(english, { branch: "", update: "%2$s 更新 (旧: %1$s)" }, "ja"), /empty message/);
  assert.throws(() => verifyTranslations(english, { branch: "%1$d の分岐", update: "%2$s 更新 (旧: %1$s)" }, "ja"), /placeholders/);
  assert.throws(() => verifyTranslations(english, { branch: "%1$s の分岐", update: "%1$s 更新 (旧: %1$s)" }, "ja"), /placeholders/);
});

test("language matching canonicalizes aliases and honors scripts", () => {
  const available = ["en", "fr", "he", "nb", "id", "pa", "pt-BR", "zh-Hans", "zh-Hant"];
  assert.equal(matchLocale(["iw-IL"], available), "he");
  assert.equal(matchLocale(["in-ID"], available), "id");
  assert.equal(matchLocale(["no-NO"], available), "nb");
  assert.equal(matchLocale(["fr-CA"], available), "fr");
  assert.equal(matchLocale(["pt-br-u-nu-latn"], available), "pt-BR");
  assert.equal(matchLocale(["zh-HK"], available), "zh-Hant");
  assert.equal(matchLocale(["zh-Hans-TW"], available), "zh-Hans");
  assert.equal(matchLocale(["pa-Arab-PK", "fr"], available), "fr");
  assert.equal(matchLocale(["zh-Latn", "fr"], available), "fr");
  assert.equal(matchLocale(["pt_BR", "unsupported"], available), "en");
});

test("localized integers keep positional arguments and leave text values intact", () => {
  assert.equal(formatMessage("صفحهٔ %1$d از %2$d", "fa", [1, 12]), "صفحهٔ ۱ از ۱۲");
  assert.equal(formatMessage("%2$d von %1$d (%3$s)", "de", [1024, 7, "123"]), "7 von 1.024 (123)");
  assert.equal(formatMessage("%s · %d · %d", "bn", ["ID-12", 123]), "ID-12 · ১২৩ · %d");
});
