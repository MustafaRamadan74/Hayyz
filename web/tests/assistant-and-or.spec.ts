import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { strFromU8, unzipSync } from "fflate";
import { test, expect, type Page } from "@playwright/test";

function resolveCredentials(): Record<string, string> {
  const map: Record<string, string> = {};
  const fixtureDirectory = process.env.ACUD_AUTH_BROWSER_FIXTURES;
  if (!fixtureDirectory) return map;
  const loginFile = join(fixtureDirectory, "demo-logins.txt");
  if (!existsSync(loginFile)) return map;
  for (const line of readFileSync(loginFile, "utf8").split(/\r?\n/)) {
    const parts = line.split("\t");
    if (parts.length >= 2 && parts[0].trim()) {
      map[parts[0].trim()] = parts[1].trim();
    }
  }
  return map;
}

const creds = resolveCredentials();
const skipReason = Object.keys(creds).length === 0 ? "Set ACUD_AUTH_BROWSER_FIXTURES to an isolated demo's credentials directory." : undefined;

async function signIn(page: Page, username: string, workspace: string) {
  const pw = creds[username];
  if (!pw) throw new Error(`Missing password for ${username}`);
  await page.goto("/sign-in");
  await page.getByLabel(/Username|اسم المستخدم/i).fill(username);
  await page.getByLabel(/^(Password|كلمة المرور)$/i).fill(pw);
  await page.getByRole("button", { name: /Sign in|تسجيل الدخول/i }).click();
  await expect(page).toHaveURL(`/workspace/${workspace}`, { timeout: 60_000 });
}

