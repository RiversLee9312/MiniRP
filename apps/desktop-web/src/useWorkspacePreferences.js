import { useEffect, useMemo, useState } from "react";
import { request } from "./api.js";
import { loadLanguage, resolveLocale, setDocumentLocale, translator } from "./i18n.js";

const systemTheme = matchMedia("(prefers-color-scheme: dark)");
const defaultPreferences = { locale: "", theme: "system_default", thoughts: false, professionalMode: false, readingSpeed: 16 };

function tabLocale() {
  try { return sessionStorage.getItem("minirp.locale"); }
  catch { return null; }
}

function saveTabLocale(locale) {
  try { sessionStorage.setItem("minirp.locale", locale); }
  catch { /* The active tab can still change language. */ }
}

function loadPreferences() {
  let saved;
  try { saved = JSON.parse(localStorage.getItem("minirp.ui")); }
  catch { saved = null; }
  const locale = tabLocale() ?? saved?.locale ?? defaultPreferences.locale;
  return { ...defaultPreferences, ...saved, locale };
}

export function useWorkspacePreferences(run) {
  const [preferences, setPreferences] = useState(loadPreferences);
  const [systemDark, setSystemDark] = useState(systemTheme.matches);
  const [settings, setSettings] = useState(null);
  const wantedLocale = resolveLocale(preferences.locale ? [preferences.locale] : navigator.languages);
  const [locale, setLocale] = useState(wantedLocale);
  useEffect(() => {
    let active = true;
    loadLanguage(wantedLocale).then(() => { if (active) setLocale(wantedLocale); },
      () => { if (active) setLocale("en"); });
    return () => { active = false; };
  }, [wantedLocale]);
  const t = useMemo(() => translator(locale), [locale]);
  const dark = preferences.theme === "dark" || preferences.theme === "system_default" && systemDark;
  useEffect(() => {
    run(async () => {
      const current = await request("/api/settings");
      setSettings(current);
      if (current.preferences) {
        const saved = tabLocale();
        const locale = saved ?? current.preferences.locale ?? defaultPreferences.locale;
        if (saved === null) saveTabLocale(locale);
        setPreferences({ ...defaultPreferences, ...current.preferences, locale });
      }
    });
    const change = (event) => setSystemDark(event.matches);
    systemTheme.addEventListener("change", change);
    return () => systemTheme.removeEventListener("change", change);
  }, [run]);
  useEffect(() => {
    setDocumentLocale(locale);
    localStorage.setItem("minirp.ui", JSON.stringify(preferences));
  }, [locale, preferences]);
  function savePreferences(value) {
    if (value.locale !== preferences.locale) saveTabLocale(value.locale);
    setPreferences(value);
    run(() => request("/api/preferences", value));
  }
  return { preferences, settings, setSettings, dark, locale, t, savePreferences };
}

export function loadInitialWorkspaceLanguage() {
  const preferred = loadPreferences().locale;
  return loadLanguage(resolveLocale(preferred ? [preferred] : navigator.languages));
}
