import type { Metadata } from "next";
import "@fontsource-variable/dm-sans";
import "@fontsource/ibm-plex-mono/latin-400.css";
import "ol/ol.css";
import "./globals.css";

export const metadata: Metadata = {
  title: "Hayyiz · Spatial workspace",
  description: "Local land and asset workspace."
};

export default function Layout({ children }: Readonly<{ children: React.ReactNode }>) {
  return <html lang="en" dir="ltr"><body>{children}</body></html>;
}
