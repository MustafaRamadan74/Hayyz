
import { spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { expect, test, type Browser, type Page } from "@playwright/test";

const directory = process.env.HAYYIZ_AUTH_BROWSER_FIXTURES;
const container = process.env.HAYYIZ_STAGE16_CONTAINER;
const disposable = Boolean(container && /^hayyiz-stage16-[0-9]+$/.test(container));
test.skip(!directory, "Supply local browser fixture credentials.");
test.setTimeout(200_000);
test.use({ viewport: { width: 1440, height: 920 } });

async function signIn(browser: Browser, username: string, role: string) {
  const password = readFileSync(join(directory!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(line => line.startsWith(username + "\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing disposable fixture account.");
  const context = await browser.newContext({ viewport: { width: 1440, height: 920 } });
  const page = await context.newPage();
  page.setDefaultTimeout(22_000);
  await page.goto("/sign-in");
  await page.getByLabel("Username").fill(username);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL("/workspace/" + role, { timeout: 45_000 });
  return page;
}

async function result(page: Page, suffix: string, button: string, method = "POST") {
  const action = page.getByRole("button", { name: button, exact: true });
  await expect(action).toBeEnabled({ timeout: 40000 });
  const pending = page.waitForResponse(response => response.url().endsWith(suffix) && response.request().method() === method,
    { timeout: 65000 });
  await action.click();
  const response = await pending;
  const json = await response.text();
  expect(response.ok(), json.slice(0, 900)).toBe(true);
  return JSON.parse(json);
}

async function openImports(page: Page) {
  await page.getByRole("link", { name: "Shapefile imports", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Shapefile imports" })).toBeVisible();
}

async function upload(page: Page, source: string) {
  await page.getByLabel("Shapefile ZIP").setInputFiles(join(directory!, source));
  return result(page, "/decode", "Upload ZIP");
}

async function submit(page: Page) {
  await page.getByRole("checkbox", { name: "I reviewed the accepted rows and exclusions." }).check();
  return result(page, "/submit", "Submit accepted rows for review");
}

async function read(page: Page, route: string) {
  const response = await page.request.get("/api/v1/" + route);
  expect(response.ok(), await response.text()).toBe(true);
  return response.json();
}

async function review(page: Page, id: string) {
  await page.goto("/workspace/review?request=" + id);
  await expect(page.getByRole("heading", { name: "Change request " + id.slice(0, 8) })).toBeVisible();
}

async function decide(page: Page, action: "approve" | "reject", reason: string) {
  const title = action === "approve" ? "Approve request" : "Reject request";
  await page.getByRole("button", { name: title, exact: true }).click();
  await page.getByRole("dialog", { name: title }).getByLabel("Decision reason").fill(reason);
  return result(page, "/" + action, action === "approve" ? "Publish and approve" : "Confirm rejection");
}

test("stages an Arabic polygon ZIP, reports exact totals and resumes after restarting the API", async ({ browser }, testInfo) => {
  test.skip(!disposable, "Use the Stage 16 disposable verifier.");
  const editor = await signIn(browser, "editor01", "editor");
  await openImports(editor);
  const staged = await upload(editor, "arabic-parcels.zip");
  expect(staged).toMatchObject({ status: "preview_ready", sourceCrs: "4326", encoding: "CP1256", total: 3 });
  await editor.getByRole("combobox", { name: "Target field BUSINESS" }).selectOption("parcel_number");
  await editor.getByRole("combobox", { name: "Target field PROJ_NAME" }).selectOption("project_name");
  await editor.getByRole("combobox", { name: "Field used to identify duplicates" }).selectOption("parcel_number");
  const mapped = await result(editor, "/mapping", "Save mapping and validate", "PUT");
  expect(mapped).toMatchObject({ accepted: 1, rejected: 1, duplicate: 1, configured: true });
  const rows = await read(editor, "imports/" + staged.jobId + "/rows");
  expect(rows.map((row: { status: string }) => row.status)).toEqual(["ready", "duplicate", "rejected"]);
  expect(rows[0].source.PROJ_NAME).toBe("مشروع الاستيراد");
  expect(rows[0].mapped.project_name).toBe("مشروع الاستيراد");
  expect(rows[0].geometry.type).toBe("MultiPolygon");
  await expect(editor.getByRole("region", { name: "Staged geometry map" }).locator("canvas").first()).toBeVisible();
  await editor.screenshot({ path: testInfo.outputPath("shapefile-preview.png") });

  const restarted = spawnSync("docker", ["restart", container!], { encoding: "utf8", timeout: 35_000, windowsHide: true });
  expect(restarted.status, restarted.stderr).toBe(0);
  await expect.poll(async () => (await editor.request.get("/api/v1/health")).ok(), { timeout: 25_000 }).toBe(true);
  await editor.reload();
  await expect(editor.getByRole("combobox", { name: "Target field BUSINESS" })).toHaveValue("parcel_number");
  const persisted = await read(editor, "imports/" + staged.jobId);
  expect(persisted).toMatchObject({ configured: true, revision: mapped.revision, accepted: 1, rejected: 1, duplicate: 1 });
  const request = await submit(editor);
  expect((await read(editor, "features/search?q=S16-APPEND")).total).toBe(0);

  const reviewer = await signIn(browser, "reviewer01", "review");
  await review(reviewer, request.reviewId);
  await expect(reviewer.getByRole("region", { name: "Layer import" })).toContainText("1/3 Accepted");
  await decide(reviewer, "approve", "Verified the Arabic attributes and exclusions.");
  const clerk = await signIn(browser, "clerk01", "office");
  expect((await clerk.request.get("/api/v1/imports/" + staged.jobId)).status()).toBe(404);
  const approved = await read(clerk, "features/search?q=S16-APPEND");
  expect(approved.total).toBe(1);
  const item = await read(clerk, "features/" + approved.items[0].featureId);
  expect(item).toMatchObject({ layerId: "cp_parcel", srid: 22992, project: "مشروع الاستيراد" });
  await Promise.all([editor.context().close(), reviewer.context().close(), clerk.context().close()]);
});

test("asks for missing metadata, keeps a rejected job and publishes the corrected point layer once", async ({ browser }) => {
  test.skip(!disposable, "Use the Stage 16 disposable verifier.");
  const editor = await signIn(browser, "editor01", "editor");
  await openImports(editor);
  await editor.getByRole("combobox", { name: "Destination" }).selectOption("new");
  await editor.getByLabel("Layer title").fill("Survey points 16");
  await editor.getByLabel("Layer identifier").fill("survey_points_16");
  await editor.getByLabel("Boundary color").fill("#7859ad");
  await editor.getByRole("checkbox", { name: "Allow viewers of the reference layer in this scope" }).check();
  const missing = await upload(editor, "points-no-metadata.zip");
  expect(missing).toMatchObject({ status: "queued", sourceCrs: null, encoding: null, total: 2 });
  await expect(editor.getByLabel("Source EPSG code")).toHaveValue("");
  await editor.getByLabel("Source EPSG code").fill("4326");
  await editor.getByRole("combobox", { name: "DBF encoding" }).selectOption("UTF-8");
  const decoded = await result(editor, "/decode", "Decode and preview");
  expect(decoded).toMatchObject({ status: "preview_ready", sourceCrs: "4326", encoding: "UTF-8", geometryType: "Point" });

  async function mapFields() {
    await editor.getByRole("combobox", { name: "Field used to identify duplicates" }).selectOption("site_id");
    await editor.getByRole("combobox", { name: "Map and search label" }).selectOption("site_name");
    const mapped = await result(editor, "/mapping", "Save mapping and validate", "PUT");
    expect(mapped).toMatchObject({ accepted: 2, rejected: 0, duplicate: 0, configured: true });
    return submit(editor);
  }

  const first = await mapFields();
  const scopedReviewer = await signIn(browser, "reviewer01", "review");
  await review(scopedReviewer, first.reviewId);
  await expect(scopedReviewer.getByRole("button", { name: "Approve request" })).toBeDisabled();
  await expect(scopedReviewer.getByText("Publishing a new feature layer requires PublishLayer in the selected reference scope.")).toBeVisible();
  const scopedCsrf = (await read(scopedReviewer, "auth/csrf")).token;
  expect((await scopedReviewer.request.post("/api/v1/review/requests/" + first.reviewId + "/approve", {
    headers: { "X-CSRF-Token": scopedCsrf }, data: { reason: "Check the configured publication grant." },
  })).status()).toBe(403);
  await decide(scopedReviewer, "reject", "Confirm the display labels before publishing.");
  await editor.reload();
  await expect(editor.getByRole("button", { name: "Start a correction" })).toBeVisible();
  const corrected = await result(editor, "/decode", "Start a correction");
  expect(corrected.jobId).not.toBe(first.jobId);
  expect(await read(editor, "imports/" + first.jobId)).toMatchObject({ status: "rejected" });
  const second = await mapFields();
  const publisher = await signIn(browser, "reviewer02", "review");
  await review(publisher, second.reviewId);
  const approval = await decide(publisher, "approve", "Publish the verified survey points.");
  expect(approval.supersedesRequestId).toBe(first.reviewId);
  expect(approval.importDecision).toMatchObject({ layerId: "imp_survey_points_16", accepted: 2, createsLayer: true });

  const csrf = (await read(publisher, "auth/csrf")).token;
  const repeated = await publisher.request.post("/api/v1/review/requests/" + second.reviewId + "/approve", {
    headers: { "X-CSRF-Token": csrf }, data: { reason: "Safe retry" },
  });
  expect(repeated.status()).toBe(200);
  expect((await repeated.json()).decisionReason).toBe("Publish the verified survey points.");
  const clerk = await signIn(browser, "clerk01", "office");
  const layers = await read(clerk, "layers");
  expect(layers.find((layer: { layerId: string }) => layer.layerId === "imp_survey_points_16")).toMatchObject({
    geometryType: "Point", srid: 22992, style: { stroke: "#7859ad" },
  });
  const search = await read(clerk, "features/search?q=" + encodeURIComponent("محطة المساحة"));
  expect(search.total).toBe(1);
  const card = await read(clerk, "features/" + search.items[0].featureId);
  expect(card.geometry.type).toBe("Point");
  expect(card.geometry.coordinates[0]).toBeGreaterThan(1000);
  await clerk.getByText("Layers", { exact: true }).click();
  await clerk.getByRole("checkbox", { name: "Survey points 16" }).check();
  const searchbox = clerk.getByRole("searchbox", { name: "Search parcels" });
  await searchbox.fill("محطة المساحة");
  await searchbox.press("Enter");
  await clerk.locator(".office-results").getByRole("button", { name: /محطة المساحة/ }).click();
  await expect(clerk.getByRole("heading", { name: "محطة المساحة", exact: true })).toBeVisible();
  const other = await signIn(browser, "clerk02", "office");
  expect((await read(other, "layers")).some((layer: { layerId: string }) => layer.layerId === "imp_survey_points_16")).toBe(false);
  expect((await other.request.get("/api/v1/features/" + card.featureId)).status()).toBe(404);
  const admin = await signIn(browser, "sysadmin01", "admin");
  await expect(admin.getByRole("button", { name: "clerk01", exact: true })).toBeVisible();
  await admin.getByRole("button", { name: "clerk01", exact: true }).click();
  await expect(admin.getByRole("combobox", { name: "Layer", exact: true }).locator('option[value="imp_survey_points_16"]')).toHaveCount(1);
  await Promise.all([editor, scopedReviewer, publisher, clerk, other, admin].map(page => page.context().close()));
});

test("retains a readable failed status for an incomplete archive", async ({ browser }) => {
  test.skip(!disposable, "Use the Stage 16 disposable verifier.");
  const editor = await signIn(browser, "editor01", "editor");
  await openImports(editor);
  const stage = await upload(editor, "incomplete.zip");
  expect(stage.status).toBe("failed");
  await expect(editor.getByRole("alert").filter({ hasText: "matching .shp, .shx and .dbf" })).toBeVisible();
  await expect(editor.getByRole("button", { name: "Submit accepted rows for review" })).toHaveCount(0);
  await editor.context().close();
});

test("shows the import workspace to the editor and reviewer for read-only inspection", async ({ browser }) => {
  const editor = await signIn(browser, "editor01", "editor");
  await openImports(editor);
  await expect(editor.getByLabel("Shapefile ZIP")).toBeVisible();
  await expect(editor.getByRole("region", { name: "Staged geometry map" })).toBeVisible();
  const reviewer = await signIn(browser, "reviewer01", "review");
  await openImports(reviewer);
  await expect(reviewer.getByLabel("Shapefile ZIP")).toHaveCount(0);
  const clerk = await signIn(browser, "clerk01", "office");
  await clerk.goto("/workspace/imports");
  await expect(clerk).toHaveURL("/workspace/office");
  await Promise.all([editor, reviewer, clerk].map(page => page.context().close()));
});
