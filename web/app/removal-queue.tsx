"use client";

import { useState } from "react";
import { sessionPost } from "./lib/session-client";
import { useOfficeRead } from "./office/data";
import { usePreferences } from "./preferences";

type Removal = { requestId: string; requestedBy: string; technicalApproved: boolean; decision: string | null;
  decisionReason: string | null; archived: boolean; restored: boolean };

export default function RemovalQueue() {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const rows = useOfficeRead<Removal[]>("admin/removals");
  const [selected, setSelected] = useState("");
  const [reason, setReason] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);

  async function decide(id: string, mode: "approve" | "reject" | "restore") {
    setBusy(true);
    try {
      const response = await sessionPost("admin/removals/" + id + (mode === "restore" ? "/restore" : "/decision"),
        { reason, approve: mode === "approve" });
      if (!response.ok) throw new Error();
      setReason("");
      setNotice(ar ? "تم حفظ القرار." : "Decision saved.");
      rows.retry();
    } catch {
      setNotice(ar ? "تعذّر حفظ القرار. راجع الطلب والإصدار." : "Could not save. Recheck the request and version.");
    } finally { setBusy(false); }
  }

  return <div className="office-panel">
    <h1>{ar ? "طلبات الإزالة" : "Removal requests"}</h1>
    <p role="status">{notice}</p>
    {rows.data?.length === 0 && <p>{ar ? "لا توجد طلبات إزالة في نطاقك." : "No removal requests in your scope."}</p>}
    <ul className="office-versions">{rows.data?.map(row => <li key={row.requestId}>
      <strong><bdi>{row.requestedBy} · {row.requestId}</bdi></strong>
      <p>{row.technicalApproved ? (ar ? "تمت المراجعة الفنية" : "Technical approval recorded")
        : (ar ? "تنتظر المراجعة الفنية" : "Awaiting technical review")}</p>
      <p>{row.restored ? (ar ? "مستعاد" : "Restored") : row.archived ? (ar ? "مؤرشف" : "Archived")
        : row.decision === "Approved" ? (ar ? "مصرّح بالإزالة" : "Removal approved")
          : row.decision === "Rejected" ? (ar ? "مرفوض" : "Rejected") : (ar ? "بانتظار قرار الإدارة" : "Awaiting admin decision")}</p>
      {row.decisionReason && <p dir="auto">{row.decisionReason}</p>}
      {selected !== row.requestId ? <button type="button" className="ui-button secondary"
        onClick={() => { setSelected(row.requestId); setReason(""); }}>{ar ? "فتح القرار" : "Open decision"}</button> : <fieldset>
        <label>{ar ? "السبب" : "Reason"} <textarea value={reason} maxLength={2000} onChange={event => setReason(event.target.value)} /></label>
        {!row.decision && <>
          <button type="button" className="ui-button secondary" disabled={busy || !reason.trim()}
            onClick={() => void decide(row.requestId, "approve")}>{ar ? "اعتماد الإزالة" : "Approve removal"}</button>
          <button type="button" className="ui-button secondary" disabled={busy || !reason.trim()}
            onClick={() => void decide(row.requestId, "reject")}>{ar ? "رفض الإزالة" : "Reject removal"}</button>
        </>}
        {row.archived && !row.restored && <button type="button" className="ui-button secondary" disabled={busy || !reason.trim()}
          onClick={() => void decide(row.requestId, "restore")}>{ar ? "استعادة" : "Restore"}</button>}
      </fieldset>}
    </li>)}</ul>
  </div>;
}
