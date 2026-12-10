import type { Metadata } from "next";
import { cookies } from "next/headers";
import "@fontsource-variable/dm-sans";
import "@fontsource/cairo/400.css";
import "@fontsource/cairo/500.css";
import "@fontsource/cairo/600.css";
import "@fontsource/cairo/700.css";
import "@fontsource/ibm-plex-mono/latin-400.css";
import "ol/ol.css";
import "./globals.css";
import "./office/office.css";
import { PreferencesProvider } from "./preferences";

export const metadata: Metadata = {
  title: "ACUD · New Administrative Capital GIS",
  description: "Administrative Capital for Urban Development — Enterprise GIS & Land Governance",
  icons: {
    icon: [
      { url: "/acud-mark-light.png", type: "image/png" },
      { url: "/favicon.ico" },
    ],
    shortcut: "/favicon.ico",
  },
};

export default async function Layout({ children }: Readonly<{ children: React.ReactNode }>) {
  const settings = await cookies();
  const locale = settings.get("acud_locale")?.value === "ar" ? "ar" : "en";
  const theme = settings.get("acud_theme")?.value === "dark" ? "dark" : "light";
  return <html lang={locale} dir={locale === "ar" ? "rtl" : "ltr"} data-theme={theme}>
    <body><PreferencesProvider initialLocale={locale} initialTheme={theme}>{children}</PreferencesProvider></body>
  </html>;
}
