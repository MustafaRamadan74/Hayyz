import { readFileSync } from "node:fs";
import { join } from "node:path";
import { test, expect, type Page } from "@playwright/test";

const folder = process.env.ACUD_AUTH_BROWSER_FIXTURES;
test.skip(!folder, "Use the Stage 13 verifier and a disposable database.");
const sample = (...path: string[]) => join(__dirname, "..", "..", "src", "ACUD.Seed", "Samples", ...path);
const allocation = readFileSync(sample("allocation.pdf"));
const revision = readFileSync(sample("revision.pdf"));

async function signIn(page: Page) {
  const rows = readFileSync(join(folder!, "demo-logins.txt"), "utf8").split(/\r?\n/);
  const password = rows.find(line => line.startsWith("clerk01\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing disposable browser fixture.");
  await page.goto("/sign-in");
  await page.getByLabel("Username").fill("clerk01");
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL("/workspace/office", { timeout: 20_000 });
}

async function findParcel(page: Page, query: string, arabic = false) {
  const field = page.getByRole("searchbox", { name: arabic ? "البحث عن قطعة" : "Search parcels" });
  await field.fill(query);
  await field.press("Enter");
}

async function choose(page: Page, number: string) {
  await page.locator(".office-results").getByRole("button", { name: new RegExp("^" + number) }).click();
  await expect(page.getByRole("heading", { name: number, exact: true })).toBeVisible();
}

async function checkPreview(page: Page, title: string, content: Buffer, arabic: boolean) {
  const dialog = page.getByRole("dialog", { name: title, exact: true });
  await expect(dialog).toBeVisible();
  const iframe = dialog.locator("iframe");
  const path = await iframe.getAttribute("src");
  if (!path) throw new Error("Missing document preview source.");
  const res = await page.request.get(path);
  expect(res.ok()).toBe(true);
  expect(res.headers()["content-disposition"]).toMatch(/^inline/);
  expect(await res.body()).toEqual(content);
  await dialog.getByRole("button", { name: arabic ? "إغلاق" : "Close" }).click();
}

async function pdf(page: Page, arabic: boolean) {
  const rendered = page.waitForResponse(response => {
    const url = new URL(response.url());
    return url.pathname === "/api/v1/exports" && url.searchParams.get("format") === "pdf";
  }, { timeout: 30000 });
  await page.getByRole("button", { name: arabic ? "فتح PDF" : "Open PDF", exact: true }).click();
  const response = await rendered;
  expect(response.status()).toBe(200);
  expect(response.headers()["content-language"]).toBe(arabic ? "ar" : "en");
  const dialog = page.getByRole("dialog", { name: arabic ? "بطاقة القطعة PDF" : "Parcel PDF" });
  await expect(dialog.locator("iframe")).toHaveAttribute("src", /^blob:/, { timeout: 12000 });
  const signature = await dialog.locator("iframe").evaluate(async (frame: HTMLIFrameElement) => {
    const response = await fetch(frame.src);
    const blob = await response.blob();
    return (await blob.slice(0, 5).text()) + " " + blob.type;
  });
  expect(signature).toBe("%PDF- application/pdf");
  const arriving = page.waitForEvent("download");
  await dialog.getByRole("link", { name: arabic ? "تنزيل" : "Download", exact: true }).click();
  const download = await arriving;
  expect(download.suggestedFilename()).toBe("parcel.pdf");
  await dialog.getByRole("button", { name: arabic ? "إغلاق" : "Close" }).click();
}

test("Office finds MU-20 beyond the map extent and handles the parcel file in both languages", async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  await page.setViewportSize({ width: 1440, height: 920 });
  await signIn(page);
  const map = page.locator(".office-map .map-surface");
  await expect(map.locator("canvas").first()).toBeVisible();
  await expect(map).toHaveAttribute("data-extent", /,/);
  const box = (await map.boundingBox())!;
  const y = box.y + box.height - 45;
  await page.mouse.move(box.x + box.width - 24, y);
  await page.mouse.down();
  await page.mouse.move(box.x + 28, y, { steps: 12 });
  await page.mouse.up();
  await expect.poll(async () => Number((await map.getAttribute("data-extent"))?.split(",")[0])).toBeGreaterThan(650060);
  await findParcel(page, "MU-20");
  await expect(page.locator(".office-results").getByRole("button")).toHaveCount(1);
  await choose(page, "MU 20");
  await expect.poll(async () => Number((await map.getAttribute("data-extent"))?.split(",")[0])).toBeLessThan(650000);
  await expect(page.locator(".office-attributes bdi").filter({ hasText: "District A قطعة MU 20" })).toHaveAttribute("dir", "rtl");
  await page.getByRole("tab", { name: "Sheets" }).click();
  await expect(page.locator(".office-linked-rows")).toContainText("Demo allocation sheet");
  await page.getByRole("tab", { name: "Documents" }).click();
  const item = page.locator(".office-doc-list > li").filter({ has: page.getByRole("heading", { name: "Allocation decision" }) });
  await item.getByRole("button", { name: "Preview", exact: true }).click();
  await checkPreview(page, "Allocation decision", allocation, false);
  await item.getByRole("button", { name: "Add version" }).click();
  let form = page.getByRole("dialog", { name: "Add version" });
  await form.getByLabel("File").setInputFiles(sample("revision.pdf"));
  await form.getByLabel("Document date (optional)").fill("2026-01-15");
  await form.getByLabel("Reason for update").fill("Test the revised PDF");
  await form.getByRole("button", { name: "Upload", exact: true }).click();
  await expect(page.getByRole("status").filter({ hasText: "Document saved." })).toContainText("Version 2");
  const versions = item.getByRole("list", { name: "Version history" });
  await expect(versions.getByRole("listitem")).toHaveCount(2);
  await expect(versions.getByRole("listitem").first()).toContainText("revision.pdf");
  const old = versions.getByRole("listitem").last();
  const oldDownload = await old.getByRole("link", { name: "Download" }).getAttribute("href");
  expect(await (await page.request.get(oldDownload!)).body()).toEqual(allocation);
  await pdf(page, false);

  await page.getByRole("button", { name: "Switch to Arabic" }).click();
  await expect(page.locator("html")).toHaveAttribute("dir", "rtl");
  await expect(map).toHaveAttribute("dir", "ltr");
  await findParcel(page, "MU-22", true);
  await choose(page, "MU 22");
  await page.getByRole("tab", { name: "المستندات" }).click();
  await expect(page.getByRole("status").filter({ hasText: "لا توجد مستندات مرفقة" })).toBeVisible();
  await page.getByRole("button", { name: "رفع مستند" }).click();
  form = page.getByRole("dialog", { name: "رفع مستند" });
  await form.getByLabel("عنوان المستند").fill("Survey ملف");
  await form.getByLabel("سبب التحديث").fill("اختبار مستند القطعة");
  await expect(form.getByLabel("عنوان المستند")).toHaveAttribute("dir", "rtl");
  await form.getByLabel("الملف", { exact: true }).setInputFiles(sample("survey.jpg"));
  await form.getByRole("button", { name: "رفع", exact: true }).click();
  await expect(page.getByRole("status").filter({ hasText: "تم حفظ المستند." })).toContainText("الإصدار 1");

  await findParcel(page, "MU-20", true);
  await choose(page, "MU 20");
  await page.getByRole("tab", { name: "المستندات" }).click();
  await item.getByRole("button", { name: "إضافة إصدار" }).click();
  form = page.getByRole("dialog", { name: "إضافة إصدار" });
  await form.getByLabel("سبب التحديث").fill("نسخة اختبار محدثة");
  await form.getByLabel("الملف", { exact: true }).setInputFiles({ name: "Survey محضر.pdf", mimeType: "application/pdf", buffer: revision });
  await form.getByRole("button", { name: "رفع", exact: true }).click();
  await expect(page.getByRole("status").filter({ hasText: "تم حفظ المستند." })).toContainText("الإصدار 3");
  await item.getByRole("button", { name: "معاينة", exact: true }).first().click();
  await checkPreview(page, "Allocation decision", revision, true);
  await pdf(page, true);
  await page.screenshot({ path: testInfo.outputPath("office-arabic-documents.png") });

  await findParcel(page, "MU-24", true);
  await choose(page, "MU 24");
  await page.getByRole("tab", { name: "السجل" }).click();
  await expect(page.locator(".office-history")).toContainText("الإصدار 2");
  await findParcel(page, "unknown-office-search-13", true);
  await expect(page.getByText("لا توجد قطع متاحة تطابق البحث.")).toBeVisible();
  await expect(page.getByRole("button", { name: /تحرير الحدود|تقسيم|دمج|Edit boundaries|Split/i })).toHaveCount(0);
  const match = await (await page.request.get("/api/v1/features/search?q=MU-20")).json();
  const csrf = await (await page.request.get("/api/v1/auth/csrf")).json();
  const denied = await page.request.post("/api/v1/spatial/preview", {
    headers: { "X-CSRF-Token": csrf.token },
    data: { operation: "move", layerId: "cp_parcel", scopeId: "a6100000-0000-4000-8000-000000000001",
      srid: 22992, sources: [{ featureId: match.items[0].featureId, baseVersion: 1 }], deltaX: 5, deltaY: 0 },
  });
  expect(denied.status()).toBe(403);
});

