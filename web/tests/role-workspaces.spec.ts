import { readFileSync } from "node:fs";
import { join } from "node:path";
import { test, expect, type Page } from "@playwright/test";

const folder = process.env.HAYYIZ_AUTH_BROWSER_FIXTURES;
test.skip(!folder, "Run the Stage 12 verifier with its disposable browser credentials.");

async function login(page: Page, user: string, role: string) {
  const rows = readFileSync(join(folder!, "demo-logins.txt"), "utf8").split(/\r?\n/);
  const password = rows.find(line => line.startsWith(user + "\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing disposable fixture.");
  await page.goto("/sign-in");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL("/workspace/" + role);
}

async function mapShare(page: Page) {
  return page.locator(".workspace-split").evaluate(element => {
    const map = element.querySelector("#map-pane")!;
    const detail = element.querySelector(".detail-pane")!;
    const mapWidth = map.getBoundingClientRect().width;
    return mapWidth / (mapWidth + detail.getBoundingClientRect().width);
  });
}

test("defaults to English and dark, and persists the two settings independently", async ({ page }) => {
  await page.goto("/sign-in");
  const html = page.locator("html");
  await expect(html).toHaveAttribute("lang", "en");
  await expect(html).toHaveAttribute("dir", "ltr");
  await expect(html).toHaveAttribute("data-theme", "dark");
  await page.getByRole("button", { name: "Switch to Arabic" }).click();
  await expect(page.getByRole("heading", { name: "سجّل الدخول إلى حيّز" })).toBeVisible();
  await expect(html).toHaveAttribute("data-theme", "dark");
  await page.getByRole("button", { name: "التبديل إلى الوضع الفاتح" }).click();
  await page.reload();
  await expect(html).toHaveAttribute("lang", "ar");
  await expect(html).toHaveAttribute("dir", "rtl");
  await expect(html).toHaveAttribute("data-theme", "light");
  await page.getByRole("button", { name: "التبديل إلى الإنجليزية" }).click();
  await page.reload();
  await expect(html).toHaveAttribute("dir", "ltr");
  await expect(html).toHaveAttribute("data-theme", "light");
});

for (const [user, role, heading, section, share] of [
  ["editor01", "editor", "Editor workspace", "Parcel details", 70],
  ["clerk01", "office", "Office workspace", "Parcel details", 30],
  ["reviewer01", "review", "Review workspace", "Review queue", 30],
  ["sysadmin01", "admin", "Administration", "Accounts", 30],
] as const) {
  test(user + " enters the scoped workspace with its default split", async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await login(page, user, role);
    await expect(page.getByRole("heading", { name: heading, exact: true })).toBeVisible();
    await expect(page.getByRole("heading", { name: section, exact: true })).toBeVisible();
    await expect(page.getByRole("separator", { name: "Map pane width" })).toHaveAttribute("aria-valuenow", String(share));
    expect(Math.abs(await mapShare(page) - share / 100)).toBeLessThan(.03);
    if (role === "office") {
      await page.goto("/workspace/admin");
      await expect(page).toHaveURL("/workspace/office");
      await expect(page.getByRole("heading", { name: "Accounts", exact: true })).toHaveCount(0);
    }
    if (role === "review") {
      await page.getByRole("button", { name: "Expand map" }).click();
      await expect(page.getByRole("separator")).toHaveAttribute("aria-valuenow", "75");
      await page.getByRole("button", { name: "Expand map" }).click();
      await expect(page.getByRole("separator")).toHaveAttribute("aria-valuenow", "30");
    }
  });
}

test("supports persistent mouse and keyboard sizing and a stable map in RTL", async ({ page }) => {
  await login(page, "editor01", "editor");
  const splitter = page.getByRole("separator", { name: "Map pane width" });
  await splitter.focus();
  await page.keyboard.press("ArrowLeft");
  await expect(splitter).toHaveAttribute("aria-valuenow", "65");
  const bounds = await splitter.boundingBox();
  expect(bounds).not.toBeNull();
  const x = bounds!.x + bounds!.width / 2;
  const y = bounds!.y + 40;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x - 70, y, { steps: 5 });
  await page.mouse.up();
  const saved = Number(await splitter.getAttribute("aria-valuenow"));
  expect(saved).toBeLessThan(65);
  await page.reload();
  await expect(splitter).toHaveAttribute("aria-valuenow", String(saved));
  const map = page.getByRole("region", { name: "Workspace map" });
  await expect(map.locator("canvas").first()).toBeVisible();
  const before = await map.locator(".map-surface").getAttribute("dir");
  await page.getByRole("button", { name: "Switch to Arabic" }).click();
  await expect(page.locator("html")).toHaveAttribute("dir", "rtl");
  await expect(page.locator(".map-surface")).toHaveAttribute("dir", before!);
  await expect(page.getByRole("separator", { name: "عرض لوحة الخريطة" })).toHaveAttribute("aria-valuenow", String(saved));
});

