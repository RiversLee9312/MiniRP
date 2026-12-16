import { interfaceMessage } from "./interfaceMessages.js";

export const workspaceClient = crypto.randomUUID();
let interfaceLocale = "en";

export function setInterfaceLocale(locale) { interfaceLocale = locale; }

async function check(response) {
  if (response.ok) return response;
  const error = await response.json().catch(() => ({}));
  const detail = error.error || error.message || response.statusText;
  const failure = new Error(interfaceMessage(interfaceLocale, error, detail), { cause: detail });
  failure.code = error.code;
  failure.status = response.status;
  throw failure;
}

export async function request(path, body, signal) {
  const response = await check(await fetch(path, body === undefined ? { signal } : {
    signal,
    method: "POST",
    headers: { "X-MiniRP-Client": workspaceClient,
      ...(body instanceof FormData ? {} : { "Content-Type": "application/json" }) },
    body: body instanceof FormData ? body : JSON.stringify(body),
  }));
  return response.json();
}

export const send = (op, parameters = {}, signal) => request("/api/command", { ...parameters, op }, signal);

export function transcriptPage(scope, before, locale, signal) {
  const query = new URLSearchParams({ ...scope, before });
  if (locale) query.set("locale", locale);
  return request("/api/transcript?" + query, undefined, signal);
}

export function archivedChatPage(scope, before, locale, signal) {
  const query = new URLSearchParams(scope);
  if (before) query.set("before", before);
  if (locale) query.set("locale", locale);
  return request("/api/ensemble/archive?" + query, undefined, signal);
}

export function presetActivityPage(scope, before, locale, signal) {
  const query = new URLSearchParams({ ...scope, locale });
  if (before) query.set("before", before);
  return request("/api/preset/activity?" + query, undefined, signal);
}

export function upload(path, files) {
  const form = new FormData();
  for (const file of files) form.append("files", file);
  return request(path, form);
}

export async function download(data) {
  const response = await check(await fetch("/api/export", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(data),
  }));
  const name = response.headers.get("content-disposition")?.match(/filename\*=UTF-8''([^;]+)/i)?.[1];
  const url = URL.createObjectURL(await response.blob());
  const link = document.createElement("a");
  link.href = url;
  link.download = name ? decodeURIComponent(name) : data.name || "MiniRP";
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export function assetUrl(url, scope = {}, options = {}) {
  return "/api/asset?" + new URLSearchParams({ url, ...scope, ...options });
}

export function attachmentUrl(file, inline = false) {
  const query = new URLSearchParams({ name: file.name });
  if (inline) {
    query.set("inline", "1");
    if (file.mime) query.set("mime", file.mime);
  }
  return "/api/attachment/" + encodeURIComponent(file.id) + "?" + query;
}
