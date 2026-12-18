const chineseTraditionalRegions = new Set(["TW", "HK", "MO"]);
const numberFormatters = new Map();
const placeholder = /%(?:(\d+)\$)?([sd])/g;

export function matchLocale(requested, locales) {
  for (const value of requested) {
    let locale;
    try { locale = new Intl.Locale(value); }
    catch { continue; }
    if (locales.includes(locale.baseName)) return locale.baseName;
    const language = locale.language === "no" ? "nb" : locale.language;
    if (language === "zh") {
      if (locale.script && locale.script !== "Hans" && locale.script !== "Hant") continue;
      const traditional = locale.script ? locale.script === "Hant" : chineseTraditionalRegions.has(locale.region);
      return traditional ? "zh-Hant" : "zh-Hans";
    }
    const match = locales.find((item) => item.split("-")[0] === language);
    if (match && (!locale.script || locale.script === new Intl.Locale(match).maximize().script)) return match;
  }
  return "en";
}

export function messagePlaceholderSignature(message) {
  let sequential = 1;
  return Array.from(message.matchAll(placeholder), ([, position, type]) => `${position ?? sequential++}:${type}`).sort().join(",");
}

export function formatMessage(message, locale, values) {
  let next = 0;
  return message.replace(placeholder, (match, position, type) => {
    const value = values[position ? Number(position) - 1 : next++];
    if (value == null) return match;
    if (type !== "d" || typeof value !== "number") return value;
    if (!numberFormatters.has(locale)) numberFormatters.set(locale, new Intl.NumberFormat(locale, { maximumFractionDigits: 0 }));
    return numberFormatters.get(locale).format(value);
  });
}

export function isolateBranchName(name, locale) {
  return /^(ar|fa|he|ur)(-|$)/i.test(locale) || /[\u0590-\u08ff\ufb1d-\ufdff\ufe70-\ufefc]/u.test(name)
    ? `\u2068${name}\u2069` : name;
}