test.describe("ACUD Enterprise AI & Advanced OR Master Plan E2E", () => {
  test.skip(Boolean(skipReason), skipReason);
  test.setTimeout(180_000);
  test.use({ actionTimeout: 12_000, navigationTimeout: 30_000 });

  test("Assistant streaming, sessions, layouts, exports and portfolio scenarios", async ({ page }, testInfo) => {
    await signIn(page, "board01", "board");

    // 1. Navigate to /workspace/assistant & verify map + Arabic workspace
    await page.goto("/workspace/assistant");
    await expect(page.locator(".ai-enterprise-shell")).toBeVisible({ timeout: 20_000 });
    await expect(page.locator(".ai-map-pane canvas").first()).toBeVisible({ timeout: 20_000 });

    const qInput = page.locator(".ai-question-input");
    const sendBtn = page.locator(".ai-send-btn");

    // 2. Ask a natural-language comparison in Arabic (Compare R7 vs R8).
    await qInput.fill("ممكن تقارنلي بين الحي السابع والحي الثامن في العاصمة الإدارية؟");
    await sendBtn.click();

    await expect(page.locator(".ai-turn").first().locator(".ai-data-table")).toBeVisible({ timeout: 45_000 });
    await expect(page.locator(".ai-turn").first().locator(".ai-guard-tag")).toBeVisible();
    const firstAnswer = await page.locator(".ai-turn").first().locator(".ai-answer-body").innerText();
    expect(firstAnswer.match(/Compared|تمت مقارنة/g)).toHaveLength(1);
    await expect(page.locator(".ai-turn").first().locator(".ai-followup-chips button").first()).toBeVisible();
    await page.screenshot({ path: testInfo.outputPath("01-assistant-comparison.png"), fullPage: true });

    // 3. Test FastPath Parcel Query + Pronoun Continuity + Session Persistence across browser reload
    await qInput.fill("NAC-A-01");
    await sendBtn.click();
    await expect(page.locator(".ai-turn").nth(1).locator(".ai-kpi-grid")).toBeVisible({ timeout: 25_000 });

    // Pronoun follow-up inside same session ("هات ملفاتها ومستنداتها")
    await qInput.fill("هات ملفاتها ومستنداتها");
    await sendBtn.click();
    await expect(page.locator(".ai-turn").nth(2).locator(".ai-bot-msg")).toBeVisible({ timeout: 30_000 });
    await expect(page.locator(".ai-stop-btn")).toHaveCount(0, { timeout: 30_000 });

    // Verify active session appears in sidebar & reload page cleanly -> DB session restores
    await expect(page.locator(".ai-session-row.is-active")).toBeVisible({ timeout: 15_000 });
    await page.reload({ waitUntil: "domcontentloaded" });
    await expect(page.locator(".ai-turn")).toHaveCount(3, { timeout: 20_000 });

    // Rename & Pin session
    const activeRow = page.locator(".ai-session-row.is-active");
    await activeRow.hover();
    await activeRow.getByTitle(/Rename|إعادة تسمية/).click();
    const renameInput = page.locator(".ai-session-rename-input");
    await renameInput.fill("جلسة اختبار التطوير العمراني E2E");
    await renameInput.press("Enter");
    await expect(page.locator(".ai-session-row.is-active")).toContainText("جلسة اختبار التطوير العمراني E2E", { timeout: 15_000 });

    await page.locator(".ai-session-row.is-active").getByTitle(/Pin|تثبيت/).click();
    await expect(page.locator(".ai-session-bucket").first()).toContainText(/Pinned|المثبتة/);

    // 4. Test Streaming Stop Generating (AbortController)
    await qInput.fill("اعمل تقييم تفصيلي شامل لجودة بيانات الأراضي المتصرف فيها والمشاريع في العاصمة");
    await sendBtn.click();
    const stopBtn = page.locator(".ai-stop-btn");
    if (await stopBtn.isVisible({ timeout: 3000 }).catch(() => false)) {
      await stopBtn.click();
    }
    await expect(sendBtn).toBeVisible({ timeout: 15_000 });

    // 5. Query Filtered Table + Streaming Excel (.xlsx) & Chunked PDF Export
    let allowSessionCreation!: () => void;
    const creationGate = new Promise<void>(resolve => { allowSessionCreation = resolve; });
    const sessionEndpoint = /\/api\/v1\/assistant\/sessions$/;
    await page.route(sessionEndpoint, async route => {
      if (route.request().method() === "POST") await creationGate;
      await route.continue();
    });
    try {
      await page.locator(".ai-new-btn").click();
      await expect(qInput).toBeDisabled();
    } finally {
      allowSessionCreation();
    }
    await expect(qInput).toBeEnabled();
    await page.unroute(sessionEndpoint);
    await expect(page.locator(".ai-quick-grid")).toBeVisible({ timeout: 10_000 });

    await qInput.fill("هات كل قطع المحفظة");
    await sendBtn.click();
    const tableBlock = page.locator(".ai-table-block").first();
    await expect(tableBlock).toBeVisible({ timeout: 25_000 });
    await expect(tableBlock.locator("tfoot")).toContainText(/Grand Totals|الإجمالي الكلي/);

    const exportedParcelCount = Number((await tableBlock.locator(".ai-row-count").innerText()).match(/\d+/)?.[0]);
    const excelPromise = page.waitForEvent("download", { timeout: 35_000 });
    await tableBlock.getByRole("button", { name: /Excel/i }).click();
    const excelDownload = await excelPromise;
    expect(excelDownload.suggestedFilename()).toMatch(/\.xlsx$/);
    const xlsxPath = await excelDownload.path();
    expect(xlsxPath).toBeTruthy();
    const workbook = unzipSync(readFileSync(xlsxPath!));
    const sheetPath = Object.keys(workbook).find(path => /^xl\/worksheets\/[^/]+\.xml$/.test(path));
    expect(sheetPath).toBeTruthy();
    const dataSheet = strFromU8(workbook[sheetPath!]);
    expect(exportedParcelCount).toBeGreaterThan(0);
    expect(dataSheet.match(/<(?:\w+:)?row\b/g)?.length).toBe(exportedParcelCount + 2);
    expect(dataSheet).toMatch(/NAC-[AB]-\d{2}/);

    // Verify Chunked PDF Download
    const pdfPromise = page.waitForEvent("download", { timeout: 60_000 });
    await tableBlock.getByRole("button", { name: /Export PDF|تصدير PDF/i }).click();
    const pdfDownload = await pdfPromise;
    expect(pdfDownload.suggestedFilename()).toMatch(/\.pdf$/);
    const pdfPath = await pdfDownload.path();
    expect(pdfPath).toBeTruthy();
    expect(readFileSync(pdfPath!).subarray(0, 5).toString()).toBe("%PDF-");

    // 6. Architectural Parcel Layout Studio + Visual Slot Editor + Auto-Detect + Save
    await qInput.fill("اعمل لوحة هندسية للقطعة NAC-A-01");
    await sendBtn.click();
    await expect(page.locator(".ai-inline-layout-thumb").first()).toBeVisible({ timeout: 30_000 });
    await page.getByRole("button", { name: /Open Layout Studio|فتح الاستوديو/i }).first().click();

    const layoutDialog = page.getByRole("dialog", { name: /Layout|اللوحة الهندسية/i });
    await expect(layoutDialog).toBeVisible();
    await page.screenshot({ path: testInfo.outputPath("02-layout-preview-modal.png") });

    await layoutDialog.getByRole("button", { name: /Visual Slot Editor|محرر الخانات/i }).click();
    await expect(layoutDialog.locator(".ai-slot-canvas")).toBeVisible();
    await expect(layoutDialog.locator(".ai-slot-box").first()).toBeVisible();
    const backgroundDataUrl = await page.evaluate(() => {
      const canvas = document.createElement("canvas");
      canvas.width = 620;
      canvas.height = 877;
      const ctx = canvas.getContext("2d")!;
      ctx.fillStyle = "#ffffff";
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      ctx.fillStyle = "#d6e3ef";
      ctx.fillRect(55, 123, 527, 438);
      return canvas.toDataURL("image/png");
    });
    await layoutDialog.getByPlaceholder(/Official template name|اسم القالب/i).fill("QA tinted layout");
    await layoutDialog.locator('input[type="file"]').setInputFiles({
      name: "qa-layout.png", mimeType: "image/png", buffer: Buffer.from(backgroundDataUrl.split(",")[1], "base64"),
    });
    await layoutDialog.getByRole("button", { name: /Upload Template|رفع وإضافة القالب/i }).click();
    await expect(layoutDialog.locator(".ai-slot-bg")).toHaveAttribute("alt", "QA tinted layout");
    const [detected] = await Promise.all([
      page.waitForResponse(response => response.request().method() === "POST" && response.url().endsWith("/detect-slots")),
      layoutDialog.getByRole("button", { name: /Auto-Detect|كشف الخانات/i }).click(),
    ]);
    expect(detected.ok()).toBeTruthy();
    expect((await detected.json()).slots.length).toBeGreaterThan(0);
    await expect(layoutDialog.getByLabel(/Mask Color|لون القناع/i)).toHaveValue("#d6e3ef");
    expect(Number(await layoutDialog.getByLabel("X %", { exact: true }).inputValue())).toBeGreaterThan(7);
    await layoutDialog.getByLabel("X %", { exact: true }).fill("10.5");
    await expect(layoutDialog.locator(".ai-slot-box").first()).toBeVisible();
    await page.screenshot({ path: testInfo.outputPath("03-layout-visual-slot-editor.png") });

    const [saved] = await Promise.all([
      page.waitForResponse(response => response.request().method() === "PUT" && /\/layouts\/templates\/[^/]+$/.test(response.url())),
      layoutDialog.getByRole("button", { name: /Save Slots|حفظ الإحداثيات/i }).click(),
    ]);
    expect(saved.ok()).toBeTruthy();
    expect(JSON.parse((await saved.json()).slotsJson).find((slot: { key: string }) => slot.key === "map"))
      .toMatchObject({ xPct: 10.5, maskBackgroundColor: "#d6e3ef" });
    await layoutDialog.getByLabel(/Close|إغلاق/i).click();

    // 7. OR Portfolio Studio: Health Bands + What-If + Scenario A vs B Compare + Why Selected? + Adopt + Sync
    await page.getByRole("tab", { name: /OR Portfolio|تحسين المحفظة/i }).click();
    await expect(page.locator(".ai-band-grid")).toBeVisible({ timeout: 20_000 });

    // Overlay Health Bands on Map
    await page.getByRole("button", { name: /Overlay Health|عرض ألوان الصحة/i }).click();

    // Run Scenario A Optimization (HiGHS MILP)
    const runOrBtn = page.getByRole("button", { name: /Run Optimization|تشغيل المحسن/i });
    await runOrBtn.click();
    await expect(page.locator(".ai-or-result")).toBeVisible({ timeout: 30_000 });
    await expect(page.locator(".ai-or-meta-bar")).toContainText(/HIGHS/i);

    // Run Scenario B Optimization with different sliders
    await page.locator(".ai-slider-grid input[type='range']").nth(3).fill("6");
    await runOrBtn.click();
    await expect(page.locator(".ai-or-compare-bar")).toBeVisible({ timeout: 30_000 });

    // Compare A vs B & expand Why Selected?
    await page.getByRole("button", { name: /Compare A vs B|مقارنة الفروق/i }).click();
    await expect(page.locator(".ai-compare-box")).toBeVisible({ timeout: 15_000 });

    await page.locator(".ai-why-btn").first().click();
    await expect(page.locator(".ai-why-text").first()).toBeVisible();
    await page.screenshot({ path: testInfo.outputPath("04-or-studio-compare.png"), fullPage: true });

    // Board can adopt a feasible plan, while global sync is restricted to administrators.
    const adoption = page.waitForResponse(response => response.request().method() === "POST" && /\/or\/portfolio-plan\/[^/]+\/adopt$/.test(response.url()));
    await page.getByRole("button", { name: /Adopt Plan|اعتماد الخطة/i }).click();
    const adopted = await adoption;
    expect(adopted.ok()).toBeTruthy();
    expect((await adopted.json()).followupsCreated).toBeGreaterThan(0);
    await expect(page.getByRole("button", { name: /Sync with Live|مزامنة تلقائية/i })).toHaveCount(0);

    // Confirm archive from the chat workspace.
    await page.getByRole("tab", { name: /AI Analyst|المساعد الذكي/i }).click();
    const sideRow = page.locator(".ai-session-row").first();
    await sideRow.hover();
    const [archived] = await Promise.all([
      page.waitForResponse(response => response.request().method() === "PATCH" && /\/assistant\/sessions\/[^/]+$/.test(response.url())),
      sideRow.getByTitle(/Archive|أرشفة/).click(),
    ]);
    expect(archived.ok()).toBeTruthy();
  });
});
