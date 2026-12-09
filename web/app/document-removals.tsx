"use client";

import { useState } from "react";
import { sessionPost } from "./lib/session-client";
import { useOfficeRead } from "./office/data";
import { usePreferences } from "./preferences";

type Request = {
  removalId: string; title: string; versionNo: number | null; requestedBy: string; requestReason: string;
  decision: string | null; decisionReason: string | null; restored: boolean; externalStatus: string;
};

export default function DocumentRemovals() {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const removals = useOfficeRead<Request[]>("document-removals/queue");
  const [notice, setNotice] = useState("");
  const [pending, setPending] = useState<string>();

  async function decide(id: string, mode: "approve" | "reject" | "restore") {
    const reason = window.prompt(ar ? "سبب القرار" : "Decision reason")?.trim();
    if (!reason) return;
    setPending(id);
    try {
      const response = await sessionPost("document-removals/" + id + (mode === "restore" ? "/restore" : "/decision"),
        { reason, approve: mode === "approve" });
      setNotice(response.ok ? (ar ? "اتحفظ القرار." : "Decision saved.")
        : (ar ? "القرار غير متاح أو الإصدار اتغيّر." : "The decision is unavailable or the source version changed."));
      removals.retry();
    } catch {
      setNotice(ar ? "تعذّر حفظ القرار." : "Could not save the decision.");
    } finally {
      setPending(undefined);
    }
  }

  return <section className="import-panel" style={{ display: "grid", gap: "10px", marginBottom: "18px" }}>
    <h2>{ar ? "إزالة المستندات ومصادر CAD" : "Document and CAD removal"}</h2>
    <p role="status">{notice}</p>
    {removals.data?.length === 0 && <p>{ar ? "لا توجد طلبات في نطاقك." : "There are no requests in your scope."}</p>}
    <ul className="office-versions">{removals.data?.map(item => <li key={item.removalId}>
      <strong><bdi>{item.title}</bdi>{item.versionNo ? " · v" + item.versionNo : ar ? " · كل الإصدارات" : " · All versions"}</strong>
      <p><bdi>{item.requestedBy}</bdi> · <bdi>{item.requestReason}</bdi></p>
      <p>{item.restored ? (ar ? "مستعاد" : "Restored") : item.decision === "Approved"
        ? (ar ? "مؤرشف داخل التطبيق" : "Archived in the application") : item.decision === "Rejected"
          ? (ar ? "مرفوض" : "Rejected") : (ar ? "بانتظار قرار الإدارة" : "Awaiting admin decision")}</p>
      {item.decisionReason && <p dir="auto">{item.decisionReason}</p>}
      {item.externalStatus === "RestrictionPending" && <p role="status">
        {ar ? "تقييد النسخة الخارجية معلّق." : "External access restriction is pending."}</p>}
      {!item.decision && <>
        <button className="ui-button secondary" disabled={Boolean(pending)} type="button"
          onClick={() => void decide(item.removalId,"approve")}>{ar ? "اعتماد الإزالة" : "Approve removal"}</button>
        <button className="ui-button secondary" disabled={Boolean(pending)} type="button"
          onClick={() => void decide(item.removalId,"reject")}>{ar ? "رفض الإزالة" : "Reject removal"}</button>
      </>}
      {item.decision === "Approved" && !item.restored && <button className="ui-button secondary" disabled={Boolean(pending)}
        type="button" onClick={() => void decide(item.removalId,"restore")}>{ar ? "استعادة" : "Restore"}</button>}
    </li>)}</ul>
  </section>;
}
