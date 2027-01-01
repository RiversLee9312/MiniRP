const chineseTraditionalRegions = new Set(["TW", "HK", "MO"]);
const numberFormatters = new Map();
const placeholder = /%(?:(\d+)\$)?([sd])/g;
const graphemeSegmenter = typeof Intl.Segmenter === "function" ? new Intl.Segmenter() : null;

export function graphemes(text) {
  return graphemeSegmenter ? Array.from(graphemeSegmenter.segment(text), item => item.segment) : Array.from(text);
}

// Chromium can omit locale data even when it supports the locale's digits.
const numberFallbacks = {
  ug: ["en-US", "سېكۇنت", "مىللىسېكۇنت"],
  ne: ["en-IN-u-nu-deva", "सेकेन्ड", "मि.से."],
  lo: ["de-DE-u-nu-latn", "ວິ", "ມລວ"],
  bo: ["en-US", "སྐར་ཆ་", "སྐར་ཆ་སྟོང་ཆ་"],
  my: ["en-US-u-nu-mymr", "စက္ကန့်", "မီလီစက္ကန့်"],
  km: ["en-US", "វិនាទី", "ម.វិ"],
  pa: ["en-IN", "ਸਕਿੰਟ", "ਮਿਲੀਸਕਿੰਟ"],
};

export function localizedNumberFormatter(locale, options) {
  if (!locale) return new Intl.NumberFormat("en", options);
  const fallback = numberFallbacks[locale];
  // Full ICU supplies root-language abbreviations for these two unit labels.
  const preferLocalizedUnits = options?.style === "unit" && (locale === "bo" || locale === "my");
  if (!fallback || locale !== "pa" && !preferLocalizedUnits && Intl.NumberFormat.supportedLocalesOf(locale).length) {
    return new Intl.NumberFormat([locale, "en"], options);
  }
  const [proxy, second, millisecond] = fallback;
  if (options?.style === "unit" && (options.unit === "second" || options.unit === "millisecond")) {
    const number = new Intl.NumberFormat(proxy, { ...options, style: "decimal" });
    const label = options.unit === "second" ? second : millisecond;
    return { format: value => `${number.format(value)} ${label}` };
  }
  const number = new Intl.NumberFormat(proxy, options);
  if (locale === "lo" && options?.style === "percent") {
    return { format: value => number.format(value).replace(/\s+%$/u, "%") };
  }
  return number;
}

// The entries describe joining two names, intermediate names, and the final name.
const lists = {
  ug: { conjunction: [" ۋە ", ", ", " ۋە "], unit: ["، ", "، ", "، "] },
  ne: { conjunction: [" र ", ", ", " र "], unit: [" ", ", ", ", "] },
  lo: { conjunction: [" ແລະ ", ", ", " ແລະ "], unit: [", ", ", ", ", "] },
  bo: { conjunction: [" དང་ ", "། ", " དང་ "], unit: ["། ", "། ", "། "] },
  my: { conjunction: ["နှင့် ", " - ", "နှင့် "], unit: ["နှင့် ", " - ", "နှင့် "] },
  km: { conjunction: [" និង​", ", ", " និង "], unit: [" ", " ", " "] },
  pa: { conjunction: [" ਅਤੇ ", ", ", " ਅਤੇ "], unit: [", ", ", ", ", "] },
};

export function localizedListFormatter(locale, options) {
  if (!locale) return new Intl.ListFormat("en", options);
  const fallback = lists[locale]?.[options?.type ?? "conjunction"];
  if (!fallback || !["ug", "bo"].includes(locale) && Intl.ListFormat.supportedLocalesOf(locale).length) {
    return new Intl.ListFormat([locale, "en"], options);
  }
  const [pair, middle, end] = fallback;
  return { format: (items) => items.length < 3 ? items.join(pair) : `${items.slice(0, -1).join(middle)}${end}${items.at(-1)}` };
}

export function isRightToLeft(locale) {
  return /^(?:ar|fa|he|ug|ur)(?:-|$)/i.test(locale);
}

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
    if (!numberFormatters.has(locale)) numberFormatters.set(locale, localizedNumberFormatter(locale, { maximumFractionDigits: 0 }));
    return numberFormatters.get(locale).format(value);
  });
}

export function isolateBranchName(name, locale) {
  return isRightToLeft(locale) || /[\u0590-\u08ff\ufb1d-\ufdff\ufe70-\ufefc]/u.test(name)
    ? `\u2068${name}\u2069` : name;
}
