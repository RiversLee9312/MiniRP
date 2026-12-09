function displayInLocale(value, locale) {
  if (!value?.display_locales) return value;
  const { display_locales: variants, ...shared } = value;
  return { ...shared, ...variants[locale] };
}

export function displayEvent(event, locale) {
  const language = locale.toLowerCase();
  const block = (item) => displayInLocale(item, language);
  event = block(event);
  if (Array.isArray(event.chat?.blocks)) return { ...event, chat: { ...event.chat, blocks: event.chat.blocks.map(block) } };
  if (Array.isArray(event.blocks)) return { ...event, blocks: event.blocks.map(block) };
  return event;
}
