import { readFileSync } from "node:fs";
import { join } from "node:path";
import { expect, test } from "@playwright/test";

const credentials = process.env.HAYYIZ_AUTH_BROWSER_FIXTURES;
test.skip(!credentials || process.env.HAYYIZ_STAGE20_RESTORE !== "1", "Run through Verify-Stage20.ps1.");
test.setTimeout(90000);

test("opens restored parcel documents and the restored conversation in the browser", async ({ page }) => {
  const password = readFileSync(join(credentials!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(line => line.startsWith("clerk01\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing disposable clerk.");
  page.setDefaultTimeout(15000);
  await page.goto("/sign-in", { waitUntil: "domcontentloaded", timeout: 40000 });
  await page.getByLabel("Username").fill("clerk01");
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL("/workspace/office", { timeout: 30000 });

  const search = page.getByRole("searchbox", { name: "Search parcels" });
  await search.fill("MU 21");
  await search.press("Enter");
  await page.locator(".office-results").getByRole("button", { name: /^MU 21/ }).click();
  await expect(page.getByRole("heading", { name: "MU 21", exact: true })).toBeVisible();
  await page.getByRole("tab", { name: "Documents" }).click();
  await page.locator(".office-doc-list li").filter({ has: page.getByRole("heading", { name: "Revised document" }) })
    .getByRole("button", { name: "Version history", exact: true }).click();
  const originals = page.getByRole("list", { name: "Version history" }).getByRole("link", { name: "Download", exact: true });
  await expect(originals).toHaveCount(2);
  const earlier = await originals.last().getAttribute("href");
  expect(earlier).toContain("/versions/1/download");
  const restored = await page.request.get(earlier!);
  expect(restored.status()).toBe(200);
  const samples = join(__dirname, "..", "..", "src", "Hayyiz.Seed", "Samples");
  expect(await restored.body()).toEqual(readFileSync(join(samples, "handover.pdf")));

  await page.getByRole("navigation", { name: "Workspace" }).getByRole("link", { name: "Messages" }).click();
  await expect(page.getByRole("status").filter({ hasText: /^Connected$/ })).toBeVisible({ timeout: 20000 });
  await page.getByRole("complementary", { name: "Inbox" }).getByRole("button", { name: /editor01/ }).click();
  const attachment = page.locator(".chat-history").getByRole("link", { name: "survey.jpg", exact: true });
  await expect(attachment).toBeVisible();
  const chatFile = await page.request.get((await attachment.getAttribute("href"))!);
  expect(chatFile.status()).toBe(200);
  expect(await chatFile.body()).toEqual(readFileSync(join(samples, "survey.jpg")));
});
