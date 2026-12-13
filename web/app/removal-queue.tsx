"use client";

import { useState } from "react";
import { toast } from "sonner";
import { Icon } from "./icons";
import { sessionPost } from "./lib/session-client";
import { OfficeDialog } from "./office/dialog";
import { useOfficeRead } from "./office/data";
import { usePreferences } from "./preferences";

type FeatureRemoval = {
  removalId: string;
  featureId: string;
  parcelLabel: string;
  layerId: string;
  scopeId: string | null;
  requestedBy: string;
  requestedById: string;
  requestedAt: string;
  reason: string;
  status: "pending" | "approved" | "rejected";
  decisionReason: string | null;
  decidedAt: string | null;
};

type Removal = {
  requestId: string;
  requestedBy: string;
  technicalApproved: boolean;
  decision: string | null;
  decisionReason: string | null;
  archived: boolean;
  restored: boolean;
};

type ArchivedParcel = {
  requestId: string; featureId: string; parcelCode: string; district: string | null; areaSqM: number | null;
  archivedAt: string; reason: string; restoredAt: string | null; restoreReason: string | null;
};

export default function RemovalQueue() {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const featureRequests = useOfficeRead<FeatureRemoval[]>("admin/removals/feature-requests");
  const rows = useOfficeRead<Removal[]>("admin/removals");
  const [tab, setTab] = useState<"pending" | "archived" | "history">("pending");
  const parcels = useOfficeRead<ArchivedParcel[]>(tab === "pending" ? null : "admin/removals/parcels?restored=" + (tab === "history"));
  const [restoreTarget, setRestoreTarget] = useState<ArchivedParcel>();
  const [restoreNote, setRestoreNote] = useState("");
  const directRows = featureRequests.data?.filter(row => tab === "pending" ? row.status === "pending" : row.status === "rejected");
  const governedRows = rows.data?.filter(row => tab === "pending" ? !row.archived && row.decision !== "Rejected"
    : row.archived || row.decision === "Rejected");
  const date = new Intl.DateTimeFormat(ar ? "ar-EG" : "en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "Africa/Cairo" });
  const number = new Intl.NumberFormat(ar ? "ar-EG" : "en", { maximumFractionDigits: 2 });
  const [selectedFeatureReq, setSelectedFeatureReq] = useState("");
  const [featureReason, setFeatureReason] = useState("");
  const [selected, setSelected] = useState("");
  const [reason, setReason] = useState("");
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);

  async function decideFeature(id: string, approve: boolean) {
    if (!featureReason.trim() || busy) return;
    setBusy(true);
    try {
      const response = await sessionPost("admin/removals/feature-requests/" + id + "/decision", {
        approve,
        reason: featureReason.trim(),
      });
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        throw new Error(problem?.title ?? "");
      }
      setFeatureReason("");
      setSelectedFeatureReq("");
      const okMsg = approve
        ? (ar ? "تم اعتماد الحذف وأرشفة القطعة." : "Parcel removal approved and archived.")
        : (ar ? "تم رفض طلب الحذف." : "Parcel removal request rejected.");
      setNotice(okMsg);
      toast.success(okMsg);
      featureRequests.retry();
      window.dispatchEvent(new Event("acud:work-updated"));
    } catch (err) {
      const msg = err instanceof Error && err.message
        ? err.message
        : (ar ? "تعذّر حفظ القرار. راجع الطلب والإصدار." : "Could not save decision. Check request status.");
      setNotice(msg);
      toast.error(msg);
    } finally {
      setBusy(false);
    }
  }

  async function restore() {
    if (busy || !restoreTarget) return;
    setBusy(true);
    try {
      const response = await sessionPost("admin/removals/" + restoreTarget.requestId + "/restore", {
        reason: restoreNote.trim() || (ar ? "استرجاع القطعة بواسطة مسؤول النظام." : "Parcel restored by an administrator."),
      });
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        throw new Error(problem?.title || (ar ? "تعذّر استرجاع القطعة." : "Could not restore the parcel."));
      }
      setRestoreTarget(undefined);
      parcels.retry();
      rows.retry();
      featureRequests.retry();
      const message = ar ? "تم استرجاع القطعة وتحديث الخريطة." : "Parcel restored and map updated.";
      setNotice(message);
      toast.success(message);
      window.dispatchEvent(new Event("acud:map-updated"));
    } catch (error) {
      toast.error(error instanceof Error ? error.message : "");
    } finally {
      setBusy(false);
    }
  }

  async function decide(id: string, mode: "approve" | "reject" | "restore") {
    setBusy(true);
    try {
      const response = await sessionPost("admin/removals/" + id + (mode === "restore" ? "/restore" : "/decision"),
        { reason, approve: mode === "approve" });
      if (!response.ok) throw new Error();
      setReason("");
      const okMsg = ar ? "تم حفظ القرار." : "Decision saved.";
      setNotice(okMsg);
      toast.success(okMsg);
      rows.retry();
      if (mode === "restore") {
        parcels.retry();
        window.dispatchEvent(new Event("acud:map-updated"));
      }
    } catch {
      const errMsg = ar ? "تعذّر حفظ القرار. راجع الطلب والإصدار." : "Could not save. Recheck the request and version.";
      setNotice(errMsg);
      toast.error(errMsg);
    } finally { setBusy(false); }
  }

  return (
    <div style={{ display: "grid", gap: "18px", marginBottom: "24px" }}>
      <div className="office-inline-actions" aria-label={ar ? "عرض طلبات الحذف" : "Removal views"} role="group">
        {(["pending", "archived", "history"] as const).map(view =>
          <button key={view} type="button" className={"ui-button " + (tab === view ? "primary" : "secondary")}
            aria-pressed={tab === view} onClick={() => setTab(view)}>
            {view === "pending" ? (ar ? "طلبات معلقة" : "Pending Requests")
              : view === "archived" ? (ar ? "القطع المؤرشفة" : "Archived Parcels")
              : (ar ? "السجل والمستعاد" : "Restored / History")}
          </button>)}
      </div>
      {notice && <p className="inline-status" role="status">{notice}</p>}
      {tab !== "pending" && <section className="import-panel">
        <h2>{tab === "archived" ? (ar ? "القطع المؤرشفة" : "Archived Parcels") : (ar ? "القطع المستعادة" : "Restored Parcels")}</h2>
        {parcels.pending && <p role="status">{ar ? "جارٍ التحميل…" : "Loading…"}</p>}
        {parcels.error && <p role="alert">{ar ? "تعذّر تحميل سجل القطع." : "Could not load parcel records."}</p>}
        {parcels.data?.length === 0 && <p>{ar ? "لا توجد قطع في هذا العرض." : "No parcels in this view."}</p>}
        <ul className="office-versions">{parcels.data?.map(row => <li key={row.requestId + row.featureId}>
          <div>
            <strong><bdi>{row.parcelCode}</bdi></strong>
            <p><bdi>{row.district ?? "—"}</bdi>{" · "}{row.areaSqM === null ? "—" : number.format(row.areaSqM) + (ar ? " م²" : " m²")}</p>
            <p>{ar ? "تاريخ الأرشفة " : "Archived "}<time dateTime={row.archivedAt}>{date.format(new Date(row.archivedAt))}</time></p>
            <p dir="auto">{row.reason}</p>
            {row.restoredAt && <p>{ar ? "تاريخ الاسترجاع " : "Restored "}<time dateTime={row.restoredAt}>{date.format(new Date(row.restoredAt))}</time>
              {row.restoreReason && <>{" · "}<bdi>{row.restoreReason}</bdi></>}</p>}
          </div>
          {tab === "archived" && <button type="button" className="ui-button primary" onClick={() => {
            setRestoreNote(""); setRestoreTarget(row);
          }}>{ar ? "استرجاع القطعة" : "Restore Parcel"}</button>}
        </li>)}</ul>
      </section>}
      {restoreTarget && <OfficeDialog title={ar ? "استرجاع القطعة" : "Restore Parcel"} locked={busy}
        onClose={() => setRestoreTarget(undefined)}>
        <form className="ui-form" style={{ padding: "16px" }} onSubmit={event => { event.preventDefault(); void restore(); }}>
          <p>{ar ? "تأكيد إعادة القطعة إلى الخريطة" : "Confirm restoring this parcel to the map"}{" · "}<bdi>{restoreTarget.parcelCode}</bdi></p>
          <label>{ar ? "ملاحظة اختيارية" : "Optional note"}<textarea value={restoreNote} maxLength={2000}
            disabled={busy} onChange={event => setRestoreNote(event.target.value)} /></label>
          <button type="submit" className="ui-button primary" disabled={busy}>{ar ? "تأكيد الاسترجاع" : "Confirm Restore"}</button>
        </form>
      </OfficeDialog>}
      {tab !== "archived" && <section className="import-panel" aria-label={ar ? "طلبات حذف القطع" : "Parcel removal requests"}>
        <h1 style={{ fontSize: "clamp(1.25rem, 2vw, 1.65rem)", marginBottom: "8px" }}>
          {ar ? "طلبات حذف القطع (موافقة مسؤول النظام)" : "Parcel Removal Governance Queue"}
        </h1>
        {directRows?.length === 0 && (
          <p className="import-muted">{ar ? "لا توجد طلبات حذف قطع حاليًا." : "No parcel removal requests pending or recorded."}</p>
        )}
        <ul className="office-versions" style={{ borderInlineStart: 0, paddingInlineStart: 0 }}>
          {directRows?.map(row => (
            <li key={row.removalId} style={{ alignItems: "flex-start" }}>
              <div style={{ display: "grid", gap: "4px", flex: 1 }}>
                <div style={{ display: "flex", alignItems: "center", flexWrap: "wrap", gap: "8px" }}>
                  <strong dir="ltr">{row.parcelLabel}</strong>
                  <span className="record-state">{row.status === "pending" ? (ar ? "بانتظار القرار" : "Pending") : row.status === "approved" ? (ar ? "معتمد ومؤرشف" : "Approved & Archived") : (ar ? "مرفوض" : "Rejected")}</span>
                  <span className="technical">{row.requestedBy}</span>
                </div>
                <p dir="auto" style={{ fontSize: "0.88rem" }}>{row.reason}</p>
                {row.decisionReason && (
                  <p dir="auto" className="import-muted">
                    {ar ? "قرار الإدارة: " : "Decision note: "}{row.decisionReason}
                  </p>
                )}
                {row.status === "pending" && (
                  selectedFeatureReq !== row.removalId ? (
                    <div style={{ marginTop: "6px" }}>
                      <button
                        type="button"
                        className="ui-button secondary"
                        onClick={() => { setSelectedFeatureReq(row.removalId); setFeatureReason(""); }}
                      >
                        {ar ? "مراجعة والبت في الحذف" : "Review & Decide"}
                      </button>
                    </div>
                  ) : (
                    <fieldset className="ui-form" style={{ border: "1px solid var(--line)", borderRadius: "8px", padding: "10px", marginTop: "6px" }}>
                      <label>
                        {ar ? "سبب القرار" : "Decision Reason"}
                        <textarea
                          value={featureReason}
                          maxLength={2000}
                          rows={2}
                          onChange={e => setFeatureReason(e.target.value)}
                        />
                      </label>
                      <div className="office-inline-actions">
                        <button
                          type="button"
                          className="ui-button danger-outline"
                          disabled={busy || !featureReason.trim()}
                          onClick={() => void decideFeature(row.removalId, true)}
                        >
                          <Icon name="trash" size={14} />
                          {ar ? "اعتماد الحذف والأرشفة" : "Approve Removal"}
                        </button>
                        <button
                          type="button"
                          className="ui-button secondary"
                          disabled={busy || !featureReason.trim()}
                          onClick={() => void decideFeature(row.removalId, false)}
                        >
                          {ar ? "رفض" : "Reject"}
                        </button>
                        <button
                          type="button"
                          className="ui-button subtle"
                          disabled={busy}
                          onClick={() => setSelectedFeatureReq("")}
                        >
                          {ar ? "إلغاء" : "Cancel"}
                        </button>
                      </div>
                    </fieldset>
                  )
                )}
              </div>
            </li>
          ))}
        </ul>
      </section>}

      {tab !== "archived" && <section className="import-panel" aria-label={ar ? "طلبات الإزالة المقترحة بالخريطة" : "Governed layer removal requests"}>
        <h2>{ar ? "طلبات الإزالة عبر مسودات التحرير" : "Editor Governed Removals"}</h2>
        {governedRows?.length === 0 && (
          <p className="import-muted">{ar ? "لا توجد طلبات إزالة في نطاقك." : "No legacy removal requests in your scope."}</p>
        )}
        <ul className="office-versions">
          {governedRows?.map(row => (
            <li key={row.requestId}>
              <div>
                <strong><bdi>{row.requestedBy} · {row.requestId}</bdi></strong>
                <p>{row.technicalApproved ? (ar ? "تمت المراجعة الفنية" : "Technical approval recorded")
                  : (ar ? "تنتظر المراجعة الفنية" : "Awaiting technical review")}</p>
                <p>{row.restored ? (ar ? "مستعاد" : "Restored") : row.archived ? (ar ? "مؤرشف" : "Archived")
                  : row.decision === "Approved" ? (ar ? "مصرّح بالإزالة" : "Removal approved")
                    : row.decision === "Rejected" ? (ar ? "مرفوض" : "Rejected") : (ar ? "بانتظار قرار الإدارة" : "Awaiting admin decision")}</p>
                {row.decisionReason && <p dir="auto">{row.decisionReason}</p>}
              </div>
              {(tab === "pending" || (row.archived && !row.restored)) && (selected !== row.requestId ? (
                <button
                  type="button"
                  className="ui-button secondary"
                  onClick={() => { setSelected(row.requestId); setReason(""); }}
                >
                  {ar ? "فتح القرار" : "Open decision"}
                </button>
              ) : (
                <fieldset className="ui-form">
                  <label>
                    {ar ? "السبب" : "Reason"}
                    <textarea value={reason} maxLength={2000} onChange={event => setReason(event.target.value)} />
                  </label>
                  <div className="office-inline-actions">
                    {!row.decision && (
                      <>
                        <button
                          type="button"
                          className="ui-button secondary"
                          disabled={busy || !reason.trim()}
                          onClick={() => void decide(row.requestId, "approve")}
                        >
                          {ar ? "اعتماد الإزالة" : "Approve removal"}
                        </button>
                        <button
                          type="button"
                          className="ui-button secondary"
                          disabled={busy || !reason.trim()}
                          onClick={() => void decide(row.requestId, "reject")}
                        >
                          {ar ? "رفض الإزالة" : "Reject removal"}
                        </button>
                      </>
                    )}
                    {row.archived && !row.restored && <button type="button" className="ui-button secondary"
                      disabled={busy || !reason.trim()} onClick={() => void decide(row.requestId, "restore")}>
                      {ar ? "استعادة" : "Restore"}
                    </button>}
                  </div>
                </fieldset>
              ))}
            </li>
          ))}
        </ul>
      </section>}
    </div>
  );
}
