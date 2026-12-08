import { readFileSync } from "node:fs";
import { join } from "node:path";
import { expect, test, type Browser, type Page } from "@playwright/test";

const fixture = process.env.ACUD_AUTH_BROWSER_FIXTURES;
const disposable = process.env.ACUD_STAGE18_DISPOSABLE === "1";
test.skip(!fixture, "Supply local browser fixture credentials.");
test.setTimeout(130_000);

async function signIn(browser: Browser, user: string) {
  const context = await browser.newContext();
  const page = await context.newPage();
  page.setDefaultTimeout(15000);
  const password = readFileSync(join(fixture!, "demo-logins.txt"), "utf8").split(/\r?\n/)
    .find(row => row.startsWith(user + "\t"))?.split("\t")[1];
  if (!password) throw new Error("Missing demo account.");
  await page.goto("/sign-in");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL(/\/workspace\//);
  await page.getByRole("navigation", { name: "Workspace" }).getByRole("link", { name: "Messages" }).click();
  await expect(page).toHaveURL("/workspace/messages");
  await expect(page.getByRole("status").filter({ hasText: /^Connected$/ })).toBeVisible({ timeout: 20000 });
  return page;
}

async function select(page: Page, user: string) {
  const directory = page.locator(".chat-directory");
  await directory.locator("summary").click();
  await directory.getByRole("searchbox").fill(user);
  await directory.getByRole("button", { name: user, exact: true }).click();
}

async function send(page: Page) {
  const pending = page.waitForResponse(response => response.url().endsWith("/chat/messages") && response.request().method() === "POST");
  await page.getByRole("button", { name: "Send message", exact: true }).click();
  const response = await pending;
  expect(response.status()).toBe(201);
  return response;
}

async function csrf(page: Page) {
  return (await (await page.request.get("/api/v1/auth/csrf")).json()).token;
}

test("syncs Arabic messages, files and replies, recovers from disconnect and isolates conversations", async ({ browser }, testInfo) => {
  test.skip(!disposable, "Run message writes only against disposable data.");
  const sender = await signIn(browser, "clerk01");
  const receiver = await signIn(browser, "editor01");
  const outsider = await signIn(browser, "clerk02");
  await select(sender, "editor01");
  const arabic = "مرحبًا، مرفق اختبار حدود القطعة";
  const pdf = readFileSync(join(__dirname, "..", "..", "src", "ACUD.Seed", "Samples", "allocation.pdf"));
  await sender.getByRole("textbox", { name: "Message", exact: true }).fill(arabic);
  await sender.getByLabel("Attachments", { exact: true }).setInputFiles({ name: "مستند الاختبار.pdf", mimeType: "application/pdf", buffer: pdf });
  const response = await send(sender);
  const sent = await response.json();
  const [person] = await (await sender.request.get("/api/v1/chat/people?q=editor01")).json();
  const recipientId = person.userId;
  const clientMessageId = sent.clientMessageId;
  expect(clientMessageId).toBeTruthy();
  expect(recipientId).toBeTruthy();
  const receiverInbox = receiver.getByRole("complementary", { name: "Inbox", exact: true });
  await expect(receiverInbox.getByRole("button", { name: /clerk01.*unread/ })).toBeVisible({ timeout: 8000 });
  await receiverInbox.getByRole("button", { name: /clerk01.*unread/ }).click();
  const message = receiver.locator(".chat-history li").filter({ hasText: arabic });
  await expect(message.locator("p")).toHaveAttribute("dir", "auto");
  const download = await message.getByRole("link", { name: "مستند الاختبار.pdf" }).getAttribute("href");
  const attachment = await receiver.request.get(download!);
  expect(attachment.status()).toBe(200);
  expect(attachment.headers()["content-disposition"]).toContain("attachment");
  expect(await attachment.body()).toEqual(pdf);
  expect((await outsider.request.get(download!)).status()).toBe(404);
  expect((await outsider.request.get("/api/v1/chat/conversations/" + sent.conversationId)).status()).toBe(404);
  await expect(outsider.getByText(arabic, { exact: true })).toHaveCount(0);

  await message.getByRole("button", { name: "Reply", exact: true }).click();
  await receiver.getByRole("textbox", { name: "Message", exact: true }).fill("تم الاستلام");
  await send(receiver);
  await expect(sender.locator(".chat-history li").filter({ hasText: "تم الاستلام" }).locator("blockquote")).toHaveText(arabic);

  await receiver.context().setOffline(true);
  await expect(receiver.getByRole("status").filter({ hasText: /^Reconnecting$/ })).toBeVisible();
  await sender.getByRole("textbox", { name: "Message", exact: true }).fill("رسالة أثناء الانقطاع");
  await send(sender);
  await receiver.context().setOffline(false);
  await expect(receiver.getByRole("status").filter({ hasText: /^Connected$/ })).toBeVisible({ timeout: 25000 });
  await expect(receiver.locator(".chat-history").getByText("رسالة أثناء الانقطاع", { exact: true })).toBeVisible({ timeout: 25000 });

  const submit = async (body: string) => sender.request.post("/api/v1/chat/messages", {
    headers: { "X-CSRF-Token": await csrf(sender) },
    multipart: { recipientId: recipientId!, clientMessageId: clientMessageId!, body,
      files: { name: "مستند الاختبار.pdf", mimeType: "application/pdf", buffer: pdf } },
  });
  const retry = await submit(arabic);
  expect(retry.status(), await retry.text()).toBe(200);
  expect((await retry.json()).messageId).toBe(sent.messageId);
  expect((await submit(arabic + " تعديل")).status()).toBe(409);
  const history = await (await sender.request.get("/api/v1/chat/conversations/" + sent.conversationId)).json();
  expect(history.filter((item: { messageId: string }) => item.messageId === sent.messageId)).toHaveLength(1);
  await receiver.screenshot({ path: testInfo.outputPath("chat-inbox.png") });
  await Promise.all([sender, receiver, outsider].map(page => page.context().close()));
});

test("opening a shared parcel document reapplies original feature permissions", async ({ browser }) => {
  test.skip(!disposable, "Run message writes only against disposable data.");
  const sender = await signIn(browser, "clerk01");
  const receiver = await signIn(browser, "clerk02");
  const { items } = await (await sender.request.get("/api/v1/features/search?q=MU%2020")).json();
  const featureId = items.find((item: { label: string }) => item.label === "MU 20").featureId;
  const [doc] = await (await sender.request.get("/api/v1/features/" + featureId + "/documents")).json();
  const documentId = doc.documentId;
  const versionNo = doc.versionNo;
  await sender.goto("/workspace/messages?" + new URLSearchParams({ featureId, documentId, versionNo: String(versionNo) }));
  await select(sender, "clerk02");
  await expect(sender.getByRole("button", { name: "Remove document link", exact: true })).toBeVisible();
  const sent = await (await send(sender)).json();
  const path = "/api/v1/chat/messages/" + sent.messageId + "/feature-document";
  expect((await sender.request.get(path)).status()).toBe(200);
  const inbox = receiver.getByRole("complementary", { name: "Inbox", exact: true });
  await inbox.getByRole("button", { name: /clerk01/ }).click();
  await expect(receiver.getByRole("link", { name: "Linked parcel document" })).toHaveAttribute("href", path);
  expect((await receiver.request.get(path)).status()).toBe(404);
  expect((await receiver.request.get("/api/v1/features/" + featureId + "/documents/" + documentId + "/versions/" + versionNo + "/download")).status()).toBe(404);
  await Promise.all([sender, receiver].map(page => page.context().close()));
});

test("opens the inbox and active employee directory without writing messages", async ({ browser }) => {
  const page = await signIn(browser, "clerk01");
  await expect(page.getByRole("heading", { name: "Inbox", exact: true })).toBeVisible();
  const directory = page.locator(".chat-directory");
  await directory.locator("summary").click();
  await directory.getByRole("searchbox").fill("editor01");
  await expect(directory.getByRole("button", { name: "editor01", exact: true })).toBeVisible();
  await page.context().close();
});
