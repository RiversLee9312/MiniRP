import { english, loaders, names } from "virtual:minirp-languages";
import { formatMessage, isolateBranchName, matchLocale } from "./locale-format.js";

const messages = { en: english };
export async function loadLanguage(locale) {
  if (!messages[locale]) messages[locale] = (await loaders[locale]()).default;
}
export const locales = ["en", ...Object.keys(loaders)].sort((a, b) => a.localeCompare(b));
const rightToLeft = new Set(["ar", "fa", "he", "ur"]);
export const resolveLocale = (requested = []) => matchLocale(requested, locales);

export function setDocumentLocale(locale) {
  document.documentElement.lang = locale;
  document.documentElement.dir = isRightToLeft(locale) ? "rtl" : "ltr";
}

export function isRightToLeft(locale) {
  return rightToLeft.has(locale.split("-")[0]);
}

export function translator(locale) {
  return (key, ...values) => {
    const message = messages[locale]?.[key] || messages.en[key] || key;
    return formatMessage(message, locale, key === "branch_title" && values.length ? [isolateBranchName(values[0], locale)] : values);
  };
}

export function traceActionCount(count, locale) {
  const language = locale || "en";
  const category = new Intl.PluralRules(language).select(count);
  const labels = messages[language] || messages.en;
  const message = labels["trace_actions_" + category] || labels.trace_actions_other ||
    messages.en[count === 1 ? "trace_actions_one" : "trace_actions_other"];
  return formatMessage(message ?? "%d", language, [count]);
}

export function languageName(locale) {
  return names[locale] ?? locale;
}
