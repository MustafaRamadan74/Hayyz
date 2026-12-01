import type { Metadata } from "next";
import { cookies } from "next/headers";
import "@fontsource-variable/dm-sans";
import "@fontsource/ibm-plex-mono/latin-400.css";
import "ol/ol.css";
import "./globals.css";
import "./office/office.css";
import { PreferencesProvider } from "./preferences";

export const metadata: Metadata = {
  title: "Hayyiz · Spatial workspace",
  description: "Local land and asset workspace."
};

export default async function Layout({ children }: Readonly<{ children: React.ReactNode }>) {
  const settings = await cookies();
  const locale = settings.get("hayyiz_locale")?.value === "ar" ? "ar" : "en";
  const theme = settings.get("hayyiz_theme")?.value === "light" ? "light" : "dark";
  return <html lang={locale} dir={locale === "ar" ? "rtl" : "ltr"} data-theme={theme}>
    <body><PreferencesProvider initialLocale={locale} initialTheme={theme}>{children}</PreferencesProvider></body>
  </html>;
}
