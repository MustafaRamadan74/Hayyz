
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { expect, test, type Browser, type Page } from "@playwright/test";

const credentials = process.env.ACUD_AUTH_BROWSER_FIXTURES;
test.skip(!credentials, "Use the Stage 15 verifier and its disposable fixtures.");
test.setTimeout(180_000);
test.use({ viewport: { width: 1440, height: 900 } });

async function login(page: Page, user: string, role: string, password?: string) {
  const pw = password ?? readFileSync(join(credentials!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(row => row.startsWith(user + "\t"))?.split("\t")[1];
  if (!pw) throw new Error("Missing disposable account.");
  await page.goto("/sign-in");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password").fill(pw);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL("/workspace/" + role, { timeout: 45_000 });
}

async function actor(browser: Browser, user: string, role: string, password?: string) {
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await context.newPage();
  page.setDefaultTimeout(20_000);
  await login(page, user, role, password);
  return { page, context };
}

async function parcel(page: Page, label: string) {
  const response = await page.request.get("/api/v1/features/search?q=" + encodeURIComponent(label));
  expect(response.ok()).toBe(true);
  const result = (await response.json()).items[0];
  expect(result.label).toBe(label);
  return result.featureId as string;
}

async function project(page: Page, id: string) {
  const response = await page.request.get("/api/v1/features/" + id);
  expect(response.ok()).toBe(true);
  return (await response.json()).attributes.project_name;
}

async function attach(page: Page, label: string, title: string) {
  const search = page.getByRole("searchbox", { name: "Search parcels" });
  await search.fill(label);
  await search.press("Enter");
  await page.locator(".office-results").getByRole("button", { name: new RegExp("^" + label) }).click();
  await page.getByRole("tab", { name: "Documents" }).click();
  await page.getByRole("button", { name: "Upload document", exact: true }).click();
  const upload = page.getByRole("dialog", { name: "Upload document" });
  await upload.getByLabel("Document title").fill(title);
  await upload.getByLabel("Reason for update").fill("Add evidence for the review");
  await upload.getByLabel("File", { exact: true }).setInputFiles(join(__dirname, "..", "..", "src", "ACUD.Seed", "Samples", "revision.pdf"));
  await upload.getByRole("button", { name: "Upload", exact: true }).click();
  await expect(page.getByRole("heading", { name: title, exact: true })).toBeVisible();
}

async function selectEditor(page: Page, label: string) {
  await page.getByRole("searchbox", { name: "Find a feature" }).fill(label);
  await page.locator(".editor-search").getByRole("button", { name: "Search", exact: true }).click();
  await page.locator(".editor-results").getByRole("button", { name: label, exact: true }).click();
  await expect(page.getByRole("list", { name: "Approved features" })).toContainText(label);
}

async function preview(page: Page) {
  const wait = page.waitForResponse(res => res.url().endsWith("/spatial/preview"));
  await page.getByRole("button", { name: "Preview edit" }).click();
  const response = await wait;
  expect(response.ok(), await response.text()).toBe(true);
  return response.json();
}

async function save(page: Page) {
  const wait = page.waitForResponse(res => res.url().endsWith("/spatial/drafts") && res.request().method() === "POST");
  await page.getByRole("button", { name: "Save draft" }).click();
  const response = await wait;
  expect(response.ok(), await response.text()).toBe(true);
  await expect(page.getByText("Draft saved", { exact: true })).toBeVisible();
  return response.json();
}

async function send(page: Page) {
  const wait = page.waitForResponse(res => res.url().endsWith("/submit") && res.request().method() === "POST");
  await page.getByRole("button", { name: "Submit for review" }).click();
  const response = await wait;
  expect(response.ok(), await response.text()).toBe(true);
  await expect(page.getByText("Sent for review", { exact: true })).toBeVisible();
  return response.json();
}

async function propose(page: Page, label: string, value: string) {
  await selectEditor(page, label);
  await page.getByRole("textbox", { name: /Project name/ }).fill(value);
  await preview(page);
  await save(page);
  return send(page);
}

async function inspect(page: Page, id: string, viaQueue = true) {
  if (viaQueue) {
    await page.locator(".review-queue-panel").getByRole("button", { name: "Refresh", exact: true }).click();
    await page.locator(".review-queue button").filter({ hasText: id.slice(0, 8) }).click();
  }
  else await page.goto("/workspace/review?request=" + id);
  await expect(page.getByRole("heading", { name: "Change request " + id.slice(0, 8) })).toBeVisible();
}

async function decision(page: Page, action: "approve" | "reject", reason: string, expected = 200) {
  const title = action === "approve" ? "Approve request" : "Reject request";
  await page.getByRole("button", { name: title, exact: true }).click();
  const modal = page.getByRole("dialog", { name: title });
  await expect(modal.getByRole("button", { name: "Close" })).toBeFocused();
  await modal.getByLabel("Decision reason").fill(reason);
  const wait = page.waitForResponse(res => res.url().endsWith("/" + action) && res.request().method() === "POST");
  await modal.getByRole("button", { name: action === "approve" ? "Publish and approve" : "Confirm rejection" }).click();
  const response = await wait;
  expect(response.status(), await response.text()).toBe(expected);
  if (expected === 200) await expect(page.getByText("Decision recorded.", { exact: true })).toBeVisible();
  return response.json();
}

test("clerk attaches a document, editor corrects a rejected request, and reviewer publishes it", async ({ browser }) => {
  const clerk = await actor(browser, "clerk01", "office");
  const editor = await actor(browser, "editor01", "editor");
  const reviewer = await actor(browser, "reviewer01", "review");
  const id = await parcel(clerk.page, "MU 20");
  const approved = await project(clerk.page, id);
  await attach(clerk.page, "MU 20", "Stage 15 field note");

  const first = await propose(editor.page, "MU 20", "Stage 15 initial description");
  expect(await project(clerk.page, id)).toBe(approved);
  await inspect(reviewer.page, first.requestId);
  await expect(reviewer.page.getByRole("region", { name: "Before and after" })).toContainText("Stage 15 initial description");
  await expect(reviewer.page.getByRole("region", { name: "Source documents" })).toContainText("Stage 15 field note");
  await decision(reviewer.page, "reject", "Use the confirmed Arabic project name.");
  expect(await project(clerk.page, id)).toBe(approved);

  await editor.page.reload();
  await expect(editor.page.getByRole("region", { name: "Request history" })).toContainText("Use the confirmed Arabic project name.");
  await editor.page.getByRole("button", { name: "Correct rejected request" }).click();
  const replacement = "District A مراجعة MU 20";
  await editor.page.getByRole("textbox", { name: /Project name/ }).fill(replacement);
  await preview(editor.page);
  await save(editor.page);
  const corrected = await send(editor.page);
  expect(corrected.supersedesRequestId).toBe(first.requestId);

  await inspect(reviewer.page, corrected.requestId, false);
  await expect(reviewer.page.getByText(replacement, { exact: true })).toHaveAttribute("dir", "rtl");
  const accepted = await decision(reviewer.page, "approve", "Confirmed against the field note.");
  expect(accepted.decisionReason).toBe("Confirmed against the field note.");
  expect(await project(clerk.page, id)).toBe(replacement);
  await editor.page.reload();
  await expect(editor.page.getByRole("region", { name: "Request history" })).toContainText("Confirmed against the field note.");
  await editor.page.getByRole("button", { name: /Previous request/ }).click();
  await expect(editor.page.getByRole("region", { name: "Request history" })).toContainText("Use the confirmed Arabic project name.");
  await Promise.all([clerk.context.close(), reviewer.context.close(), editor.context.close()]);
});

test("a chosen sheet match becomes an approved link to only the selected feature", async ({ browser }) => {
  const clerk = await actor(browser, "clerk01", "office");
  const editor = await actor(browser, "editor01", "editor");
  const reviewer = await actor(browser, "reviewer01", "review");
  const a = await parcel(clerk.page, "MU 20");
  const b = await parcel(clerk.page, "MU 21");
  const sheets = async (id: string) => await (await clerk.page.request.get("/api/v1/features/" + id + "/sheets")).json();
  const beforeA = await sheets(a), beforeB = await sheets(b);
  await editor.page.getByText("Link a sheet row", { exact: true }).click();
  await editor.page.getByLabel("Sheet file").setInputFiles({ name: "stage15-links.csv", mimeType: "text/csv",
    buffer: Buffer.from("ParcelKey,Note\nDEMO-A,ربط الصف المختار\n", "utf8") });
  await editor.page.getByLabel("Match column in the sheet").fill("ParcelKey");
  await editor.page.getByRole("combobox", { name: "Match field on features" }).selectOption("ID_sheets");
  const staging = editor.page.waitForResponse(res => res.url().endsWith("/sheets/staging") && res.request().method() === "POST");
  await editor.page.getByRole("button", { name: "Stage sheet", exact: true }).click();
  const staged = await staging;
  expect(staged.status(), await staged.text()).toBe(201);
  const options = editor.page.locator(".sheet-candidates");
  await expect(options.getByRole("radio")).toHaveCount(2);
  await expect(editor.page.getByRole("button", { name: "Create link draft" })).toBeDisabled();
  await options.getByRole("radio", { name: /MU 21/ }).check();
  const created = editor.page.waitForResponse(res => res.url().endsWith("/proposals"));
  await editor.page.getByRole("button", { name: "Create link draft" }).click();
  const draft = await created;
  expect(draft.status(), await draft.text()).toBe(201);
  const request = await send(editor.page);
  expect(request.items[0].featureId).toBe(b);
  expect(await sheets(b)).toEqual(beforeB);

  await inspect(reviewer.page, request.requestId);
  await expect(reviewer.page.getByRole("region", { name: "Before and after" })).toContainText("stage15-links.csv");
  await decision(reviewer.page, "approve", "Matched the row to MU 21.");
  expect(await sheets(a)).toEqual(beforeA);
  expect(await sheets(b)).toHaveLength(beforeB.length + 1);
  expect((await sheets(b)).some((row: { values: { Note?: string } }) => row.values.Note === "ربط الصف المختار")).toBe(true);
  await Promise.all([clerk.context.close(), reviewer.context.close(), editor.context.close()]);
});

test("stale review exposes current approved data and gives the editor a fresh starting version", async ({ browser }) => {
  const editor = await actor(browser, "editor01", "editor");
  const reviewer = await actor(browser, "reviewer01", "review");
  const id = await parcel(editor.page, "MU 23");
  const first = await propose(editor.page, "MU 23", "Competing draft A");
  await editor.page.getByRole("button", { name: "New proposal" }).click();
  const second = await propose(editor.page, "MU 23", "Competing draft B");
  await inspect(reviewer.page, first.requestId);
  const competing = await reviewer.context.newPage();
  await inspect(competing, second.requestId, false);
  await decision(competing, "approve", "Approve incoming revision.");
  await decision(reviewer.page, "approve", "Attempt review on the prior version.", 409);
  await expect(reviewer.page.getByText("The approved version changed. Compare the current values before deciding.")).toBeVisible();
  const table = reviewer.page.getByRole("region", { name: "Before and after" });
  await expect(table).toContainText("Competing draft B");
  await expect(table).toContainText("Competing draft A");
  await expect(reviewer.page.getByRole("button", { name: "Approve request", exact: true })).toBeDisabled();
  expect(await project(editor.page, id)).toBe("Competing draft B");
  await decision(reviewer.page, "reject", "Recheck against the current approved version.");

  await editor.page.goto("/workspace/editor?draft=" + first.requestId);
  await editor.page.getByRole("button", { name: "Correct rejected request" }).click();
  await expect(editor.page.getByRole("textbox", { name: /Project name/ })).toHaveValue("Competing draft B");
  await editor.page.getByRole("textbox", { name: /Project name/ }).fill("Competing draft corrected");
  await preview(editor.page);
  const fresh = await save(editor.page);
  expect(fresh.supersedesRequestId).toBe(first.requestId);
  expect(fresh.items[0].baseVersion).toBe(first.items[0].baseVersion + 1);
  await Promise.all([editor.context.close(), reviewer.context.close()]);
});

test("admin creates an account, changes its scope and revokes its active session", async ({ browser }) => {
  const admin = await actor(browser, "sysadmin01", "admin");
  const clerkA = await actor(browser, "clerk01", "office");
  const clerkB = await actor(browser, "clerk02", "office");
  const editorB = await actor(browser, "editor02", "editor");
  const reviewerB = await actor(browser, "reviewer02", "review");
  const idA = await parcel(clerkA.page, "MU 20"), idB = await parcel(clerkB.page, "MU 20");
  await attach(clerkB.page, "MU 20", "Scope B field note");
  async function document(page: Page, featureId: string, legacy: boolean) {
    const docs = await (await page.request.get("/api/v1/features/" + featureId + "/documents")).json();
    const doc = docs.find((item: { ticketId: string | null }) => legacy === !item.ticketId);
    expect(doc).toBeTruthy();
    return { ...doc, path: "/api/v1/features/" + featureId + "/documents/" + doc.documentId + "/versions/" + doc.versionNo + "/download" };
  }
  const originalA = await document(clerkA.page, idA, true);
  const originalB = await document(clerkB.page, idB, false);
  const ticket = "/api/v1/tickets/" + originalB.ticketId;
  async function ticketPost(page: Page, suffix: string, data: object) {
    const csrf = await (await page.request.get("/api/v1/auth/csrf")).json();
    const response = await page.request.post(ticket + suffix, { data, headers: { "X-CSRF-Token": csrf.token } });
    expect(response.status(), await response.text()).toBe(204);
  }
  await ticketPost(editorB.page, "/claim", {});
  const assigned = (await (await editorB.page.request.get(ticket)).json()).ticket;
  await ticketPost(editorB.page, "/submit-document", { revision: assigned.revision, documentId: originalB.documentId,
    versionNo: originalB.versionNo, reason: "Verify a scoped approved document" });
  const submitted = (await (await reviewerB.page.request.get(ticket)).json()).ticket;
  await ticketPost(reviewerB.page, "/decide-document", { revision: submitted.revision, approve: true });
  const docA = originalA.path, docB = originalB.path;
  const name = "stage15scope";
  const password = "Disposable-Stage15!";
  await admin.page.locator("summary").getByText("Create account", { exact: true }).click();
  await admin.page.getByLabel("Username", { exact: true }).fill(name);
  await admin.page.getByLabel("Initial password").fill(password);
  await admin.page.getByRole("button", { name: "Create account", exact: true }).click();
  await expect(admin.page.getByText("Account created. Add its scope grants.")).toBeVisible();
  const view = admin.page.getByRole("checkbox", { name: "View", exact: true });
  async function apply() {
    const wait = admin.page.waitForResponse(res => res.url().includes("/admin/grants/") && res.request().method() === "PUT");
    await admin.page.getByRole("button", { name: "Save scope grants" }).click();
    const response = await wait;
    expect(response.status(), await response.text()).toBe(204);
    await expect(admin.page.getByText("Changes saved.", { exact: true })).toBeVisible();
  }
  await view.check();
  await apply();
  const member = await actor(browser, name, "office", password);
  async function verify(allowed: string, hidden: string, goodDoc: string, badDoc: string) {
    const read = await member.page.request.get("/api/v1/features/search?q=MU%2020");
    expect((await read.json()).items.map((item: { featureId: string }) => item.featureId)).toEqual([allowed]);
    for (const [path, status] of [["/api/v1/features/" + allowed, 200], ["/api/v1/features/" + hidden, 404], [goodDoc, 200], [badDoc, 404]] as const)
      expect((await member.page.request.get(path)).status()).toBe(status);
  }
  await verify(idA, idB, docA, docB);
  await view.uncheck();
  await apply();
  await admin.page.getByRole("combobox", { name: "Scope", exact: true }).selectOption({ label: "B" });
  await view.check();
  await apply();
  await verify(idB, idA, docB, docA);
  admin.page.once("dialog", modal => void modal.accept());
  await admin.page.getByRole("button", { name: "Disable account" }).click();
  await expect(admin.page.getByRole("button", { name: "Enable account" })).toBeVisible();
  expect((await member.page.request.get("/api/v1/me")).status()).toBe(401);
  await Promise.all([admin.context.close(), clerkA.context.close(), clerkB.context.close(), member.context.close(),
    editorB.context.close(), reviewerB.context.close()]);
});

test("split compares two new shapes and retains download access and published lineage", async ({ browser }, testInfo) => {
  const clerk = await actor(browser, "clerk01", "office");
  const editor = await actor(browser, "editor01", "editor");
  const reviewer = await actor(browser, "reviewer01", "review");
  const original = await parcel(clerk.page, "MU 20");
  await selectEditor(editor.page, "MU 20");
  await editor.page.getByRole("combobox", { name: "Edit tool" }).selectOption("split");
  await editor.page.getByLabel("Sketch line (WKT)").fill("LINESTRING(650030 749990,650030 750050)");
  const shapes = await preview(editor.page);
  expect(shapes.results.map((item: { areaSquareMetres: number }) => item.areaSquareMetres)).toEqual([1200, 1200]);
  await editor.page.getByLabel("Business identifier 1").fill("S15 LEFT");
  await editor.page.getByLabel("Business identifier 2").fill("S15 RIGHT");
  await preview(editor.page);
  await save(editor.page);
  const request = await send(editor.page);
  await inspect(reviewer.page, request.requestId);
  const compare = reviewer.page.getByRole("region", { name: "Before and after" });
  await expect(compare).toContainText("S15 LEFT");
  await expect(compare).toContainText("S15 RIGHT");
  const doc = reviewer.page.getByRole("link", { name: /Download Allocation decision/ });
  const href = (await doc.getAttribute("href"))!;
  const bytes = await (await reviewer.page.request.get(href)).body();
  expect(bytes.subarray(0, 5).toString()).toBe("%PDF-");
  await reviewer.page.getByRole("button", { name: "Expand map" }).click();
  await expect(reviewer.page.getByRole("separator")).toHaveAttribute("aria-valuenow", "75");
  await reviewer.page.getByRole("button", { name: "Expand map" }).click();
  await expect(reviewer.page.getByRole("region", { name: "Proposal map comparison" }).locator("canvas").first()).toBeVisible();
  await reviewer.page.screenshot({ path: testInfo.outputPath("review-split.png") });

  const pending = await decision(reviewer.page, "approve", "Confirm both new parcels and original documents.");
  expect(pending.status).toBe("submitted");
  const administrator = await actor(browser, "sysadmin01", "admin");
  const csrf = await (await administrator.page.request.get("/api/v1/auth/csrf")).json();
  const governance = await administrator.page.request.post("/api/v1/admin/removals/" + pending.requestId + "/decision", {
    headers: { "X-CSRF-Token": csrf.token }, data: { approve: true, reason: "Approve the test split archive" },
  });
  expect(governance.status()).toBe(204);
  const approved = await decision(reviewer.page, "approve", "Publish the approved removal plan.");
  expect(approved.spatialDecision.lineage.map((link: { parentFeatureId: string }) => link.parentFeatureId)).toEqual([original, original]);
  expect(new Set(approved.spatialDecision.lineage.map((link: { childFeatureId: string }) => link.childFeatureId)).size).toBe(2);
  const archived = await clerk.page.request.get("/api/v1/features/" + original);
  expect(archived.status()).toBe(404);
  expect(await (await reviewer.page.request.get(href)).body()).toEqual(bytes);
  expect((await clerk.page.request.get(href)).status()).toBe(404);
  await Promise.all([clerk.context.close(), editor.context.close(), reviewer.context.close(), administrator.context.close()]);
});

test("opens reviewer and account workspaces for read-only inspection", async ({ browser }) => {
  const reviewer = await actor(browser, "reviewer01", "review");
  await inspect(reviewer.page, "a6300000-0000-4000-8000-000000000001", false);
  await expect(reviewer.page.getByRole("region", { name: "Before and after" })).toBeVisible();
  await reviewer.page.getByRole("button", { name: "Switch to Arabic" }).click();
  await expect(reviewer.page.locator("html")).toHaveAttribute("dir", "rtl");
  await expect(reviewer.page.getByRole("region", { name: "مقارنة المقترح على الخريطة" }).locator(".map-surface")).toHaveAttribute("dir", "ltr");
  const admin = await actor(browser, "sysadmin01", "admin");
  await admin.page.getByRole("button", { name: "clerk01", exact: true }).click();
  await expect(admin.page.getByRole("heading", { name: "Scope grants" })).toBeVisible();
  await admin.page.getByRole("button", { name: "Show on map" }).click();
  await expect(admin.page.locator(".office-map .map-surface")).toHaveAttribute("data-extent", /,/);
  await Promise.all([reviewer.context.close(), admin.context.close()]);
});
