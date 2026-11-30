import { defineConfig } from "@playwright/test";

export default defineConfig({
  testDir: "./tests",
  use: { baseURL: process.env.HAYYIZ_PLAYWRIGHT_ORIGIN || "http://127.0.0.1:3000", channel: process.env.HAYYIZ_BROWSER_CHANNEL || "msedge", headless: true }
});
