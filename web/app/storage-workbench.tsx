"use client";

import { useState, type FormEvent } from "react";
import { sessionPost } from "./lib/session-client";
import { useOfficeRead } from "./office/data";
import { usePreferences } from "./preferences";

type CopyIssue = { documentId: string; versionNo: number; rootId: string; relativePath: string;
  status: string; attempts: number; lastError: string | null };

export default function StorageWorkbench() {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const issues = useOfficeRead<CopyIssue[]>("storage/copy-issues");
  const [root, setRoot] = useState("local-development");
  const [estimate, setEstimate] = useState<{ versions: number; bytes: number }>();
  const [status, setStatus] = useState("");
  const [busy, setBusy] = useState(false);

  async function legacy(enqueue: boolean) {
    const rootId = root.trim();
    if (!rootId || (enqueue && !window.confirm(ar ? "تضيف دفعة نسخ من المستندات القديمة؟" : "Queue a batch of legacy copies?"))) return;
    setBusy(true);
    try {
      const response = enqueue ? await sessionPost("storage/legacy-backfill", { rootId, confirm: true })
        : await fetch("/api/v1/storage/legacy-backfill?" + new URLSearchParams({ rootId }), { cache: "no-store" });
      if (!response.ok) throw new Error();
      const body = await response.json();
      if (enqueue) {
        setEstimate(undefined);
        setStatus(ar ? `اتضاف ${body.enqueued} إصدار للطابور.` : `Queued ${body.enqueued} versions.`);
      } else setEstimate(body);
    } catch {
      setStatus(ar ? "تعذّر تنفيذ الطلب." : "Could not complete the request.");
    } finally { setBusy(false); }
  }

  async function retry(event: FormEvent<HTMLFormElement>, row: CopyIssue) {
    event.preventDefault();
    const reason = new FormData(event.currentTarget).get("reason");
    setBusy(true);
    try {
      const result = await sessionPost("storage/copies/" + row.documentId + "/" + row.versionNo + "/retry",
        { rootId: row.rootId, reason });
      if (!result.ok) throw new Error();
      issues.retry();
      setStatus(ar ? "اتضاف نفس الإصدار لإعادة المحاولة." : "The same version was queued for retry.");
    } catch {
      setStatus(ar ? "النسخة غير متاحة لإعادة المحاولة." : "The copy is unavailable for retry.");
    } finally { setBusy(false); }
  }

  return <section className="import-panel" style={{ display: "grid", gap: "10px", alignItems: "start" }}>
    <h2>{ar ? "نسخ التخزين" : "Storage copies"}</h2>
    {status && <p role="status">{status}</p>}
    <div><button type="button" className="ui-button secondary" onClick={issues.retry}>{ar ? "تحديث" : "Refresh"}</button></div>
    {!issues.data?.length && <p className="import-muted">{ar ? "لا توجد أعطال نسخ معروضة." : "No copy issues are listed."}</p>}
    <ul className="office-versions">{issues.data?.map(row => <li key={row.documentId + row.versionNo + row.rootId}>
      <strong><bdi>{row.rootId} · {row.relativePath}</bdi></strong>
      <p><bdi>{row.status} · {row.attempts} · {row.lastError}</bdi></p>
      <form className="ui-form" onSubmit={event => void retry(event,row)}>
        <label>{ar ? "سبب إعادة المحاولة" : "Retry reason"} <input name="reason" required maxLength={1000} /></label>
        <button className="ui-button secondary" disabled={busy}>{ar ? "إعادة المحاولة" : "Retry"}</button>
      </form>
    </li>)}</ul>
    <h2 style={{ marginTop: "8px" }}>{ar ? "نسخ المستندات القديمة" : "Legacy document copy"}</h2>
    <div className="ui-form" style={{ maxInlineSize: "380px" }}>
      <label>{ar ? "معرّف الوجهة" : "Destination ID"} <input value={root} maxLength={63}
        onChange={event => { setRoot(event.target.value); setEstimate(undefined); }} /></label>
      <div><button type="button" className="ui-button secondary" disabled={busy} onClick={() => void legacy(false)}>
        {ar ? "احسب عدد الإصدارات وحجمها" : "Estimate versions and size"}</button></div>
    </div>
    {estimate && <>
      <p><bdi>{estimate.versions}</bdi> {ar ? "إصدار" : "versions"} · <bdi>{estimate.bytes}</bdi> {ar ? "بايت" : "bytes"}</p>
      <button type="button" className="ui-button primary" disabled={busy || estimate.versions===0} onClick={() => void legacy(true)}>
        {ar ? "ابدأ دفعة النسخ" : "Queue copy batch"}</button>
    </>}
  </section>;
}
