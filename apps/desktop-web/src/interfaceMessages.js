import { translator } from "./i18n.js";

export function interfaceMessage(locale, payload, fallback) {
  const key = payload?.message_key;
  if (!key || key === "core_error_operation" && locale === "en") return fallback;
  const translated = translator(locale)(key, ...(payload.message_args || []));
  if (translated === key) return fallback;
  return key === "core_error_operation" && fallback ? `${translated}\n${fallback}` : translated;
}
