"use client";

import { createContext, useContext, useState, type ReactNode } from "react";
import { Toaster } from "sonner";
import type { Locale, Theme } from "./lib/workspace";
import { getCopy } from "./lib/copy";
import { Icon } from "./icons";

type Preferences = { locale: Locale; theme: Theme; toggleLocale: () => void; toggleTheme: () => void };
const PreferencesContext = createContext<Preferences | null>(null);

export function savePreference(name: string, value: string) {
  document.cookie = name + "=" + value + "; Path=/; Max-Age=31536000; SameSite=Lax"
    + (location.protocol === "https:" ? "; Secure" : "");
}

export function PreferencesProvider({ initialLocale, initialTheme, children }: {
  initialLocale: Locale; initialTheme: Theme; children: ReactNode;
}) {
  const [locale, setLocale] = useState(initialLocale);
  const [theme, setTheme] = useState(initialTheme);

  function toggleLocale() {
    const next = locale === "en" ? "ar" : "en";
    savePreference("acud_locale", next);
    document.documentElement.lang = next;
    document.documentElement.dir = next === "ar" ? "rtl" : "ltr";
    setLocale(next);
  }

  function toggleTheme() {
    const next = theme === "dark" ? "light" : "dark";
    savePreference("acud_theme", next);
    document.documentElement.dataset.theme = next;
    setTheme(next);
  }

  return <PreferencesContext.Provider value={{ locale, theme, toggleLocale, toggleTheme }}>
    {children}
    <Toaster position="top-center" offset={16} mobileOffset={16} duration={4000} theme={theme} richColors closeButton visibleToasts={4} />
  </PreferencesContext.Provider>;
}

export function usePreferences() {
  const preferences = useContext(PreferencesContext);
  if (!preferences) throw new Error("Preferences provider required.");
  return { ...preferences, copy: getCopy(preferences.locale) };
}

export function PreferenceControls() {
  const { copy, theme, toggleLocale, toggleTheme } = usePreferences();
  const themeLabel = theme === "dark" ? copy.themeLight : copy.themeDark;
  return <div className="ui-actions">
    <button type="button" className="icon-button" aria-label={copy.language} title={copy.language} onClick={toggleLocale}>
      <Icon name="language" />
    </button>
    <button type="button" className="icon-button" aria-label={themeLabel} title={themeLabel} onClick={toggleTheme}>
      <Icon name={theme === "dark" ? "sun" : "moon"} />
    </button>
  </div>;
}
