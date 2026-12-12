"use client";

import { useState, type FormEvent } from "react";
import { getTextDirection } from "../lib/bidi";
import { sessionWrite } from "../lib/session-client";
import { useOfficeRead } from "../office/data";
import { FilePreview } from "../office/dialog";
import { dateLabel } from "../office/presentation";
import { usePreferences } from "../preferences";

type Ticket = { ticketId: string; ticketNumber: number; title: string; createdBy: string; revision: number; canDecideDocument: boolean };
type Source = { documentId: string; versionNo: number; contentType: string; originalFilename: string; uploadedBy: string; uploadedAt: string };
type TicketDetail = { ticket: Ticket; sources: Source[]; events: { eventId: number; action: string; reason: string | null }[] };

export default function PlanningReview({ initialTicket }: { initialTicket?: string }) {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const [selected, setSelected] = useState(initialTicket);
  const [page, setPage] = useState(1);
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [preview, setPreview] = useState<Source>();
  const queue = useOfficeRead<Ticket[]>(`tickets?pendingPlanning=true&page=${page}`);
  const detail = useOfficeRead<TicketDetail>(selected ? `tickets/${selected}` : null);

  async function decide(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const action = (event.nativeEvent as SubmitEvent).submitter?.getAttribute("value");
    const approve = action === "approve";
    if (!detail.data?.ticket.canDecideDocument || busy || !action) return;
    if (!approve && !reason.trim()) {
      setMessage(ar ? "اكتب سبب الرفض." : "Enter a rejection reason.");
      return;
    }
    setBusy(true);
    setMessage("");
    try {
      await sessionWrite(`tickets/${selected}/decide-document`, { revision: detail.data.ticket.revision, approve, reason: reason.trim() });
      setSelected(undefined);
      setReason("");
      setMessage(ar ? "تم تسجيل القرار." : "Decision recorded.");
      queue.retry();
    } catch {
      setMessage(ar ? "تعذّر تسجيل القرار. تم تحديث بيانات الطلب." : "The decision could not be saved. The request was refreshed.");
      detail.retry();
    } finally { setBusy(false); }
  }

  const path = (source: Source) => `/api/v1/planning/sources/${source.documentId}/versions/${source.versionNo}`;

  return <section className="review-queue-panel" aria-label={ar ? "ملفات التخطيط للمراجعة" : "Planning sources to review"}>
    <div className="review-row">
      <h2>{ar ? "ملفات التخطيط للمراجعة" : "Planning sources to review"}</h2>
      <button className="ui-button secondary" onClick={queue.retry}>{ar ? "تحديث" : "Refresh"}</button>
    </div>
    {queue.pending && <p role="status">{ar ? "جارٍ التحميل…" : "Loading…"}</p>}
    {queue.error && <p role="alert">{ar ? "تعذّر تحميل الطلبات." : "Unable to load requests."}</p>}
    {queue.data?.length === 0 && <p>{ar ? "مفيش ملفات تخطيط بانتظار المراجعة." : "No planning sources are pending review."}</p>}
    <ul className="review-queue">
      {queue.data?.map(ticket => <li key={ticket.ticketId}>
        <button aria-pressed={selected === ticket.ticketId} onClick={() => { setSelected(ticket.ticketId); setReason(""); setMessage(""); }}>
          <strong dir={getTextDirection(ticket.title)}>{ticket.title}</strong><bdi>{ticket.createdBy}</bdi>
        </button>
      </li>)}
    </ul>
    {(page > 1 || queue.data?.length === 30) && <div className="review-row">
      <button disabled={page === 1} onClick={() => setPage(page - 1)}>{ar ? "السابق" : "Previous"}</button>
      <button disabled={queue.data?.length !== 30} onClick={() => setPage(page + 1)}>{ar ? "التالي" : "Next"}</button>
    </div>}
    {detail.data && detail.data.ticket.ticketId === selected && <form onSubmit={decide}>
      <h3 dir={getTextDirection(detail.data.ticket.title)}>{detail.data.ticket.title}</h3>
      {detail.data.events.filter(event => event.action === "Submitted" && event.reason).slice(-1).map(event =>
        <p key={event.eventId} dir={getTextDirection(event.reason)}>{event.reason}</p>)}
      <ul>
        {detail.data.sources.map(source => <li key={`${source.documentId}-${source.versionNo}`}>
          <bdi dir={getTextDirection(source.originalFilename)}>{source.originalFilename}</bdi>{" · "}
          <bdi>{source.uploadedBy}</bdi>{" · "}{dateLabel(source.uploadedAt, locale, true)}{" "}
          {(/\.(pdf|png|jpe?g|webp|gif)$/i.test(source.originalFilename)) &&
            <button type="button" onClick={() => setPreview(source)}>{ar ? "معاينة" : "Preview"}</button>}{" "}
          <a href={`${path(source)}/download`}>{ar ? "تنزيل" : "Download"}</a>
        </li>)}
      </ul>
      {detail.data.ticket.canDecideDocument && <>
        <label>{ar ? "سبب القرار" : "Decision reason"}<textarea maxLength={4000} dir={getTextDirection(reason)} value={reason} onChange={event => setReason(event.target.value)} /></label>
        <button className="ui-button primary" value="approve" disabled={busy}>{ar ? "موافقة" : "Approve"}</button>{" "}
        <button className="ui-button secondary" value="reject" disabled={busy}>{ar ? "رفض" : "Reject"}</button>
      </>}
    </form>}
    {message && <p role="status">{message}</p>}
    {preview && <FilePreview title={preview.originalFilename} name={preview.originalFilename} type={preview.contentType}
      source={`${path(preview)}/preview`} download={`${path(preview)}/download`} onClose={() => setPreview(undefined)} />}
  </section>;
}