test("follows each input and saved value's direction independently of the workspace", async ({ page, context }) => {
  await context.grantPermissions(["clipboard-read", "clipboard-write"]);
  await login(page, "editor01", "editor");
  await page.getByLabel("Find a feature").fill("MU 20");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await page.locator(".editor-results").getByRole("button", { name: "MU 20", exact: true }).click();
  const field = page.getByRole("textbox", { name: "Project name" });
  const samples = [["District A تعديل MU 20", "rtl"], ["قطعة MU 20", "rtl"], ["MU 20 West", "ltr"]] as const;
  for (const [value, direction] of samples) {
    await field.fill("");
    await page.evaluate(text => navigator.clipboard.writeText(text), value);
    await field.press("Control+V");
    await expect(field).toHaveValue(value);
    await expect(field).toHaveAttribute("dir", direction);
    await page.getByRole("button", { name: "Preview edit" }).click();
    await page.getByRole("button", { name: "Save draft" }).click();
    await expect(page.getByText("Draft saved", { exact: true })).toBeVisible();
    const saved = page.locator(".saved-value bdi");
    await expect(saved).toHaveText(value);
    await expect(saved).toHaveAttribute("dir", direction);
  }
  await field.evaluate((element: HTMLTextAreaElement) => { element.focus(); element.setSelectionRange(2, 2); });
  await page.keyboard.insertText("Z");
  await expect(field).toHaveValue("MUZ 20 West");
  expect(await field.evaluate((element: HTMLTextAreaElement) => element.selectionStart)).toBe(3);
  const leave = page.waitForEvent("dialog");
  const navigation = page.getByRole("link", { name: "Messages", exact: true }).click();
  const confirmation = await leave;
  expect(confirmation.message()).toContain("without saving");
  await confirmation.dismiss();
  await navigation;
  expect(page.url()).toContain("/workspace/editor");
  const unload = page.waitForEvent("dialog");
  const reload = page.reload();
  await (await unload).accept();
  await reload;
  await expect(page.locator(".saved-value bdi")).toHaveText("MU 20 West");
  await page.getByRole("button", { name: "Switch to Arabic" }).click();
  await expect(page.getByRole("textbox", { name: "اسم المشروع" })).toHaveAttribute("dir", "ltr");
  await expect(page.locator(".editor-table td bdi").filter({ hasText: "District A قطعة MU 20" })).toHaveAttribute("dir", "rtl");
});

test("shows the approved, CAD, proposed and snap styles in both themes", async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await login(page, "editor01", "editor");
  await page.getByRole("button", { name: "Map style preview" }).click();
  const map = page.getByRole("region", { name: "Workspace map" });
  const canvas = map.locator("canvas").first();
  await expect(canvas).toBeVisible();
  const palettes = [
    ["editor-dark.png", [[112,192,165], [180,174,255], [245,195,121], [245,243,226]]],
    ["editor-light.png", [[33,107,84], [92,65,169], [150,62,14], [250,255,250]]],
  ] as const;
  for (const [file, palette] of palettes) {
    await expect.poll(() => map.locator("canvas").evaluateAll((elements, colors) => {
      const matched = new Set<number>();
      for (const element of elements as HTMLCanvasElement[]) {
        const pixels = element.getContext("2d")?.getImageData(0, 0, element.width, element.height).data;
        if (!pixels) continue;
        for (let i = 0; i < pixels.length; i += 4) {
          if (pixels[i + 3] < 220) continue;
          for (const [index, rgb] of colors.entries()) {
            if (Math.abs(rgb[0] - pixels[i]) <= 3 && Math.abs(rgb[1] - pixels[i+1]) <= 3
              && Math.abs(rgb[2] - pixels[i+2]) <= 3) matched.add(index);
          }
          if (matched.size === colors.length) return matched.size;
        }
      }
      return matched.size;
    }, palette)).toBe(4);
    await page.screenshot({ path: testInfo.outputPath(file) });
    if (file === "editor-dark.png") {
      await page.getByRole("button", { name: "Switch to light mode" }).click();
      await page.reload();
      await expect(page.locator("html")).toHaveAttribute("data-theme", "light");
      await page.getByRole("button", { name: "Map style preview" }).click();
    }
  }
});

test("mobile drawers support Arabic, keyboard dismiss and focus return without horizontal scrolling", async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await login(page, "clerk01", "office");
  await page.getByRole("button", { name: "Switch to Arabic" }).click();
  const details = page.getByRole("button", { name: "التفاصيل", exact: true });
  await details.focus();
  await page.keyboard.press("Enter");
  const drawer = page.getByRole("dialog", { name: "التفاصيل" });
  await expect(drawer).toBeVisible();
  await expect(drawer.getByRole("heading", { name: "تفاصيل القطعة" })).toBeVisible();
  await page.screenshot({ path: testInfo.outputPath("mobile-arabic-drawer.png") });
  await page.keyboard.press("Escape");
  await expect(drawer).toBeHidden();
  await expect(details).toBeFocused();
  await page.getByRole("button", { name: "فتح التنقل" }).click();
  await expect(page.getByRole("dialog", { name: "مساحة العمل" })).toBeVisible();
  await page.keyboard.press("Escape");
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
});
