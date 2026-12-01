import { readFileSync } from "node:fs";
import { join } from "node:path";
import { test, expect } from "@playwright/test";

const folder = process.env.HAYYIZ_AUTH_BROWSER_FIXTURES;
test.skip(!folder, "Run the stage 07 verifier with its disposable browser credentials.");

test("signs in and out through the same-origin website", async ({ page, request }) => {
  // The disposable verifier starts a fresh Next development server for this route.
  test.setTimeout(90_000);
  const rows = readFileSync(join(folder!, "demo-logins.txt"), "utf8").split(/\r?\n/);
  const password = rows.find(line => line.startsWith("clerk01\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing disposable browser fixture.");
  expect((await request.get("/api/v1/me")).status()).toBe(401);
  await page.goto("/sign-in");
  await expect(page.getByRole("heading", { name: "Sign in to Hayyiz" })).toBeVisible();
  await page.getByLabel("Username").fill("clerk01");
  try { await page.getByLabel("Password").fill(password); }
  catch { throw new Error("Could not populate the disposable sign-in form."); }
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL(/\/workspace\/office$/, { timeout: 55_000 });
  await expect(page.getByRole("heading", { name: "Office workspace" })).toBeVisible();
  const session = (await page.context().cookies()).find(cookie => cookie.name === "hayyiz_session");
  expect(session?.httpOnly).toBe(true);
  expect(session?.sameSite).toBe("Strict");
  await page.reload();
  await expect(page.getByRole("heading", { name: "Office workspace" })).toBeVisible();
  await page.locator(".account-link").click();
  await expect(page.getByRole("heading", { name: "Your session" })).toBeVisible();
  await expect(page.getByText("Administrative Officer", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Sign out" }).click();
  await expect(page.getByRole("heading", { name: "Sign in to Hayyiz" })).toBeVisible();
  expect((await page.request.get("/api/v1/me")).status()).toBe(401);
});
