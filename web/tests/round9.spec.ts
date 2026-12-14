import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { unzipSync } from "fflate";
import { expect, test, type Page } from "@playwright/test";

const fixtures = process.env.ACUD_AUTH_BROWSER_FIXTURES;
test.skip(!fixtures, "Run only against a disposable ACUD database.");
test.setTimeout(100_000);
test.use({ viewport: { width: 1440, height: 920 } });

async function signIn(page: Page, user: string) {
  const password = readFileSync(join(fixtures!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(line => line.startsWith(user + "\t"))?.split("\t")[1];
  page.setDefaultTimeout(14_000);
  await page.goto("/sign-in");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password", { exact: true }).fill(password!);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await page.waitForURL(/\/workspace(?:\/|$)/, { timeout: 25_000, waitUntil: "domcontentloaded" });
}

async function read(page: Page, path: string) {
  const response = await page.request.get("/api/v1/" + path);
  expect(response.ok(), await response.text()).toBe(true);
  return response.json();
}

async function csrf(page: Page) {
  return { "X-CSRF-Token": (await read(page, "auth/csrf")).token };
}

async function post(page: Page, path: string, data: unknown) {
  const response = await page.request.post("/api/v1/" + path, { headers: await csrf(page), data });
  expect(response.ok(), await response.text()).toBe(true);
  return response.status() === 204 ? null : response.json();
}

test("bundles companion files and retries a conflicting decode against the latest job", async ({ page }, info) => {
  await signIn(page, "editor01");
  await page.goto("/workspace/imports");
  const input = page.locator('input[name="file"]');
  execFileSync("python", [join(process.cwd(), "../tests/shapefile_fixtures.py"), fixtures!]);
  const contents = unzipSync(readFileSync(join(fixtures!, "arabic-parcels.zip")));
  const files = Object.entries(contents).map(([name, bytes]) => ({
    name, mimeType: "application/octet-stream", buffer: Buffer.from(bytes),
  }));
  const button = page.getByRole("button", { name: "Upload Spatial File", exact: true });
  await input.setInputFiles(files.filter(file => file.name.endsWith(".shp")));
  await button.click();
  await expect(page.getByText("Choose one Shapefile with matching SHP, DBF and SHX files.")).toBeVisible();
  await input.setInputFiles(files);
  const started = page.waitForResponse(response => response.url().endsWith("/decode") && response.ok());
  await button.click();
  const job = await (await started).json();
  expect(job).toMatchObject({ total: 3, status: "preview_ready" });

  const routePattern = "**/api/v1/imports/" + job.jobId + "/decode";
  const revisions: number[] = [];
  await page.route(routePattern, async route => {
    revisions.push(route.request().postDataJSON().revision);
    if (revisions.length === 1) await route.fulfill({ status: 409, json: { title: "The staging revision changed" } });
    else await route.continue();
  });
  const decode = page.getByRole("button", { name: "Decode and preview", exact: true });
  if (!await decode.isVisible()) await page.getByText("Source coordinates, layer & encoding", { exact: true }).click();
  const retried = page.waitForResponse(response => response.url().endsWith("/decode") && response.ok());
  await decode.click();
  const next = await (await retried).json();
  expect(revisions).toEqual([job.revision, job.revision]);
  expect(next.revision).toBeGreaterThan(job.revision);
  await page.screenshot({ path: info.outputPath("round9-import-preview.png") });
});

test("renders the audit's exact parcel set through an Arabic follow-up and its saved SVG", async ({ page }, info) => {
  await signIn(page, "clerk01");
  const scale = process.env.ACUD_TEST_AUDIT_SCALE === "1";
  const audit = await post(page, "assistant/ask", scale ? { question: "Run the Data Quality Audit for R7" }
    : { question: "Run Data Quality Audit", actionOverride: "data_quality_audit" });
  const expected = audit.highlightFeatureIds.slice().sort();
  expect(expected).toHaveLength(audit.qualityAudit.flaggedCount);
  if (scale) expect(expected).toHaveLength(75);
  else expect(expected.length).toBeGreaterThan(0);
  console.log("Verified exact layout scope:", expected.length, "flagged parcels.");
  const sheet = await post(page, "assistant/ask", { question: "اعملي بيهم layout", sessionId: audit.sessionId });
  expect(sheet.toolName).toBe("generate_parcel_layout");
  expect(sheet.highlightFeatureIds.slice().sort()).toEqual(expected);
  expect(sheet.layout.downloadSvgUrl).toContain("selection%3A");
  const svg = await page.request.get(sheet.layout.downloadSvgUrl);
  expect(svg.ok(), await svg.text()).toBe(true);
  const svgText = await svg.text();
  expect(svgText).toContain("<svg");
  const pdf = await page.request.get(sheet.layout.downloadPdfUrl);
  expect(pdf.ok(), await pdf.text()).toBe(true);
  expect((await pdf.body()).subarray(0, 5).toString()).toBe("%PDF-");
  const repeated = await post(page, "assistant/ask", {
    question: "Generate the current layout in portrait", sessionId: audit.sessionId,
  });
  expect(repeated.highlightFeatureIds.slice().sort()).toEqual(expected);
  expect(repeated.layout.orientation).toBe("portrait");
  const cleanAudit = scale ? await post(page, "assistant/ask", { question: "Run Data Quality Audit", actionOverride: "data_quality_audit" }) : audit;
  const clean = await post(page, "assistant/ask", {
    question: "اعملي layout للقطع الكامله ومفيهاش نواقص", sessionId: cleanAudit.sessionId,
  });
  expect(clean.toolName).toBe("generate_parcel_layout");
  expect(cleanAudit.qualityAudit.cleanCount).toBeGreaterThan(0);
  expect(clean.highlightFeatureIds).toHaveLength(cleanAudit.qualityAudit.cleanCount);
  expect(clean.highlightFeatureIds.some((id: string) => cleanAudit.highlightFeatureIds.includes(id))).toBe(false);
  expect(clean.layout.downloadSvgUrl).toContain("selection%3A");
  const cleanSvg = await page.request.get(clean.layout.downloadSvgUrl);
  expect(cleanSvg.ok()).toBe(true);
  expect(await cleanSvg.text()).toContain("<svg");
  console.log("Verified exact clean layout scope:", clean.highlightFeatureIds.length, "parcels.");
  await page.setContent(svgText);
  await page.screenshot({ fullPage: true, path: info.outputPath(scale ? "round9-exact-75-parcels.png" : "round9-exact-extent.png") });
});

test("retains the complete parcel set across a paginated table, search and comparison", async ({ page }) => {
  test.skip(process.env.ACUD_TEST_AUDIT_SCALE !== "1", "Use the populated Round 9 scale fixture.");
  await signIn(page, "clerk01");
  const table = await post(page, "assistant/ask", {
    question: "Show the full parcel inventory in a table", actionOverride: "query_filtered_table",
  });
  expect(table.table.rows).toHaveLength(50);
  expect(table.highlightFeatureIds.length).toBeGreaterThan(75);
  const tableLayout = await post(page, "assistant/ask", { question: "Make a layout for them", sessionId: table.sessionId });
  expect(tableLayout.highlightFeatureIds.slice().sort()).toEqual(table.highlightFeatureIds.slice().sort());

  const results = await post(page, "assistant/ask", { question: "Show parcels in R7" });
  expect(results.toolName).toBe("search_parcels");
  const searchLayout = await post(page, "assistant/ask", { question: "ارسمهم", sessionId: results.sessionId });
  expect(searchLayout.highlightFeatureIds).toHaveLength(75);

  const compare = await post(page, "assistant/ask", { question: "Compare R7 and CBD" });
  expect(compare.toolName).toBe("compare_entities");
  expect(compare.highlightFeatureIds.length).toBeGreaterThan(75);
  const compared = await post(page, "assistant/ask", { question: "Make a layout for these parcels", sessionId: compare.sessionId });
  expect(compared.highlightFeatureIds.slice().sort()).toEqual(compare.highlightFeatureIds.slice().sort());
});

test("finds only the exact Arabic filename, returns verified text and links the uploaded bytes", async ({ page }) => {
  await signIn(page, "clerk01");
  const { items } = await read(page, "features/search?q=MU%2020");
  const feature = items.find((item: { label: string }) => item.label === "MU 20").featureId;
  const contents = Buffer.from("رمز التحقق: سيزمك سيزمك سيزمك\nفحص ميداني");
  for (const [name, buffer] of [["محضر فحص ميداني.txt", contents], ["محضر بيانات أخرى.txt", Buffer.from("unrelated unrelated")]] as const) {
    const upload = await page.request.post("/api/v1/features/" + feature + "/documents", {
      headers: { ...await csrf(page), "Idempotency-Key": crypto.randomUUID() },
      multipart: { file: { name, mimeType: "text/plain", buffer }, title: name, reason: "Round 9 disposable test" },
    });
    expect(upload.ok(), await upload.text()).toBe(true);
  }
  const result = await post(page, "assistant/ask", { question: "ما أكثر كلمة تكررت في ملف محضر فحص ميداني.txt؟" });
  expect(result.documents.map((doc: { originalFilename: string }) => doc.originalFilename)).toEqual(["محضر فحص ميداني.txt"]);
  expect(result.answerAr).toContain("سيزمك");
  expect(result.answerAr).toContain("3");
  const downloaded = await page.request.get(result.documents[0].downloadUrl);
  expect(await downloaded.body()).toEqual(contents);
  const missing = await post(page, "assistant/ask", { question: 'Find the file named "not-a-real-parcel-file.txt"' });
  expect(missing.documents).toEqual([]);
  const attachments = await post(page, "assistant/ask", { question: 'Find the file named "survey.jpg"' });
  expect(attachments.documents).toEqual(expect.arrayContaining([
    expect.objectContaining({ sourceType: "message_attachment", originalFilename: "survey.jpg", parcelLabel: null }),
  ]));
});

function textPdf(text: string) {
  const stream = "BT /F1 14 Tf 20 100 Td (" + text + ") Tj ET";
  const objects = [
    "<< /Type /Catalog /Pages 2 0 R >>",
    "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
    "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 150] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
    "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
    "<< /Length " + stream.length + " >>\nstream\n" + stream + "\nendstream",
  ];
  let pdf = "%PDF-1.4\n";
  const offsets = [0];
  for (const [index, object] of objects.entries()) {
    offsets.push(pdf.length);
    pdf += (index + 1) + " 0 obj\n" + object + "\nendobj\n";
  }
  const start = pdf.length;
  pdf += "xref\n0 6\n0000000000 65535 f \n" + offsets.slice(1)
    .map(offset => String(offset).padStart(10, "0") + " 00000 n \n").join("");
  return Buffer.from(pdf + "trailer\n<< /Root 1 0 R /Size 6 >>\nstartxref\n" + start + "\n%%EOF\n");
}

test("Round 11 matches filename alternatives and retains every version on follow-up", async ({ page }) => {
  await signIn(page, "clerk01");
  const { items } = await read(page, "features/search?q=MU%2021");
  const feature = items.find((item: { label: string }) => item.label === "MU 21").featureId;
  const upload = async (name: string, documentId?: string) => {
    const base = "/api/v1/features/" + feature + "/documents";
    const response = await page.request.post(base + (documentId ? "/" + documentId + "/versions" : ""), {
      headers: { ...await csrf(page), "Idempotency-Key": crypto.randomUUID() },
      multipart: { file: { name, mimeType: "application/pdf", buffer: textPdf("Thursday is the recorded inspection day.") },
        ...(documentId ? {} : { title: name }), reason: "Round 11 synthetic document search" },
    });
    expect(response.ok(), await response.text()).toBe(true);
    return response.json();
  };
  const hamed = await upload("HAMED-original.pdf");
  await upload("HAMED-revised.pdf", hamed.documentId);
  await upload("HALIM-notes.pdf");
  await upload("334892_2.pdf");
  const partial = await post(page, "assistant/ask", { question: "في ملف عندك جزء من اسمه HA ولو لقيت اكتر من ملف هاتهم" });
  expect(partial.mode).toBe("documents");
  expect(partial.documents.map((doc: { originalFilename: string }) => doc.originalFilename)).toEqual(expect.arrayContaining(["HAMED-revised.pdf", "HALIM-notes.pdf"]));
  expect(partial.answerAr).toContain("HAMED-revised.pdf");
  expect(partial.answerAr).toContain("HALIM-notes.pdf");
  const both = await post(page, "assistant/ask", { question: "طيب والملف اللي اسمه HAMED واللي اسمه HALIM ?" });
  expect(both.documents.map((doc: { originalFilename: string }) => doc.originalFilename)).toEqual(expect.arrayContaining(["HAMED-revised.pdf", "HALIM-notes.pdf"]));
  const bare = await post(page, "assistant/ask", { question: "334892_2 ده اسم ملف عندك دور عليه وهاته ولو لقيته قولي الملخص للي جواه" });
  expect(bare.documents.map((doc: { originalFilename: string }) => doc.originalFilename)).toEqual(["334892_2.pdf"]);
  expect(bare.answerAr).toMatch(/Thursday|الخميس/i);
  const first = await post(page, "assistant/ask", { question: "هات ملفات القطعة MU 21" });
  const versions = await post(page, "assistant/ask", { question: "هل الملفات دي ليها اصدارات وايه اخر اصدار فيهم ؟", sessionId: first.sessionId });
  expect(versions.documents.every((doc: { featureId: string }) => doc.featureId === feature)).toBe(true);
  expect(versions.documents.filter((doc: { documentId: string }) => doc.documentId === hamed.documentId)
    .map((doc: { versionNo: number }) => doc.versionNo)).toEqual([2, 1]);
  expect(versions.answerAr).toContain("الأحدث 2");
});

test("Round 11 renders authenticated PDF canvases on desktop, mobile and chat", async ({ page, browser }, info) => {
  await signIn(page, "clerk01");
  const { items } = await read(page, "features/search?q=MU%2021");
  const feature = items.find((item: { label: string }) => item.label === "MU 21").featureId;
  const filename = "round11-canvas.pdf";
  const pdf = { name: filename, mimeType: "application/pdf", buffer: textPdf("PDF preview verified.") };
  const upload = await page.request.post("/api/v1/features/" + feature + "/documents", {
    headers: { ...await csrf(page), "Idempotency-Key": crypto.randomUUID() },
    multipart: { file: pdf, title: filename, reason: "Synthetic PDF canvas" },
  });
  expect(upload.ok(), await upload.text()).toBe(true);
  const uploaded = await upload.json();
  const base = `/api/v1/features/${feature}/documents/${uploaded.documentId}/versions/${uploaded.versionNo}`;
  for (const [verb, disposition] of [["preview", "inline"], ["download", "attachment"]]) {
    const file = await page.request.get(base + "/" + verb);
    expect(file.headers()["content-type"]).toContain("application/pdf");
    expect(file.headers()["content-disposition"]).toMatch(new RegExp("^" + disposition + ".*" + filename));
    expect(await file.body()).toEqual(pdf.buffer);
  }
  await post(page, "assistant/ask", { question: 'Find the file named "' + filename + '"' });
  await page.goto("/workspace/assistant");
  await page.getByRole("button", { name: "Preview", exact: true }).first().click();
  await expect(page.locator(".pdf-canvas-page canvas")).toBeVisible({ timeout: 20_000 });
  await expect(page.locator(".ai-doc-viewer iframe")).toHaveCount(0);
  await page.locator(".pdf-canvas-toolbar").getByRole("button", { name: "Zoom in" }).click();
  await expect(page.locator(".pdf-canvas-toolbar output")).toHaveText("125%");
  await page.screenshot({ path: info.outputPath("round11-assistant-desktop.png") });

  const mobile = await browser.newPage({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true });
  await signIn(mobile, "clerk01");
  await mobile.goto("/workspace/office?feature=" + feature + "&tab=documents");
  const drawer = mobile.getByRole("dialog", { name: "Details" });
  await expect(drawer).toBeVisible();
  const documentRow = drawer.locator("li").filter({ hasText: filename }).first();
  await documentRow.getByRole("button", { name: /Preview/ }).first().click();
  await expect(mobile.locator(".pdf-canvas-page canvas")).toBeVisible({ timeout: 20_000 });
  await mobile.screenshot({ path: info.outputPath("round11-office-mobile.png") });
  await mobile.goto("/workspace/messages");
  const [recipient] = await read(page, "chat/people?q=editor01");
  const sent = await page.request.post("/api/v1/chat/messages", {
    headers: await csrf(page),
    multipart: { recipientId: recipient.userId, clientMessageId: crypto.randomUUID(), body: "Round 11 private preview", files: pdf },
  });
  expect(sent.ok(), await sent.text()).toBe(true);
  const message = await sent.json();
  await mobile.goto("/workspace/messages?conversation=" + message.conversationId);
  await mobile.getByRole("button", { name: filename, exact: false }).first().click();
  await expect(mobile.locator(".pdf-canvas-page canvas")).toBeVisible({ timeout: 20_000 });
  await mobile.screenshot({ path: info.outputPath("round11-chat-mobile.png") });
  await mobile.close();
});

test("Round 11 opens the mobile review queue and exact notification destinations", async ({ page, browser }, info) => {
  await signIn(page, "editor01");
  const reviewer = await browser.newPage({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
  await signIn(reviewer, "reviewer01");
  const { items } = await read(page, "features/search?q=MU%2021");
  const feature = items.find((item: { label: string }) => item.label === "MU 21").featureId;
  const detail = await read(page, "features/" + feature);
  const profile = await read(page, "me");
  const scopeId = detail.scopeId ?? detail.scopeIds?.find((id: string) =>
    profile.grants.some((grant: { scopeId: string; action: string }) => grant.scopeId === id && grant.action === "ProposeEdit"))
    ?? profile.grants.find((grant: { action: string; layerId: string }) => grant.action === "ProposeEdit" && grant.layerId === "cp_parcel").scopeId;
  const draft = await post(page, "spatial/drafts", {
    layerId: "cp_parcel", scopeId, srid: 22992, operation: "attributes",
    sources: [{ featureId: feature, baseVersion: detail.versionNo ?? detail.version }],
    attributes: { project_name: "Round 11 Review Queue Change" },
  });
  await post(page, "review/requests/" + draft.requestId + "/submit", { revision: draft.revision });
  const queue = await read(reviewer, "review/requests?status=submitted");
  const summary = queue.find((record: { requestId: string }) => record.requestId === draft.requestId);
  expect(summary).toMatchObject({ submittedBy: "editor01", requestType: "attributes", parcelLabels: ["MU 21"], changedFields: expect.arrayContaining(["project_name"]) });
  expect(summary.districts.length).toBeGreaterThan(0);
  expect(summary.submittedAt).toBeTruthy();
  await reviewer.goto("/workspace/review");
  const drawer = reviewer.getByRole("dialog", { name: "Details" });
  await reviewer.locator(".review-pending-badge").click();
  await expect(drawer).toBeVisible();
  const requestButton = drawer.getByRole("button", { name: /MU 21.*project_name/ }).first();
  await expect(requestButton).toBeVisible();
  await reviewer.screenshot({ path: info.outputPath("round11-review-queue-mobile.png") });
  await requestButton.click();
  await expect(drawer.getByText("Round 11 Review Queue Change", { exact: true })).toBeVisible();
  await expect(drawer.getByRole("button", { name: "Approve request", exact: true })).toBeEnabled();
  await expect(drawer.getByRole("button", { name: "Reject request", exact: true })).toBeEnabled();
  await drawer.getByRole("button", { name: "Close", exact: true }).first().click();
  await reviewer.getByRole("button", { name: "Notifications & Alerts" }).click();
  await reviewer.getByRole("button", { name: /Review request submitted for review/ }).first().click();
  await expect(reviewer).toHaveURL(new RegExp("request=" + draft.requestId));
  await expect(drawer).toBeVisible();
  await expect(drawer.getByText("Round 11 Review Queue Change", { exact: true })).toBeVisible();
  await reviewer.screenshot({ path: info.outputPath("round11-review-request-mobile.png") });
  await drawer.getByRole("button", { name: "Close", exact: true }).first().click();
  const [recipient] = await read(page, "chat/people?q=reviewer01");
  const msg = await page.request.post("/api/v1/chat/messages", {
    headers: await csrf(page),
    multipart: { recipientId: recipient.userId, clientMessageId: crypto.randomUUID(), body: "Round 11 notification target" },
  });
  expect(msg.ok(), await msg.text()).toBe(true);
  await reviewer.goto("/workspace/messages");
  await reviewer.getByRole("button", { name: "Notifications & Alerts" }).click();
  await reviewer.getByRole("button", { name: /New message from editor01/ }).first().click();
  await expect(reviewer).toHaveURL(/messages\?user=/);
  await expect(reviewer.getByText("Round 11 notification target", { exact: true })).toBeVisible();
  const clerk = await browser.newPage();
  await signIn(clerk, "clerk01");
  const parcelUpload = await clerk.request.post("/api/v1/features/" + feature + "/documents", {
    headers: { ...await csrf(clerk), "Idempotency-Key": crypto.randomUUID() },
    multipart: { file: { name: "qa-parcel-alert.pdf", mimeType: "application/pdf", buffer: textPdf("Parcel notification evidence.") },
      title: "QA parcel alert", reason: "Synthetic notification" },
  });
  expect(parcelUpload.ok(), await parcelUpload.text()).toBe(true);
  await reviewer.reload();
  await reviewer.getByRole("button", { name: "Notifications & Alerts" }).click();
  await reviewer.getByRole("button", { name: /New document uploaded: QA parcel alert/ }).click();
  await expect(reviewer).toHaveURL(new RegExp("office\\?feature=" + feature + "&tab=documents"));
  await expect(drawer.getByRole("tab", { name: /Documents/ })).toHaveAttribute("aria-selected", "true");
  const planner = await browser.newPage();
  await signIn(planner, "planning01");
  const plan = await planner.request.post("/api/v1/planning/sources", {
    headers: { ...await csrf(planner), "Idempotency-Key": crypto.randomUUID() },
    multipart: { file: { name: "qa-planning-alert.pdf", mimeType: "application/pdf", buffer: textPdf("Planning notification evidence.") },
      title: "QA planning alert", reason: "Synthetic planning notification", uploadScope: "master" },
  });
  expect(plan.ok(), await plan.text()).toBe(true);
  const { ticketId } = await plan.json();
  await reviewer.goto("/workspace/review");
  await reviewer.getByRole("button", { name: "Notifications & Alerts" }).click();
  await reviewer.getByRole("button", { name: /Planning source uploaded: QA planning alert/ }).click();
  await expect(reviewer).toHaveURL(new RegExp("planning\\?ticket=" + ticketId));
  await expect(drawer.getByRole("heading", { name: /QA planning alert/ })).toBeVisible();
  await drawer.locator("li").filter({ hasText: "qa-planning-alert.pdf" }).getByRole("button", { name: "Preview" }).click();
  await expect(reviewer.locator(".pdf-canvas-page canvas")).toBeVisible({ timeout: 20_000 });
  await planner.close();
  await clerk.close();
  await reviewer.close();
});

test("Round 10 reads parcel workbook rows and keeps private attachments inside their conversation", async ({ page, browser }, info) => {
  test.skip(process.env.ACUD_RUN_SYNTHETIC_OPENROUTER !== "1", "Opt in to send disposable fixture files to Gemini.");
  test.setTimeout(160_000);
  await signIn(page, "clerk01");
  const { items } = await read(page, "features/search?q=MU%2021");
  const featureId = items.find((item: { label: string }) => item.label === "MU 21").featureId;
  const workbook = readFileSync(join(process.cwd(), "../src/ACUD.Seed/Samples/allocation.xlsx"));
  const upload = await page.request.post("/api/v1/features/" + featureId + "/documents", {
    headers: { ...await csrf(page), "Idempotency-Key": crypto.randomUUID() },
    multipart: { file: { name: "qa-allocation.xlsx", mimeType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", buffer: workbook },
      title: "QA allocation workbook", reason: "Round 10 synthetic workbook" },
  });
  expect(upload.ok(), await upload.text()).toBe(true);
  const question = "وريني إيه الورق الموجود على القطعة MU 21 وقولي إيه الموجود في صفوف الشيت بتاع التخصيص";
  const parcel = await post(page, "assistant/ask", { question });
  expect(parcel).toMatchObject({ toolName: "search_documents", mode: "document_content", fastPath: false,
    provider: "~google/gemini-hydrogen-latest", verifierPassed: true });
  expect(parcel.answerAr).toMatch(/[\u0600-\u06ff]/);
  expect(parcel.answerAr).toMatch(/MU[\s-]*21/);
  expect(parcel.answerAr).toMatch(/MU[\s-]*22/);
  expect(parcel.answerAr).toMatch(/\[E\d+\]/);
  expect(parcel.documents.every((file: { featureId: string }) => file.featureId === featureId)).toBe(true);
  const file = parcel.documents.find((document: { originalFilename: string }) => document.originalFilename === "qa-allocation.xlsx");
  const inspect = await page.request.get(file.inspectUrl);
  expect(inspect.ok(), await inspect.text()).toBe(true);
  expect(await inspect.json()).toMatchObject({ kind: "spreadsheet", filename: "qa-allocation.xlsx" });
  expect(await (await page.request.get(file.downloadUrl)).body()).toEqual(workbook);

  const [recipient] = await read(page, "chat/people?q=editor01");
  const attachmentName = "qa-private-board-note.pdf";
  const sent = await page.request.post("/api/v1/chat/messages", {
    headers: await csrf(page),
    multipart: { recipientId: recipient.userId, clientMessageId: crypto.randomUUID(), body: "Synthetic review note",
      files: { name: attachmentName, mimeType: "application/pdf", buffer: textPdf("Review postponed until Wednesday.") } },
  });
  expect(sent.ok(), await sent.text()).toBe(true);
  const privateQuestion = 'Which day was the review postponed until in the file "' + attachmentName + '"?';
  const member = await browser.newPage();
  const outsider = await browser.newPage();
  await Promise.all([signIn(member, "editor01"), signIn(outsider, "board01")]);
  const [allowed, denied] = await Promise.all([
    post(member, "assistant/ask", { question: privateQuestion }),
    post(outsider, "assistant/ask", { question: privateQuestion }),
  ]);
  expect(allowed).toMatchObject({ fastPath: false, provider: "~google/gemini-hydrogen-latest", verifierPassed: true });
  expect(allowed.answerEn).toContain("Wednesday");
  expect(allowed.answerEn).toMatch(/\[E\d+\]/);
  expect(allowed.documents).toEqual([expect.objectContaining({ sourceType: "message_attachment", originalFilename: attachmentName })]);
  expect((await member.request.get(allowed.documents[0].previewUrl)).ok()).toBe(true);
  expect(denied.documents).toEqual([]);
  expect(denied.answerEn).not.toContain("Wednesday");
  expect((await outsider.request.get(allowed.documents[0].downloadUrl)).status()).toBe(404);

  await page.goto("/workspace/assistant");
  await expect(page.locator(".ai-turn").first().locator(".ai-answer-body")).toContainText(/MU[\s-]*22/);
  await page.getByRole("button", { name: /Show 1 on Map|عرض 1 على الخريطة/i }).click();
  await expect(page.locator(".ai-map-pane [data-basemap-ready=true]")).toBeVisible({ timeout: 25_000 });
  await page.screenshot({ path: info.outputPath("round10-workbook-and-map.png"), fullPage: true });
  await member.goto("/workspace/assistant");
  await expect(member.locator(".ai-turn").first().locator(".ai-answer-body")).toContainText("Wednesday");
  await expect(member.locator(".ai-map-pane [data-basemap-ready=true]")).toBeVisible({ timeout: 25_000 });
  await member.screenshot({ path: info.outputPath("round10-private-pdf.png"), fullPage: true });
  const followup = await post(member, "assistant/ask", {
    question: "Can you repeat just the new day from that file?", sessionId: allowed.sessionId,
  });
  expect(followup.answerEn).toContain("Wednesday");
  expect(followup.documents.map((document: { originalFilename: string }) => document.originalFilename)).toEqual([attachmentName]);
  await Promise.all([member.close(), outsider.close()]);
});

test("Round 10 preserves district layouts, workbook exports and both PDF exports", async ({ page }) => {
  await signIn(page, "board01");
  const district = await post(page, "assistant/ask", { question: "Generate a layout for district R7" });
  expect(district.toolName).toBe("generate_parcel_layout");
  expect(district.layout.downloadPdfUrl).toBeTruthy();
  const table = await post(page, "assistant/ask", {
    question: "Show the full parcel inventory in a table", actionOverride: "query_filtered_table",
  });
  expect(table.fastPath).toBe(true);
  const base = "/api/v1/assistant/export/" + table.table.exportToken;
  const spreadsheet = await page.request.get(base + "?format=xlsx&lang=en");
  expect(spreadsheet.ok(), await spreadsheet.text()).toBe(true);
  const archive = unzipSync(await spreadsheet.body());
  expect(Object.keys(archive).some(path => /^xl\/worksheets\/[^/]+\.xml$/.test(path))).toBe(true);
  const [tablePdf, dashboardPdf] = await Promise.all([
    page.request.get(base + "?format=pdf&lang=en"),
    page.request.post("/api/v1/dashboard/export-pdf", { headers: await csrf(page), data: { lang: "ar" } }),
  ]);
  for (const pdf of [tablePdf, dashboardPdf]) {
    expect(pdf.ok(), `${pdf.url()} returned ${pdf.status()}`).toBe(true);
    expect((await pdf.body()).subarray(0, 5).toString()).toBe("%PDF-");
  }
});

test("reads an exact PDF when the primary document reader is unavailable", async ({ page }) => {
  test.skip(process.env.ACUD_TEST_PDF_FALLBACK !== "1", "Use a fixture API without a Python reader.");
  await signIn(page, "clerk01");
  const { items } = await read(page, "features/search?q=MU%2021");
  const feature = items.find((item: { label: string }) => item.label === "MU 21").featureId;
  const filename = "QA fallback report.pdf";
  const upload = await page.request.post("/api/v1/features/" + feature + "/documents", {
    headers: { ...await csrf(page), "Idempotency-Key": crypto.randomUUID() },
    multipart: { file: { name: filename, mimeType: "application/pdf", buffer: textPdf("stagingword stagingword stagingword") },
      title: filename, reason: "Disposable fallback test" },
  });
  expect(upload.ok(), await upload.text()).toBe(true);
  const result = await post(page, "assistant/ask", { question: 'What is the most frequent word in the file named "QA fallback report.pdf"?' });
  expect(result.documents[0].originalFilename).toBe(filename);
  expect(result.answerEn).toContain("stagingword");
  expect(result.answerEn).toContain("3");
});

test("an administrator restores an archived parcel to the map with its attributes", async ({ page, browser }, info) => {
  const staff = await browser.newPage();
  await signIn(staff, "clerk01");
  await signIn(page, "sysadmin01");
  const { items } = await read(staff, "features/search?q=MU%2024");
  const parcel = items.find((item: { label: string }) => item.label === "MU 24");
  const reason = "Round 9 archive test";
  const editor = await browser.newPage();
  await signIn(editor, "editor01");
  const request = await post(editor, "admin/removals/request", { featureId: parcel.featureId, reason });
  await post(page, "admin/removals/feature-requests/" + request.removalId + "/decision", { approve: true, reason });
  expect((await staff.request.get("/api/v1/features/" + parcel.featureId)).status()).toBe(404);
  await page.goto("/workspace/removals");
  await page.getByRole("button", { name: "Archived Parcels", exact: true }).click();
  const row = page.locator("li").filter({ hasText: reason });
  await expect(row).toContainText("MU 24");
  await expect(row).toContainText("m²");
  await page.screenshot({ path: info.outputPath("round9-archived-parcel.png") });
  await row.getByRole("button", { name: "Restore Parcel", exact: true }).click();
  await page.getByRole("button", { name: "Confirm Restore", exact: true }).click();
  await expect(page.getByText("Parcel restored and map updated.").first()).toBeVisible();
  const restored = await read(staff, "features/" + parcel.featureId);
  expect(restored.label).toBe("MU 24");
  await page.getByRole("button", { name: "Restored / History", exact: true }).click();
  await expect(page.locator("li").filter({ hasText: reason })).toContainText("MU 24");
  await staff.close();
  await editor.close();
});

test("a historical document version opens in chat with a working parcel link", async ({ page }, info) => {
  await signIn(page, "clerk01");
  const { items } = await read(page, "features/search?q=MU%2021");
  const feature = items.find((item: { label: string }) => item.label === "MU 21").featureId;
  await page.goto("/workspace/office?feature=" + feature);
  const [document] = await read(page, "features/" + feature + "/documents");
  await page.getByRole("tab", { name: /^Documents/ }).click();
  const card = page.locator(".office-doc-list > li").filter({ has: page.getByRole("heading", { name: document.title, exact: true }) });
  await card.getByRole("button", { name: "Version history", exact: true }).click();
  const versionLink = card.locator(".office-versions").getByRole("link", { name: "Share in Chat", exact: true })
    .filter({ visible: true });
  await expect(versionLink).toHaveCount(2);
  const href = await versionLink.last().getAttribute("href");
  expect(href).toContain("featureId=" + feature);
  expect(href).toContain("documentId=" + document.documentId);
  expect(href).toContain("versionNo=1");
  const people = await read(page, "chat/people?q=editor01");
  await page.goto(href! + "&user=" + people[0].userId);
  await page.getByRole("button", { name: "Send message", exact: true }).click();
  await page.getByRole("button", { name: /Linked parcel document/ }).last().click();
  await expect(page.getByRole("dialog")).toContainText("handover.pdf");
  const details = page.getByRole("link", { name: "View Parcel Details", exact: true });
  await expect(details).toHaveAttribute("href", "/workspace/office?feature=" + feature);
  await page.screenshot({ path: info.outputPath("round9-chat-view-parcel.png") });
  await details.click();
  await expect(page).toHaveURL(new RegExp("/workspace/office\\?feature=" + feature));
});

async function mapClick(page: Page, x: number, y: number) {
  const surface = page.locator(".editor-map .map-surface");
  const bounds = (await surface.getAttribute("data-extent"))!.split(",").map(Number);
  const box = (await surface.locator(".map-target").boundingBox())!;
  const pixel = {
    x: box.x + (x - bounds[0]) * box.width / (bounds[2] - bounds[0]),
    y: box.y + (bounds[3] - y) * box.height / (bounds[3] - bounds[1]),
  };
  const hit = await page.evaluate(({ x, y }) => document.elementFromPoint(x, y)?.closest(".map-target") != null, pixel);
  expect(hit, "The projected coordinate must be inside the interactive map: " + JSON.stringify({ x, y, bounds, pixel })).toBe(true);
  await page.mouse.click(pixel.x, pixel.y);
}

test("the editor clears empty selections, constrains a sketch and releases it after saving", async ({ page, browser }, info) => {
  await signIn(page, "editor01");
  const select = async () => {
    await page.getByLabel("Find a feature", { exact: true }).fill("MU 21");
    await page.getByRole("button", { name: "Search", exact: true }).click();
    await page.locator(".editor-results").getByRole("button", { name: "MU 21", exact: true }).click();
    await expect(page.getByRole("region", { name: "MU 21", exact: true })).toBeVisible();
    await expect(page.locator(".editor-map .map-surface")).toHaveAttribute("data-extent", /6860/);
  };
  await select();
  await mapClick(page, 686090, 811190);
  await expect(page.getByRole("button", { name: "Clear selection", exact: true }).first()).toBeDisabled();

  const openDraw = page.getByRole("toolbar", { name: "Editing tools" }).getByRole("button", { name: "Draw", exact: true });
  await openDraw.click();
  await page.getByRole("button", { name: "Zoom out", exact: true }).click();
  await expect.poll(async () => Number((await page.locator(".editor-map .map-surface")
    .getAttribute("data-extent"))!.split(",")[1])).toBeLessThan(811164);
  await expect(page.getByRole("button", { name: "Finish sketch", exact: true })).toBeVisible();
  await mapClick(page, 686080, 811188);
  await page.getByRole("button", { name: "Parallel", exact: true }).click();
  await mapClick(page, 686090, 811200);
  await expect(page.getByText("Click to place the constrained vertex", { exact: true })).toBeVisible();
  await mapClick(page, 686097, 811177);
  await expect(page.getByRole("button", { name: "Parallel", exact: true })).toHaveAttribute("aria-pressed", "false");
  await page.getByRole("button", { name: "Perpendicular", exact: true }).click();
  await mapClick(page, 686090, 811200);
  await expect(page.getByText("Click to place the constrained vertex", { exact: true })).toBeVisible();
  await mapClick(page, 686106, 811173);
  await expect(page.getByRole("button", { name: "Perpendicular", exact: true })).toHaveAttribute("aria-pressed", "false");
  await mapClick(page, 686080, 811173);
  const drawPreview = page.waitForResponse(response => response.request().method() === "POST" && response.url().endsWith("/spatial/preview"));
  await page.getByRole("button", { name: "Finish sketch", exact: true }).click();
  const draw = await drawPreview;
  const xy = draw.request().postDataJSON().geometryWkt.match(/[0-9.]+/g).map(Number);
  expect(xy[1]).toBeCloseTo(xy[3], 4);
  expect(xy[2]).toBeCloseTo(xy[4], 4);
  const toolForm = page.locator(".editor-tool-form");
  await toolForm.getByRole("combobox", { name: "Attribute", exact: true }).selectOption("parcel_number");
  await toolForm.locator("textarea").filter({ visible: true }).fill("ROUND9-DRAW");
  const attributePreview = page.waitForResponse(response => response.request().method() === "POST"
    && response.url().endsWith("/spatial/preview"));
  await toolForm.getByRole("button", { name: "Preview edit", exact: true }).click();
  const validated = await attributePreview;
  expect(validated.ok(), await validated.text()).toBe(true);
  expect((await validated.json()).canCreateDraft, await validated.text()).toBe(true);
  const savedDraw = page.waitForResponse(response => response.request().method() === "POST"
    && response.url().endsWith("/spatial/drafts"));
  await page.getByRole("button", { name: "Save draft", exact: true }).click();
  expect((await savedDraw).ok()).toBe(true);
  await expect(page.getByRole("button", { name: "Clear selection", exact: true }).first()).toBeEnabled();
  await page.screenshot({ path: info.outputPath("round9-constrained-draw.png") });
  await page.getByRole("button", { name: "Clear selection", exact: true }).first().click();

  await select();
  const reshape = page.getByRole("toolbar", { name: "Editing tools" }).getByRole("button", { name: "Reshape", exact: true });
  await reshape.click();
  await page.getByRole("combobox", { name: "Ring path to replace", exact: true }).selectOption("reverse");
  const sketch = page.getByRole("button", { name: "Sketch line", exact: true });
  if (!await page.getByRole("button", { name: "Finish sketch", exact: true }).isVisible()) await sketch.click();
  await mapClick(page, 686060, 811200);
  await mapClick(page, 686090, 811192);
  await mapClick(page, 686120, 811200);
  const previewed = page.waitForResponse(response => response.request().method() === "POST" && response.url().endsWith("/spatial/preview"));
  await page.getByRole("button", { name: "Finish sketch", exact: true }).click();
  const preview = await previewed;
  expect(preview.ok(), await preview.text()).toBe(true);
  const proposal = await preview.json();
  expect(proposal.results[0].geometry.type).toMatch(/Polygon/);
  expect(proposal.afterAreaSquareMetres).not.toEqual(proposal.beforeAreaSquareMetres);
  await expect(page.getByRole("region", { name: "Draft comparison", exact: true })).toBeVisible();
  await page.screenshot({ path: info.outputPath("round9-reshape-preview.png") });
  await page.getByRole("button", { name: "Save draft", exact: true }).click();
  await expect(page.getByRole("button", { name: "Clear selection", exact: true }).first()).toBeEnabled();
  const submitted = page.waitForResponse(response => response.request().method() === "POST" && response.url().endsWith("/submit"));
  await page.getByRole("button", { name: "Save & Submit for Review", exact: true }).click();
  expect((await submitted).ok()).toBe(true);
  await expect(openDraw).toBeEnabled();
  const draft = await (await submitted).json();
  type Pending = { requestId: string; geometryEwkbHex: string };
  const pending = async (actor: Page) => (await read(actor, "review/requests/pending-features")) as Pending[];
  const belongsToDraft = (item: Pending) => item.requestId === draft.requestId;
  const reviewer = await browser.newPage();
  const officer = await browser.newPage();
  await signIn(reviewer, "reviewer01");
  await signIn(officer, "clerk01");
  const officerRead = () => read(officer, "features/" + proposal.results[0].featureId);
  const approvedBefore = await officerRead();

  expect((await pending(page)).find(belongsToDraft)?.geometryEwkbHex).toBeTruthy();
  expect((await pending(reviewer)).find(belongsToDraft)?.geometryEwkbHex).toBeTruthy();
  expect((await pending(officer)).find(belongsToDraft)).toBeUndefined();
  expect(approvedBefore.geometry).not.toEqual(proposal.results[0].geometry);
  const decision = await post(reviewer, "review/requests/" + draft.requestId + "/reject", {
    reason: "Verified rejection leaves the original parcel intact.",
  });
  expect(decision.status).toBe("rejected");
  expect((await pending(page)).find(belongsToDraft)).toBeUndefined();
  expect((await officerRead()).geometry).toEqual(approvedBefore.geometry);
  expect((await read(page, "review/requests/" + draft.requestId)).decisionReason).toBe(decision.decisionReason);

  const newDraft = await post(page, "spatial/drafts", preview.request().postDataJSON());
  await post(page, "review/requests/" + newDraft.requestId + "/submit", { revision: newDraft.revision });
  const approved = await post(reviewer, "review/requests/" + newDraft.requestId + "/approve", { reason: "Verified reshaped boundary." });
  expect(approved.status).toBe("approved");
  expect((await officerRead()).geometry).toEqual(proposal.results[0].geometry);
  await reviewer.close();
  await officer.close();
});

test("the construction lock keeps both pages visible and intercepts interaction", async ({ page }, info) => {
  test.skip(process.env.NEXT_PUBLIC_LOCK_EDIT_IMPORT === "false", "Run the lock verification separately.");
  await signIn(page, "editor01");
  const notice = "This section is currently under construction and being updated.";
  for (const section of ["editor", "imports"]) {
    await page.goto("/workspace/" + section);
    await expect(page.locator("[data-locked-workspace] h1")).toBeVisible();
    await expect(page.locator("[data-locked-workspace] .ol-viewport").first()).toBeVisible();
    await expect(page.locator("[data-locked-workspace]")).toHaveAttribute("inert", "");
    const cover = page.getByRole("button", { name: notice, exact: true });
    await expect(cover).toHaveCSS("cursor", "not-allowed");
    await expect(page.locator(".construction-lock-status")).toHaveText(notice);
    await expect(page.locator("[data-sonner-toast]").filter({ hasText: notice })).toBeVisible();
    const changes: string[] = [];
    const track = (request: import("@playwright/test").Request) => {
      if (request.method() === "POST" && /\/(spatial|imports)(\/|$)/.test(request.url())) changes.push(request.url());
    };
    page.on("request", track);
    await cover.click({ position: { x: 60, y: 120 } });
    await cover.focus();
    await page.keyboard.press("Enter");
    await expect(page.locator("[data-sonner-toast]").filter({ hasText: notice })).toBeVisible();
    expect(changes).toEqual([]);
    page.off("request", track);
    await cover.evaluate(button => button.blur());
    await page.screenshot({ path: info.outputPath("round9-locked-" + section + ".png") });
  }
  await page.getByRole("navigation", { name: "Workspace" }).getByRole("link", { name: "Editor", exact: true }).click();
  await expect(page).toHaveURL(/\/workspace\/editor$/);
  await page.getByRole("banner").getByRole("link", { name: "Messages", exact: true }).click();
  await expect(page).toHaveURL(/\/workspace\/messages$/);
});
