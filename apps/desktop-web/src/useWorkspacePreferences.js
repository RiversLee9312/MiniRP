import { useCallback, useEffect, useMemo, useState } from "react";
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
  const setProfessionalMode = useCallback(mode => {
    setPreferences(value => value.professionalMode === mode ? value : { ...value, professionalMode: mode });
  }, []);
  const loadSettings = useCallback(() => {
    run(async () => {
      const current = await request("/api/settings");
      setSettings(current);
      if (current.preferences) {
        const saved = tabLocale();
        const locale = saved ?? current.preferences.locale ?? defaultPreferences.locale;
        if (saved === null) saveTabLocale(locale);
        const initial = { ...defaultPreferences, ...current.preferences, locale };
        setPreferences(initial);
        localStorage.setItem("minirp.ui", JSON.stringify(initial));
      }
    });
  }, [run]);
  useEffect(() => {
    const change = (event) => setSystemDark(event.matches);
    function syncProfessionalMode(event) {
      if (event.key !== "minirp.ui") return;
      let mode;
      try { mode = JSON.parse(event.newValue)?.professionalMode; }
      catch { return; }
      if (typeof mode === "boolean") setProfessionalMode(mode);
    }
    systemTheme.addEventListener("change", change);
    setSystemDark(systemTheme.matches);
    window.addEventListener("storage", syncProfessionalMode);
    return () => {
      systemTheme.removeEventListener("change", change);
      window.removeEventListener("storage", syncProfessionalMode);
    };
  }, [setProfessionalMode]);
  useEffect(() => setDocumentLocale(locale), [locale]);
  function savePreferences(value) {
    if (value.locale !== preferences.locale) saveTabLocale(value.locale);
    setPreferences(value);
    run(async () => {
      try { await request("/api/preferences", value); }
      catch (error) {
        if (value.professionalMode !== preferences.professionalMode) setProfessionalMode(preferences.professionalMode);
        throw error;
      }
      // Write only locally saved preferences. Rewriting on every storage
      // event would echo a different tab's theme and language back to it.
      localStorage.setItem("minirp.ui", JSON.stringify(value));
    });
  }
  return { preferences, settings, setSettings, loadSettings, dark, locale, t, savePreferences, setProfessionalMode };
}

export function loadInitialWorkspaceLanguage() {
  const preferred = loadPreferences().locale;
  return loadLanguage(resolveLocale(preferred ? [preferred] : navigator.languages));
}
