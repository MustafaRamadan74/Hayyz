import { test, expect } from "@playwright/test";

test("loads the reference from PostGIS and draws it in local metres", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("heading", { name: "Spatial workspace" })).toBeVisible();
  await expect(page.getByText("Database connected")).toBeVisible();
  await expect(page.getByText("2,400")).toBeVisible();
  await expect(page.getByText("EPSG:22992")).toBeVisible();
  const map = page.getByRole("region", { name: "Reference polygon map" });
  const canvas = map.locator("canvas").first();
  await expect(canvas).toBeVisible();
  // The survey rectangle is centered by view.fit. The surrounding grid is CSS.
  await expect.poll(() => canvas.evaluate((element: HTMLCanvasElement) => {
    const context = element.getContext("2d");
    if (!context) return false;
    const [red, green, , alpha] = context.getImageData(element.width / 2, element.height / 2, 1, 1).data;
    return alpha > 0 && green > red;
  })).toBe(true);
  await map.getByTitle("Zoom in").click();
});

test("opens the live controller documentation from the workspace", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("link", { name: "Swagger UI" }).click();
  await expect(page.getByRole("button", { name: "GET /api/v1/health", exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "GET /api/v1/system/reference-geometry", exact: true })).toBeVisible();
});

test("prints the local reference sheet to PDF in Chromium", async ({ page }, testInfo) => {
  await page.goto("/");
  await expect(page.getByText("2,400")).toBeVisible();
  await expect(page.getByRole("region", { name: "Reference polygon map" }).locator("canvas").first()).toBeVisible();
  await page.evaluate(() => document.fonts.ready.then(() => true));
  const pdf = await page.pdf({ path: testInfo.outputPath("reference.pdf"), format: "A4", landscape: true, printBackground: true });
  expect(pdf.subarray(0, 5).toString()).toBe("%PDF-");
  expect(pdf.toString("latin1")).toMatch(/\/Type\s*\/Page\b/);
  expect(pdf.subarray(-16).toString()).toContain("%%EOF");
});
