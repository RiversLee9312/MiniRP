import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import vite, { verifyTranslations } from "../vite.config.js";
import { formatMessage, graphemes, isolateBranchName, isRightToLeft, localizedListFormatter, localizedNumberFormatter, matchLocale } from "./locale-format.js";

test("branch title interpolation isolates an opposite-direction source name", () => {
  assert.equal(isolateBranchName("Aurora", "en"), "Aurora");
  assert.equal(isolateBranchName("Aurora (2)", "ur"), "\u2068Aurora (2)\u2069");
  assert.equal(isolateBranchName("Aurora (2)", "ug"), "\u2068Aurora (2)\u2069");
  assert.equal(isRightToLeft("ug-Arab-CN"), true);
  assert.equal(isRightToLeft("ne-NP"), false);
  assert.equal(isolateBranchName("שלום (2)", "en"), "\u2068שלום (2)\u2069");
});

test("each language loads the complete Web-specific dictionary", () => {
  const catalog = vite.plugins.find((plugin) => plugin.name === "minirp-shared-resources");
  const prefix = "\0virtual:minirp-languages";
  catalog.buildStart();
  const source = catalog.load(prefix);
  const names = JSON.parse(source.slice("export const names = ".length, source.indexOf("; export const english")));
  for (const [locale, name] of Object.entries({ ug: "ئۇيغۇرچە", ne: "नेपाली", lo: "ລາວ", bo: "བོད་སྐད་", my: "မြန်မာ", km: "ខ្មែរ" })) {
    assert.equal(names[locale], name);
  }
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
  const available = ["en", "fr", "he", "nb", "id", "pa", "pt-BR", "zh-Hans", "zh-Hant", "ug", "ne", "lo", "bo", "my", "km"];
  assert.equal(matchLocale(["iw-IL"], available), "he");
  assert.equal(matchLocale(["in-ID"], available), "id");
  assert.equal(matchLocale(["no-NO"], available), "nb");
  assert.equal(matchLocale(["fr-CA"], available), "fr");
  assert.equal(matchLocale(["pt-br-u-nu-latn"], available), "pt-BR");
  assert.equal(matchLocale(["zh-HK"], available), "zh-Hant");
  assert.equal(matchLocale(["zh-Hans-TW"], available), "zh-Hans");
  assert.equal(matchLocale(["pa-Arab-PK", "fr"], available), "fr");
  assert.equal(matchLocale(["zh-Latn", "fr"], available), "fr");
  assert.equal(matchLocale(["ug-Arab-CN"], available), "ug");
  assert.equal(matchLocale(["ug-Latn-CN", "ne-NP"], available), "ne");
  assert.equal(matchLocale(["lo-LA"], available), "lo");
  assert.equal(matchLocale(["bo-CN"], available), "bo");
  assert.equal(matchLocale(["my-MM"], available), "my");
  assert.equal(matchLocale(["km-KH"], available), "km");
  for (const [locale, script] of [["ne", "Deva"], ["lo", "Laoo"], ["bo", "Tibt"], ["my", "Mymr"], ["km", "Khmr"]]) {
    assert.equal(matchLocale([`${locale}-${script}`], available), locale);
    assert.equal(matchLocale([`${locale}-Latn`], available), "en");
  }
  assert.equal(matchLocale(["pt_BR", "unsupported"], available), "en");
});

test("avatar initials and abbreviated names keep script marks attached", () => {
  assert.deepEqual(graphemes("བོད"), ["བོ", "ད"]);
  assert.deepEqual(graphemes("का"), ["का"]);
  assert.deepEqual(graphemes("မြန်"), ["မြ", "န်"]);
});

test("localized integers keep positional arguments and leave text values intact", () => {
  assert.equal(formatMessage("صفحهٔ %1$d از %2$d", "fa", [1, 12]), "صفحهٔ ۱ از ۱۲");
  assert.equal(formatMessage("%2$d von %1$d (%3$s)", "de", [1024, 7, "123"]), "7 von 1.024 (123)");
  assert.equal(formatMessage("%s · %d · %d", "bn", ["ID-12", 123]), "ID-12 · ১২৩ · %d");
});

test("trimmed ICU formats numbers, units, and lists in the app locale", (context) => {
  context.mock.method(Intl.NumberFormat, "supportedLocalesOf", () => []);
  context.mock.method(Intl.ListFormat, "supportedLocalesOf", () => []);
  assert.equal(localizedNumberFormatter("ne").format(1234567), "१२,३४,५६७");
  assert.equal(localizedNumberFormatter("my", { style: "percent" }).format(0.5), "၅၀%");
  assert.equal(localizedNumberFormatter("lo", { style: "percent", maximumFractionDigits: 1 }).format(0.125), "12,5%");
  assert.equal(localizedNumberFormatter("ug", { style: "unit", unit: "second" }).format(1.25), "1.25 سېكۇنت");
  assert.equal(localizedListFormatter("ug").format(["A", "B", "C"]), "A, B ۋە C");
  assert.equal(localizedListFormatter("bo").format(["A", "B"]), "A དང་ B");
  assert.equal(localizedListFormatter("pa").format(["A", "B"]), "A ਅਤੇ B");
  assert.equal(localizedListFormatter("my").format([]), "");
});
