import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import MVT from "ol/format/MVT.js";
import { expect, test, type Browser, type Page } from "@playwright/test";

const folder = process.env.HAYYIZ_AUTH_BROWSER_FIXTURES;
const disposable = process.env.HAYYIZ_STAGE19_DISPOSABLE === "1";
test.skip(!folder, "Supply local browser fixture credentials.");
test.setTimeout(160_000);
const z = 10, width = 4194304 / 2 ** z, x = Math.floor((650030 + 2097152) / width), y = Math.floor((2097152 - 750020) / width);
const tilePath = "layers/cp_parcel/tiles/" + z + "/" + x + "/" + y + ".pbf";

async function login(browser: Browser, user: string, role: string) {
  const page = await browser.newPage();
  page.setDefaultTimeout(15000);
  const password = readFileSync(join(folder!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(line => line.startsWith(user + "\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing fixture account.");
  await page.goto("/sign-in", { waitUntil: "domcontentloaded", timeout: 40000 });
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL("/workspace/" + role, { timeout: 25000 });
  return page;
}

async function get(page: Page, route: string) {
  const result = await page.request.get("/api/v1/" + route);
  expect(result.ok(), route).toBe(true);
  return result.json();
}

async function post(page: Page, route: string, data: object) {
  const { token } = await get(page, "auth/csrf");
  const result = await page.request.post("/api/v1/" + route, { data, headers: { "X-CSRF-Token": token } });
  expect(result.ok(), await result.text()).toBe(true);
  return result.json();
}

async function readTile(page: Page, scope?: string) {
  const request = await page.request.get("/api/v1/" + tilePath + (scope ? "?scope=" + scope : ""));
  expect(request.status()).toBe(200);
  expect(request.headers()["content-type"]).toContain("application/vnd.mapbox-vector-tile");
  expect(request.headers()["cache-control"]).toContain("no-store");
  const bytes = await request.body();
  const features = new MVT({ idProperty: "feature_id" }).readFeatures(Uint8Array.from(bytes).buffer);
  for (const feature of features) {
    expect(Object.keys(feature.getProperties()).filter(key => feature.get(key) !== undefined)).toEqual(["layer"]);
    expect(feature.getId()).toMatch(/^[0-9a-f-]{36}$/);
  }
  return { bytes, ids: features.map(item => item.getId()), timing: request.headers()["server-timing"] };
}

test("partitions tile bytes by scope and invalidates them after approval", async ({ browser }) => {
  test.skip(!disposable, "Publish only on disposable fixtures.");
  const a = await login(browser, "clerk01", "office");
  const b = await login(browser, "clerk02", "office");
  const editor = await login(browser, "editor01", "editor");
  const reviewer = await login(browser, "reviewer01", "review");
  const layerId = "cp_parcel";
  const scope = (await get(a, "me")).grants.find((grant: { scopeCode: string; layerId: string }) =>
    grant.scopeCode === "A" && grant.layerId === layerId).scopeId as string;
  const scopeB = (await get(b, "me")).grants.find((grant: { scopeCode: string; layerId: string }) =>
    grant.scopeCode === "B" && grant.layerId === layerId).scopeId as string;
  const left = await readTile(a, scope);
  const right = await readTile(b, scopeB);
  expect(left.ids.length).toBeGreaterThan(0);
  expect(right.ids.length).toBeGreaterThan(0);
  expect(left.ids.filter(id => right.ids.includes(id))).toEqual([]);
  expect((await b.request.get("/api/v1/" + tilePath + "?scope=" + scope)).status()).toBe(404);
  expect((await readTile(a, scope)).timing).toContain("hit");
  const rev = (await get(a, "map-revision")).revision;
  const found = (await get(a, "features/search?q=MU%2020")).items.find((item: { label: string }) => item.label === "MU 20");
  expect(left.ids).toContain(found.featureId);
  const search = a.getByRole("searchbox", { name: "Search parcels" });
  await search.fill("MU 20");
  await search.press("Enter");
  await a.locator(".office-results").getByRole("button", { name: /^MU 20/ }).click();
  await expect(a.getByRole("heading", { name: "MU 20", exact: true })).toBeVisible();
  const feature = await get(editor, "features/" + found.featureId);
  const draft = await post(editor, "spatial/drafts", { operation: "move", layerId, scopeId: scope, srid: 22992,
    sources: [{ featureId: found.featureId, baseVersion: feature.version }], deltaX: 3.125, deltaY: 0 });
  await post(editor, "review/requests/" + draft.requestId + "/submit", { revision: draft.revision });
  expect((await readTile(a, scope)).bytes).toEqual(left.bytes);
  const updatedCard = a.waitForResponse(response => response.url().endsWith("/features/" + found.featureId)
    && response.ok(), { timeout: 12000 });
  await post(reviewer, "review/requests/" + draft.requestId + "/approve", { reason: "Stage 19 cache validation." });
  expect((await (await updatedCard).json()).version).toBe(feature.version + 1);
  expect((await get(a, "map-revision")).revision).not.toBe(rev);
  const published = await readTile(a, scope);
  expect(published.timing).toContain("miss");
  expect(published.bytes).not.toEqual(left.bytes);
  expect((await readTile(b, scopeB)).bytes).toEqual(right.bytes);
  const precise = await get(editor, "features/" + found.featureId);
  expect(precise.version).toBe(feature.version + 1);
  expect(precise.ewkbHex).not.toBe(feature.ewkbHex);
  const map = await get(editor, "layers/cp_parcel/features?limit=500&bbox=649990,749990,650070,750050");
  expect(map.items.find((item: { featureId: string }) => item.featureId === found.featureId).geometry).toEqual(precise.geometry);
  await Promise.all([a,b,editor,reviewer].map(page => page.context().close()));
});

test("requests MVT from Office and keeps editor requests on detailed BBOX", async ({ browser }) => {
  const office = await login(browser, "clerk01", "office");
  const map = office.locator(".office-map .map-surface");
  await expect(map).toHaveAttribute("data-extent", /,/);
  const requests = office.waitForResponse(response => /\/tiles\/\d+\/\d+\/\d+\.pbf/.test(response.url()) && response.ok());
  const out = office.getByRole("button", { name: "Zoom out", exact: true });
  await out.focus();
  await out.press("Enter");
  for (let i = 0; i < 10 && (await map.getAttribute("data-map-source")) !== "mvt"; i++) {
    await out.press("Enter");
  }
  await expect(map).toHaveAttribute("data-map-source", "mvt");
  expect((await requests).headers()["content-type"]).toContain("application/vnd.mapbox-vector-tile");
  const language = office.getByRole("button", { name: "Switch to Arabic" });
  await language.focus();
  await language.press("Enter");
  await expect(office.locator("html")).toHaveAttribute("dir", "rtl");
  await expect(map).toHaveAttribute("dir", "ltr");
  const editor = await browser.newPage();
  const detailed = editor.waitForResponse(response => /\/layers\/cp_parcel\/features\?/.test(response.url()) && response.ok());
  const password = readFileSync(join(folder!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(line => line.startsWith("editor01\t"))!.split("\t")[1];
  await editor.goto("/sign-in", { waitUntil: "domcontentloaded", timeout: 40000 });
  await editor.getByLabel("Username").fill("editor01");
  await editor.getByLabel("Password").fill(password);
  await editor.getByRole("button", { name: "Sign in", exact: true }).click();
  const response = await detailed;
  expect((await response.json()).srid).toBe(22992);
  await expect(editor.locator(".editor-map .map-surface")).toHaveAttribute("data-extent", /,/);
  await Promise.all([office, editor].map(page => page.context().close()));
});

test("measures deferred map bundles on the built site", async ({ browser }) => {
  const output = process.env.HAYYIZ_STAGE19_BUNDLE_REPORT;
  test.skip(!output, "Run with an output path against the built local site.");
  const page = await browser.newPage({ viewport: { width: 1440, height: 920 } });
  const password = readFileSync(join(folder!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(line => line.startsWith("clerk01\t"))!.split("\t")[1];
  const assets = () => page.evaluate(() => performance.getEntriesByType("resource")
    .filter((entry): entry is PerformanceResourceTiming => entry instanceof PerformanceResourceTiming
      && /\/_next\/static\/.*\.js(?:\?|$)/.test(entry.name))
    .map(entry => ({ path: new URL(entry.name).pathname, transferBytes: entry.transferSize,
      decodedBytes: entry.decodedBodySize })));
  await page.goto("/sign-in", { waitUntil: "domcontentloaded", timeout: 40000 });
  await page.getByLabel("Username").fill("clerk01");
  await page.getByLabel("Password").fill(password);
  const signIn = await assets();
  await page.evaluate(() => performance.clearResourceTimings());
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  const map = page.locator(".office-map .map-surface");
  await expect(map).toHaveAttribute("data-extent", /,/);
  await expect(map).toHaveAttribute("data-map-source", "bbox");
  const detailed = await assets();
  await page.evaluate(() => performance.clearResourceTimings());
  const bytes = page.waitForResponse(response => /\/tiles\/\d+\/\d+\/\d+\.pbf/.test(response.url()) && response.ok());
  for (let step = 0; step < 10 && (await map.getAttribute("data-map-source")) !== "mvt"; step++) {
    await page.getByRole("button", { name: "Zoom out", exact: true }).click();
  }
  await expect(map).toHaveAttribute("data-map-source", "mvt");
  await bytes;
  const overview = await assets();
  expect(overview.length).toBeGreaterThan(0);
  writeFileSync(output!, JSON.stringify({ signIn, detailed, overview }, null, 2) + "\n", "utf8");
  await page.context().close();
});
