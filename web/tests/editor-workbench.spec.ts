import { readFileSync } from "node:fs";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";

const fixtures = process.env.HAYYIZ_AUTH_BROWSER_FIXTURES;
test.skip(!fixtures, "Run the Stage 14 verifier with disposable data.");
test.setTimeout(100_000);
test.use({ viewport: { width: 1440, height: 900 } });

async function signIn(page: Page, user = "editor01", role = "editor") {
  const password = readFileSync(join(fixtures!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(row => row.startsWith(user + "\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing disposable account.");
  page.setDefaultTimeout(12_000);
  await page.goto("/sign-in");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL("/workspace/" + role);
}

async function select(page: Page, label: string) {
  await page.getByLabel("Find a feature").fill(label);
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await page.locator(".editor-results").getByRole("button", { name: label, exact: true }).click();
  await expect(page.getByRole("list", { name: "Approved features" })).toContainText(label);
}

async function tool(page: Page, value: string) {
  await page.getByLabel("Edit tool").selectOption(value);
}

async function preview(page: Page, endpoint = "preview") {
  const response = page.waitForResponse(result => result.url().endsWith("/spatial/" + endpoint)
    && result.request().method() === "POST");
  await page.getByRole("button", { name: "Preview edit" }).click();
  const result = await response;
  expect(result.ok(), await result.text()).toBe(true);
  await expect(page.getByRole("region", { name: "Draft comparison" })).toBeVisible();
  return result.json();
}

async function save(page: Page) {
  const response = page.waitForResponse(result => /\/spatial\/(shared-)?drafts(?:\/[^/]+)?$/.test(result.url())
    && ["POST", "PUT"].includes(result.request().method()));
  await page.getByRole("button", { name: "Save draft" }).click();
  const result = await response;
  expect(result.ok(), await result.text()).toBe(true);
  await expect(page.getByText("Draft saved", { exact: true })).toBeVisible();
  return result.json();
}

async function submit(page: Page) {
  const response = page.waitForResponse(result => result.url().endsWith("/submit") && result.request().method() === "POST");
  await page.getByRole("button", { name: "Submit for review" }).click();
  const result = await response;
  expect(result.ok(), await result.text()).toBe(true);
  await expect(page.getByText("Sent for review", { exact: true })).toBeVisible();
  return result.json();
}

async function mapPoint(page: Page, x: number, y: number) {
  const element = page.locator(".editor-map .map-surface");
  const extent = (await element.getAttribute("data-extent"))!.split(",").map(Number);
  const map = (await element.boundingBox())!;
  return { x: map.x + (x - extent[0]) * map.width / (extent[2] - extent[0]),
    y: map.y + (extent[3] - y) * map.height / (extent[3] - extent[1]) };
}

test("box-selects and sketches against the live local map", async ({ page }) => {
  const mapRead = page.waitForResponse(result => result.url().includes("/layers/cp_parcel/features?limit=500"));
  await signIn(page);
  expect((await mapRead).ok()).toBe(true);
  const surface = page.locator(".editor-map .map-surface");
  await expect.poll(async () => {
    const land = await mapPoint(page, 650030, 750020);
    return surface.locator("canvas").evaluateAll((canvases, point) => canvases.some(node => {
      const canvas = node as HTMLCanvasElement;
      const rect = canvas.getBoundingClientRect();
      if (!rect.width || !rect.height) return false;
      const rgba = canvas.getContext("2d")?.getImageData((point.x - rect.x) * canvas.width / rect.width,
        (point.y - rect.y) * canvas.height / rect.height, 1, 1).data;
      return Boolean(rgba && rgba[3] > 0 && rgba[1] > rgba[0]);
    }), land);
  }, { timeout: 12_000 }).toBe(true);
  await page.getByRole("button", { name: "Box select", exact: true }).click();
  await expect(page.getByRole("button", { name: "Box select", exact: true })).toHaveAttribute("aria-pressed", "true");
  const from = await mapPoint(page, 649994, 750044);
  const to = await mapPoint(page, 650113, 749994);
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  await page.mouse.move(to.x, to.y, { steps: 9 });
  await page.mouse.up();
  const selected = page.getByRole("list", { name: "Approved features" });
  await expect(selected.getByRole("listitem")).toHaveCount(2);
  await expect(selected).toContainText("MU 20");
  await expect(selected).toContainText("MU 21");
  await page.getByRole("button", { name: "Remove MU 20" }).click();
  await tool(page, "split");
  await page.getByRole("button", { name: "Sketch line" }).click();
  const start = await mapPoint(page, 650090, 749994);
  const finish = await mapPoint(page, 650090, 750046);
  await page.mouse.click(start.x, start.y);
  await page.mouse.click(finish.x, finish.y);
  await page.getByRole("button", { name: "Finish sketch" }).click();
  await expect(page.getByLabel("Sketch line (WKT)")).toHaveValue(/^LINESTRING/);
  const cut = await preview(page);
  expect(cut.results).toHaveLength(2);
  expect(cut.afterAreaSquareMetres).toBeCloseTo(2400, 4);
});

test("splits by a measured grid bearing and confirms business identifiers", async ({ page }) => {
  await signIn(page);
  await select(page, "MU 22");
  await tool(page, "split");
  await page.getByText("Distance and bearing", { exact: true }).click();
  for (const [field, value] of [["Start X (m)", "650150"], ["Start Y (m)", "749990"], ["Distance (m)", "60"], ["Grid bearing (°)", "0"]])
    await page.getByLabel(field, { exact: true }).fill(value);
  await page.getByRole("button", { name: "Apply segment" }).click();
  await expect(page.getByLabel("Sketch line (WKT)")).toHaveValue("LINESTRING(650150 749990,650150 750050)");
  const cut = await preview(page);
  expect(cut.results.map((part: { areaSquareMetres: number }) => part.areaSquareMetres)).toEqual([1200, 1200]);
  await expect(page.getByRole("button", { name: "Save draft" })).toBeDisabled();
  await page.getByLabel("Business identifier 1").fill("S14 LEFT");
  await page.getByLabel("Business identifier 2").fill("S14 RIGHT");
  await preview(page);
  const saved = await save(page);
  expect(saved.spatialDecision.operation).toBe("split");
  const submitted = await submit(page);
  expect(submitted.items.map((item: { operation: string }) => item.operation).sort()).toEqual(["archive", "create", "create"]);
});

test("reshapes an anchored edge and retains the feature identity", async ({ page }) => {
  await signIn(page);
  await select(page, "MU 20");
  await tool(page, "reshape");
  await page.getByLabel("Sketch line (WKT)").fill("LINESTRING(650000 750000,650030 749995,650060 750000)");
  await page.getByRole("combobox", { name: "Ring path to replace", exact: true }).selectOption("reverse");
  const result = await preview(page);
  expect(result.beforeAreaSquareMetres).toBe(2400);
  expect(result.afterAreaSquareMetres).toBe(2550);
  const saved = await save(page);
  expect(saved.items[0].featureId).toBe(result.results[0].featureId);
  expect(saved.items[0].geometryChanged).toBe(true);
  await submit(page);
});

test("replaces an approved geometry and keeps its sheet links", async ({ page }) => {
  await signIn(page);
  await select(page, "MU 24");
  await tool(page, "replace");
  await page.getByLabel("Geometry (WKT)").fill(
    "POLYGON((650080 750150,650140 750150,650140 750190,650080 750190,650080 750150),(650095 750160,650095 750170,650105 750170,650105 750160,650095 750160))");
  const replacement = await preview(page);
  expect(replacement.afterAreaSquareMetres).toBe(2300);
  const saved = await save(page);
  expect(saved.items[0].featureId).toBe(replacement.results[0].featureId);
  expect(saved.items[0].sheetLinksChanged).toBe(false);
  await submit(page);
});

test("moves a multipart feature, reloads and updates the same draft revision", async ({ page }) => {
  await signIn(page);
  await select(page, "MU 23");
  await tool(page, "move");
  await page.getByLabel("X offset (m)").fill("5");
  await page.getByLabel("Y offset (m)").fill("0");
  const moved = await preview(page);
  expect(moved.beforeAreaSquareMetres).toBe(moved.afterAreaSquareMetres);
  const first = await save(page);
  await expect(page).toHaveURL(/\?draft=/);
  await page.reload();
  await expect(page.getByRole("region", { name: "Draft comparison" })).toBeVisible();
  await expect(page.getByLabel("Edit tool")).toHaveValue("move");
  await page.getByLabel("X offset (m)").fill("2");
  await page.getByLabel("Y offset (m)").fill("0");
  const next = await preview(page);
  expect(next.results[0].geometry.coordinates[0][0][0][0])
    .toBeCloseTo(moved.results[0].geometry.coordinates[0][0][0][0] + 2, 4);
  const second = await save(page);
  expect(second.requestId).toBe(first.requestId);
  expect(second.revision).toBe(first.revision + 1);
  await submit(page);
});

test("merges two neighbors after resolving the conflicting fields", async ({ page }) => {
  await signIn(page);
  await select(page, "MU 21");
  await select(page, "MU 22");
  await tool(page, "merge");
  const first = await preview(page);
  expect(first.attributeConflicts).toContain("parcel_number");
  await expect(page.getByRole("button", { name: "Save draft" })).toBeDisabled();
  const inputs = page.locator(".editor-tool-form textarea");
  for (const input of await inputs.all()) await input.fill("S14 MERGE");
  const merged = await preview(page);
  expect(merged.attributeConflicts).toEqual([]);
  expect(merged.afterAreaSquareMetres).toBe(4800);
  const saved = await save(page);
  expect(saved.items.filter((item: { operation: string }) => item.operation === "archive")).toHaveLength(2);
  await submit(page);
});

test("adds, moves and deletes precise vertices, with undo, redo and layer snapping", async ({ page }) => {
  await signIn(page);
  await select(page, "MU 20");
  await tool(page, "vertices");
  await page.getByLabel("Vertex action").selectOption("add");
  await page.getByLabel("X (m)", { exact: true }).fill("649995");
  await page.getByLabel("Y (m)", { exact: true }).fill("750020");
  const added = await preview(page);
  expect(added.afterAreaSquareMetres).toBe(2500);
  await page.getByLabel("Vertex action").selectOption("move");
  await page.getByLabel("Vertex index").fill("1");
  await page.getByLabel("X (m)", { exact: true }).fill("650000.2");
  await page.getByText("Snapping", { exact: true }).click();
  const editLayer = await page.getByRole("combobox", { name: "Edit layer", exact: true }).locator("option:checked").textContent();
  await page.locator(".editor-details").filter({ hasText: "Snap tolerance" })
    .getByRole("combobox", { name: editLayer!, exact: true }).selectOption("edge");
  await page.getByRole("button", { name: "Snap coordinates" }).click();
  await expect(page.getByText("Snapped coordinates 650000 / 750020")).toBeVisible();
  const moved = await preview(page);
  expect(moved.afterAreaSquareMetres).toBe(2400);
  await page.getByLabel("Vertex action").selectOption("remove");
  const removed = await preview(page);
  expect(removed.results[0].geometry.coordinates[0][0]).toHaveLength(5);
  await page.getByRole("button", { name: "Undo", exact: true }).click();
  await page.getByRole("button", { name: "Undo", exact: true }).click();
  await expect(page.locator(".editor-area dd").last()).toContainText("2,500");
  await page.getByRole("button", { name: "Redo", exact: true }).click();
  await page.getByRole("button", { name: "Redo", exact: true }).click();
  await expect(page.locator(".editor-area dd").last()).toContainText("2,400");
  await save(page);
});

test("compares both neighbors, requires consent and keeps the clerk's approved read stable", async ({ page, browser }, testInfo) => {
  const clerkContext = await browser.newContext();
  const clerk = await clerkContext.newPage();
  await signIn(clerk, "clerk01", "office");
  await signIn(page);
  await select(page, "MU 20");
  await select(page, "MU 21");
  await tool(page, "shared");
  await page.getByLabel("Sketch line (WKT)").fill("LINESTRING(650060 750000,650065 750020,650060 750040)");
  const rejected = page.waitForResponse(result => result.url().endsWith("/spatial/shared-preview"));
  await page.getByRole("button", { name: "Preview edit" }).click();
  expect((await rejected).status()).toBe(400);
  await page.getByRole("combobox", { name: "Ring path to replace", exact: true }).selectOption("reverse");
  await page.getByRole("combobox", { name: "Second ring path to replace", exact: true }).selectOption("forward");
  const readApproved = (id: string) => clerk.request.get("/api/v1/features/" + id).then(response => response.json());
  const proposed = await preview(page, "shared-preview");
  const areas = proposed.results.map((item: { areaSquareMetres: number }) => item.areaSquareMetres);
  expect(areas).toEqual([2500, 2300]);
  const ids: string[] = proposed.results.map((item: { featureId: string }) => item.featureId);
  const originals = await Promise.all(ids.map(readApproved));
  await expect(page.locator(".editor-pair")).toContainText("MU 20");
  await expect(page.locator(".editor-pair")).toContainText("MU 21");
  await expect(page.getByRole("button", { name: "Save draft" })).toBeDisabled();
  await page.getByRole("checkbox", { name: "I confirm both neighbors belong in this request." }).check();
  await save(page);
  await page.reload();
  await expect(page.getByRole("checkbox", { name: "I confirm both neighbors belong in this request." })).toBeChecked();
  await expect(page.locator(".editor-pair li")).toHaveCount(2);
  const request = await submit(page);
  expect(request.items.map((item: { featureId: string }) => item.featureId).sort()).toEqual(ids.sort());
  expect(await Promise.all(proposed.results.map((item: { featureId: string }) => readApproved(item.featureId)))).toEqual(originals);
  const reviewContext = await browser.newContext();
  const reviewer = await reviewContext.newPage();
  await signIn(reviewer, "reviewer01", "review");
  const review = await reviewer.request.get("/api/v1/review/requests/" + request.requestId);
  expect(review.ok()).toBe(true);
  expect((await review.json()).items).toEqual(request.items);
  await reviewContext.close();
  await page.locator(".editor-comparison").scrollIntoViewIfNeeded();
  await page.screenshot({ path: testInfo.outputPath("shared-boundary.png") });
  await clerkContext.close();
});
