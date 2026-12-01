import { readFileSync } from "node:fs";
import { join } from "node:path";
import { expect, test, type Browser, type Page } from "@playwright/test";

const fixtureDirectory = process.env.HAYYIZ_AUTH_BROWSER_FIXTURES;
const dwgDirectory = process.env.HAYYIZ_STAGE17_DWG_FIXTURES;
const disposable = process.env.HAYYIZ_STAGE17_DISPOSABLE === "1";
test.skip(!fixtureDirectory, "Supply local browser fixture credentials.");
test.setTimeout(200_000);
test.use({ viewport: { width: 1500, height: 1000 } });

type Point = [number, number];

async function signIn(browser: Browser, user: string, role: string) {
  const context = await browser.newContext({ viewport: { width: 1500, height: 1000 } });
  const page = await context.newPage();
  page.setDefaultTimeout(15_000);
  const password = readFileSync(join(fixtureDirectory!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(row => row.startsWith(user + "\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing disposable account.");
  await page.goto("/sign-in");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL("/workspace/" + role, { timeout: 40_000 });
  return page;
}

function drawing(local: boolean) {
  const dxf = (point: Point): Point => local ? [1000 - (point[1] - 750000) * 1000,
    1000 + (point[0] - 650000) * 1000] : point;
  const entities: Array<{layer: string; points: Point[]; closed?: boolean}> = [
    {layer: "UPDATED_EDGE", points: [[650060,750000],[650065,750020],[650060,750040]]},
    {layer: "SNAP_REFERENCE", points: [[650010,749998],[650050,749998]]},
    {layer: "FULL_PERIMETER", closed: true, points: [[650000,750000],[650000,750040],[650062,750040],[650062,750000]]},
  ];
  const records: (number | string)[] = [
    0,"SECTION",2,"HEADER",9,"$ACADVER",1,"AC1015",9,"$INSUNITS",70,local ? 4 : 6,0,"ENDSEC",
    0,"SECTION",2,"ENTITIES",
  ];
  for (const {layer, points, closed} of entities) {
    records.push(0,"LWPOLYLINE",100,"AcDbEntity",8,layer,100,"AcDbPolyline",90,points.length,70,closed ? 1 : 0);
    for (const point of points) {
      const [x,y] = dxf(point);
      records.push(10,x,20,y);
    }
  }
  records.push(0,"ENDSEC",0,"EOF","");
  return { name: local ? "local-survey.dxf" : "red-belt-survey.dxf", mimeType: "application/dxf",
    buffer: Buffer.from(records.join("\n")) };
}

async function action(page: Page, suffix: string, button: string) {
  const control = page.getByRole("button", { name: button, exact: true });
  await expect(control).toBeEnabled({ timeout: 40000 });
  const pending = page.waitForResponse(result => result.url().endsWith(suffix) && result.request().method() === "POST",
    { timeout: 65000 });
  await control.click();
  return pending;
}

async function ok(response: Awaited<ReturnType<typeof action>>) {
  const body = await response.text();
  expect(response.ok(), body.slice(0, 900)).toBe(true);
  return JSON.parse(body);
}

async function read(page: Page, path: string) {
  const result = await page.request.get("/api/v1/" + path);
  expect(result.ok(), (await result.text()).slice(0, 900)).toBe(true);
  return result.json();
}

async function selectParcel(page: Page) {
  await page.getByLabel("Find a feature").fill("MU 20");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await page.locator(".editor-results").getByRole("button", { name: "MU 20", exact: true }).click();
  await expect(page.getByRole("list", { name: "Approved features" })).toContainText("MU 20");
  await expect(page.locator(".editor-map .map-surface")).toHaveAttribute("data-extent", /6500/);
}

async function clickMap(page: Page, x: number, y: number) {
  const element = page.locator(".editor-map .map-surface");
  const extent = (await element.getAttribute("data-extent"))!.split(",").map(Number);
  const map = (await element.boundingBox())!;
  const pixel = { x: map.x + (x - extent[0]) * map.width / (extent[2] - extent[0]),
    y: map.y + (extent[3] - y) * map.height / (extent[3] - extent[1]) };
  expect(pixel.x).toBeGreaterThan(map.x);
  expect(pixel.x).toBeLessThan(map.x + map.width);
  expect(pixel.y).toBeGreaterThan(map.y);
  expect(pixel.y).toBeLessThan(map.y + map.height);
  await page.mouse.click(pixel.x, pixel.y);
}

async function prepare(page: Page, local: boolean) {
  await selectParcel(page);
  await page.locator(".cad-reference summary").click();
  await page.getByLabel("CAD file").setInputFiles(drawing(local));
  const decoded = await ok(await action(page, "/cad/references", "Read drawing"));
  expect(decoded).toMatchObject({format: "ASCII DXF", declaredUnits: local ? "mm" : "m", projected: false});
  expect(decoded.layers.map((layer: { name: string }) => layer.name)).toEqual(["FULL_PERIMETER", "SNAP_REFERENCE", "UPDATED_EDGE"]);
  await expect(page.getByRole("checkbox", { name: "UPDATED_EDGE" })).toBeChecked();
}

async function approve(page: Page, id: string) {
  await page.goto("/workspace/review?request=" + id);
  await expect(page.getByRole("heading", { name: "Change request " + id.slice(0, 8) })).toBeVisible();
  await page.getByRole("button", { name: "Approve request", exact: true }).click();
  await page.getByRole("dialog", { name: "Approve request" }).getByLabel("Decision reason").fill("Verified the CAD boundary and its area.");
  return ok(await action(page, "/approve", "Publish and approve"));
}

async function saveAndSubmit(page: Page) {
  const draft = await ok(await action(page, "/spatial/drafts", "Save draft"));
  const submitted = await ok(await action(page, "/submit", "Submit for review"));
  expect(submitted.requestId).toBe(draft.requestId);
  return submitted;
}

test("aligns and traces an existing boundary, then independently replaces its perimeter through review", async ({ browser }, testInfo) => {
  test.skip(!disposable, "Run approval checks only on the disposable Stage 17 database.");
  const editor = await signIn(browser, "editor01", "editor");
  const clerk = await signIn(browser, "clerk01", "office");
  const reviewer = await signIn(browser, "reviewer01", "review");
  const search = await read(clerk, "features/search?q=MU%2020");
  const parcel = search.items.find((feature: { label: string }) => feature.label === "MU 20").featureId;
  const featurePath = "features/" + parcel;
  const original = await read(clerk, featurePath);
  const documents = await read(clerk, featurePath + "/documents");
  expect(documents.length).toBeGreaterThan(0);
  const doc = documents[0];
  const download = async () => {
    const result = await clerk.request.get("/api/v1/" + featurePath + "/documents/" + doc.documentId +
      "/versions/" + doc.versionNo + "/download");
    expect(result.ok()).toBe(true);
    return result.body();
  };
  const originalBytes = await download();

  await prepare(editor, true);
  await editor.getByRole("button", { name: "Preview drawing coordinates" }).click();
  await expect(editor.locator(".editor-map .map-strip")).toContainText("Drawing units");
  await editor.getByRole("button", { name: "Pick on drawing 1" }).click();
  await expect(editor.getByText("Click the known point on the map.")).toBeVisible();
  await clickMap(editor, 1000, 61000);
  await expect.poll(async () => Number(await editor.getByLabel("Drawing point 1 Y").inputValue())).toBeCloseTo(61000, -3);
  await editor.getByRole("button", { name: "Back to parcel map" }).click();
  for (const [name, value] of [
    ["Drawing point 1 X","1000"],["Drawing point 1 Y","1000"],["Drawing point 2 X","1000"],["Drawing point 2 Y","61000"],
    ["Map point 1 X","650000"],["Map point 1 Y","750000"],["Map point 2 X","650060"],["Map point 2 Y","750000"],
  ]) await editor.getByLabel(name, { exact: true }).fill(value);
  await editor.getByRole("combobox", { name: "Drawing units", exact: true }).selectOption("m");
  await editor.getByRole("button", { name: "Align on map" }).click();
  await expect(editor.locator(".cad-reference").getByRole("alert")).toContainText("The point distances do not match the chosen units");
  await editor.getByRole("combobox", { name: "Drawing units", exact: true }).selectOption("mm");
  await editor.getByRole("button", { name: "Align on map" }).click();
  await expect(editor.getByText("Aligned to EPSG:22992")).toBeVisible();
  await editor.getByRole("checkbox", { name: "FULL_PERIMETER", exact: true }).uncheck();
  await editor.getByRole("checkbox", { name: "Show CAD on map", exact: true }).uncheck();
  await expect(editor.locator(".editor-map .cad-swatch")).toHaveCount(0);
  await editor.getByRole("checkbox", { name: "Show CAD on map", exact: true }).check();
  await editor.getByRole("slider", { name: "CAD opacity" }).focus();
  await editor.keyboard.press("ArrowLeft");
  await expect(editor.getByRole("slider", { name: "CAD opacity" })).toHaveValue("65");
  await editor.getByLabel("Edit tool").selectOption("reshape");
  await editor.getByText("Snapping", { exact: true }).click();
  await editor.getByLabel("Snap tolerance (m)").fill("2");

  async function sketch(y: number) {
    await editor.getByRole("button", { name: "Sketch line", exact: true }).click();
    await clickMap(editor, 650019, y);
    await clickMap(editor, 650041, y);
    await editor.getByRole("button", { name: "Finish sketch" }).click();
    return (await editor.getByLabel("Sketch line (WKT)").inputValue()).replaceAll(/\s+/g, " ");
  }
  const xAndY = /LINESTRING\([^,]+ (749998|750000),[^,]+ (749998|750000)\)/;
  await editor.getByRole("combobox", { name: "Snap to CAD", exact: true }).selectOption("edge");
  expect(xAndY.exec(await sketch(749998.33))?.slice(1)).toEqual(["749998", "749998"]);
  await editor.getByRole("combobox", { name: "Snap to CAD", exact: true }).selectOption("off");
  await editor.getByRole("combobox", { name: "Parcels", exact: true }).selectOption("edge");
  expect(xAndY.exec(await sketch(749999.67))?.slice(1)).toEqual(["750000", "750000"]);
  await editor.getByRole("combobox", { name: "Snap to CAD", exact: true }).selectOption("edge");
  expect(xAndY.exec(await sketch(749998.4))?.slice(1)).toEqual(["749998", "749998"]);
  expect(xAndY.exec(await sketch(749999.6))?.slice(1)).toEqual(["750000", "750000"]);

  await editor.getByRole("button", { name: "Trace CAD edge", exact: true }).click();
  await clickMap(editor, 650060, 750040);
  await expect(editor.getByText("Click the second anchor on the same CAD path.")).toBeVisible();
  await clickMap(editor, 650060, 750000);
  await expect(editor.getByLabel("Sketch line (WKT)")).toHaveValue(/650065 750020/);
  const preview = await ok(await action(editor, "/spatial/preview", "Preview edit"));
  expect(preview).toMatchObject({ beforeAreaSquareMetres: 2400, afterAreaSquareMetres: 2500, addedAreaSquareMetres: 100 });
  expect(preview.messages).toContainEqual(expect.objectContaining({ code: "overlap", areaSquareMetres: 100, featureCount: 1 }));
  await expect(editor.getByText("Overlap with approved neighbors 100 m²")).toBeVisible();
  await editor.screenshot({ path: testInfo.outputPath("cad-reshape-dark.png") });
  await editor.getByRole("button", { name: "Switch to light mode" }).click();
  await expect(editor.locator("html")).toHaveAttribute("data-theme", "light");
  await expect(editor.getByText("Overlap with approved neighbors 100 m²")).toBeVisible();
  await editor.screenshot({ path: testInfo.outputPath("cad-reshape-light.png") });
  const operation = await saveAndSubmit(editor);
  expect(operation.items[0]).toMatchObject({ featureId: parcel, geometryChanged: true, sheetLinksChanged: false });
  expect(await read(clerk, featurePath)).toMatchObject({ version: original.version, geometry: original.geometry });
  await approve(reviewer, operation.requestId);
  const reshaped = await read(clerk, featurePath);
  expect(reshaped.version).toBe(original.version + 1);
  expect(reshaped.geometry).toEqual(preview.results[0].geometry);
  expect(await download()).toEqual(originalBytes);

  const replacementEditor = await signIn(browser, "editor01", "editor");
  await prepare(replacementEditor, false);
  await replacementEditor.getByRole("combobox", { name: "Drawing alignment", exact: true }).selectOption("epsg");
  await replacementEditor.getByLabel("Source EPSG code").fill("22992");
  const projected = await ok(await action(replacementEditor, "/cad/references", "Align on map"));
  expect(projected).toMatchObject({ projected: true });
  await expect(replacementEditor.getByText("Aligned to EPSG:22992")).toBeVisible();
  await replacementEditor.getByRole("checkbox", { name: "UPDATED_EDGE", exact: true }).uncheck();
  await replacementEditor.getByRole("checkbox", { name: "SNAP_REFERENCE", exact: true }).uncheck();
  await replacementEditor.getByLabel("Edit tool").selectOption("replace");
  await replacementEditor.getByRole("button", { name: "Use CAD perimeter", exact: true }).click();
  await clickMap(replacementEditor, 650062, 750020);
  await expect(replacementEditor.getByLabel("Geometry (WKT)")).toHaveValue(/^POLYGON/);
  const replacement = await ok(await action(replacementEditor, "/spatial/preview", "Preview edit"));
  expect(replacement).toMatchObject({ beforeAreaSquareMetres: 2500, afterAreaSquareMetres: 2480 });
  const next = await saveAndSubmit(replacementEditor);
  expect(next.items[0]).toMatchObject({ featureId: parcel, sheetLinksChanged: false });
  expect(await read(clerk, featurePath)).toMatchObject({ version: reshaped.version, geometry: reshaped.geometry });
  await approve(reviewer, next.requestId);
  const accepted = await read(clerk, featurePath);
  expect(accepted.version).toBe(reshaped.version + 1);
  expect(accepted.geometry).toEqual(replacement.results[0].geometry);
  expect(await read(clerk, featurePath + "/documents")).toEqual(documents);
  expect(await download()).toEqual(originalBytes);
  const searchbox = clerk.getByRole("searchbox", { name: "Search parcels" });
  await searchbox.fill("MU 20");
  await searchbox.press("Enter");
  const officeCard = clerk.waitForResponse(response => response.url().endsWith("/api/v1/" + featurePath));
  await clerk.locator(".office-results").getByRole("button", { name: /^MU 20/ }).click();
  expect(await (await officeCard).json()).toMatchObject({ version: accepted.version, geometry: accepted.geometry });
  await expect(clerk.getByRole("heading", { name: "MU 20", exact: true })).toBeVisible();
  await Promise.all([editor, replacementEditor, reviewer, clerk].map(page => page.context().close()));
});

test("reads an actual R2000 DWG, explains unsupported versions and enforces editor grants", async ({ browser }) => {
  test.skip(!dwgDirectory, "Supply the Stage 17 DWG fixtures from the pinned GDAL source.");
  const editor = await signIn(browser, "editor01", "editor");
  await editor.locator(".cad-reference summary").click();
  await editor.getByLabel("CAD file").setInputFiles(join(dwgDirectory!, "line_r2000.dwg"));
  const loaded = await ok(await action(editor, "/cad/references", "Read drawing"));
  expect(loaded).toMatchObject({ format: "DWG R2000", declaredUnits: null, layers: [{ name: "0", paths: [[[50,50],[100,100]]] }] });
  await expect(editor.getByRole("checkbox", { name: "0", exact: true })).toBeChecked();
  await expect(editor.getByRole("combobox", { name: "Drawing units", exact: true })).toHaveValue("");
  await editor.getByLabel("CAD file").setInputFiles(join(dwgDirectory!, "AC1018_signature.dwg"));
  expect((await action(editor, "/cad/references", "Read drawing")).status()).toBe(422);
  await expect(editor.locator(".cad-reference").getByRole("alert")).toContainText("DWG version AC1018 is unsupported");
  const scopeId = await editor.getByRole("combobox", { name: "Scope", exact: true }).inputValue();
  const clerk = await signIn(browser, "clerk01", "office");
  const token = (await read(clerk, "auth/csrf")).token;
  const denied = await clerk.request.post("/api/v1/cad/references", {
    headers: { "X-CSRF-Token": token }, multipart: { layerId: "cp_parcel", scopeId, file: drawing(false) },
  });
  expect(denied.status()).toBe(403);
  await Promise.all([editor.context().close(), clerk.context().close()]);
});
