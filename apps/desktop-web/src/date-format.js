import { dateFormats } from "virtual:minirp-date-formats";
import { localizedDateFormatter } from "../../android/genui/locale-date-formats.mjs";
import { webDatePatterns } from "./date-format-options.js";

export function dateFormatter(locale, key) {
  // Chromium can report Punjabi support while giving it generic month names such as “M08”.
  return localizedDateFormatter(locale || "en", webDatePatterns, dateFormats[locale], key, locale === "pa");
}
