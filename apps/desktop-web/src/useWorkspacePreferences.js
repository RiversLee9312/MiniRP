import { useCallback, useEffect, useLayoutEffect, useMemo, useState, useSyncExternalStore } from "react";
import { request } from "./api.js";
import { loadLanguage, resolveLocale, setDocumentLocale, translator } from "./i18n.js";

const darkQuery = "(prefers-color-scheme: dark)";
const defaultPreferences = { locale: "", theme: "system_default", thoughts: false, professionalMode: false, readingSpeed: 16, ensembleReadingAnimation: true };

function subscribeToSystemTheme(change) {
  const media = matchMedia(darkQuery);
  media.addEventListener("change", change);
  return () => media.removeEventListener("change", change);
}

function systemIsDark() {
  return matchMedia(darkQuery).matches;
}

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
  const systemDark = useSyncExternalStore(subscribeToSystemTheme, systemIsDark);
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
    function syncPreferences(event) {
      if (event.key !== "minirp.ui") return;
      let saved;
      try { saved = JSON.parse(event.newValue); }
      catch { return; }
      if (!saved) return;
      if (typeof saved.professionalMode === "boolean") setProfessionalMode(saved.professionalMode);
      setPreferences(current => {
        const ensembleReadingAnimation = typeof saved.ensembleReadingAnimation === "boolean"
          ? saved.ensembleReadingAnimation : current.ensembleReadingAnimation;
        const readingSpeed = Number.isFinite(saved.readingSpeed) ? saved.readingSpeed : current.readingSpeed;
        return current.ensembleReadingAnimation === ensembleReadingAnimation && current.readingSpeed === readingSpeed
          ? current : { ...current, ensembleReadingAnimation, readingSpeed };
      });
    }
    window.addEventListener("storage", syncPreferences);
    return () => window.removeEventListener("storage", syncPreferences);
  }, [setProfessionalMode]);
  useLayoutEffect(() => setDocumentLocale(locale), [locale]);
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