test("Office switches local map layers and measures without editing parcels", async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1440, height: 920 });
  await signIn(page);
  const map = page.locator(".office-map .map-surface");
  await expect(map).toHaveAttribute("data-extent", /,/);
  await page.getByText("Layers", { exact: true }).click();
  await page.getByRole("checkbox", { name: "Show local grid" }).uncheck();
  await expect(map).toHaveClass(/plain-map/);
  const layerResponse = page.waitForResponse(response => response.url().includes("/layers/au_cluster/features?"));
  await page.getByRole("checkbox", { name: "Clusters", exact: true }).check();
  expect((await layerResponse).ok()).toBe(true);
  const opacity = page.getByRole("slider", { name: "Clusters Opacity" });
  await opacity.focus();
  await page.keyboard.press("ArrowLeft");
  await expect(opacity).toHaveValue("95");
  await page.getByText("Layers", { exact: true }).click();
  await page.getByRole("button", { name: "Measure distance", exact: true }).click();
  const box = (await map.boundingBox())!;
  await page.mouse.click(box.x + 50, box.y + 90);
  await page.mouse.dblclick(box.x + 105, box.y + 110);
  await expect(page.getByRole("status", { name: "Measurement", exact: true })).toContainText("m");
  await page.getByRole("button", { name: "Clear measurement", exact: true }).click();
  await expect(page.getByRole("status", { name: "Measurement", exact: true })).toHaveCount(0);
  await findParcel(page, "MU-20");
  await choose(page, "MU 20");
  await page.getByRole("tab", { name: "Documents" }).click();
  await expect(page.getByRole("heading", { name: "Allocation decision" })).toBeVisible();
  await page.screenshot({ path: testInfo.outputPath("office-english-documents.png") });
});
