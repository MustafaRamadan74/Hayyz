"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from "react";
import dynamic from "next/dynamic";
import { HttpTransportType, HubConnectionBuilder, LogLevel } from "@microsoft/signalr";
import { usePreferences } from "./preferences";
import { useOfficeRead } from "./office/data";
import type { WorkspaceMapCatalog } from "./office/types";
import { sessionPost, sessionUpload } from "./lib/session-client";
import type { Profile } from "./lib/workspace";
import { chooseDirectory, saveLocalCopy, useDirectoryPickerSupport } from "./lib/local-copy";
import { FilePreview } from "./office/dialog";

type Ticket = {
  ticketId: string; ticketNumber: number; title: string; status: string; createdBy: string;
  assignedTo: string | null; canClaim: boolean; canSubmitDocument: boolean; canDecideDocument: boolean;
  proposalId: string | null; revision: number; canDiscuss: boolean; proposalSourceIsCurrent: boolean;
};
type Source = {
  documentId: string; versionNo: number; originalFilename: string; uploadedBy: string; uploadedAt: string;
  contentType: string;
  relativePath: string | null; mirrorStatus: string; sha256Hex: string; lastCheckedAt: string | null;
};
type TicketDetail = {
  ticket: Ticket; sources: Source[];
  events: { eventId: number; action: string; actorName: string; happenedAt: string; reason: string | null }[];
};
const uuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
type Notification = { eventId: number; ticketId: string; action: string; happenedAt: string; readAt: string | null };

const WorkMap = dynamic(() => import("./office/office-map"), { ssr: false });

export default function WorkTickets({ profile, selected, catalog }: {
  profile: Profile; selected?: string; catalog: WorkspaceMapCatalog;
}) {
  const { locale } = usePreferences();
  const pickerAvailable = useDirectoryPickerSupport();
  const ar = locale === "ar";
  const [page, setPage] = useState(1);
  const [notice, setNotice] = useState("");
  const [busy, setBusy] = useState(false);
  const [previous, setPrevious] = useState<Source | null>(null);
  const [preview, setPreview] = useState<{ source: Source; path: string }>();
  const [decisionReason, setDecisionReason] = useState("");
  const [discussion, setDiscussion] = useState("");
  const [intakeGrant, setIntakeGrant] = useState(0);
  const [area, setArea] = useState("");
  const [parcels, setParcels] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [folder, setFolder] = useState<FileSystemDirectoryHandle>();
  const key = useRef<string | null>(null);
  const tickets = useOfficeRead<Ticket[]>("tickets?page=" + page, String(refresh));
  const detail = useOfficeRead<TicketDetail>(selected ? "tickets/" + selected : null, String(refresh));
  const detailHeading = useRef<HTMLHeadingElement>(null);
  const openedTicket = useRef<string>(undefined);
  useEffect(() => {
    if (selected && detail.data?.ticket.ticketId === selected && openedTicket.current !== selected) {
      openedTicket.current = selected;
      detailHeading.current?.scrollIntoView({ block: "start" });
    }
  }, [selected, detail.data]);
  const notifications = useOfficeRead<Notification[]>("work/notifications", String(refresh));
  const grants = profile.grants.filter(grant => grant.action === "UploadPlanningSource"
    && profile.grants.some(view => view.action === "View" && view.scopeId === grant.scopeId && view.layerId === grant.layerId));
  const target = grants[intakeGrant];
  const targetLayer = target?.layerId;
  const workCatalog = useMemo(() => ({ ...catalog, layers: catalog.layers.filter(layer => layer.layerId === targetLayer),
    primaryLayer: targetLayer ?? null }),[catalog,targetLayer]);
  const selectParcel = useCallback((id: string) => {
    key.current = null;
    setParcels(value => {
      const ids = value.split(/[\s,]+/).filter(Boolean);
      return (ids.includes(id) ? ids.filter(item => item !== id) : [...ids,id]).join("\n");
    });
  }, []);
  const drawArea = useCallback((shape: string) => { key.current = null; setArea(shape); }, []);
  const roots = useOfficeRead<{ rootId: string; label: string }[]>(target
    ? "storage/destinations?" + new URLSearchParams({ layerId: target.layerId, scopeId: target.scopeId }) : null);

  const workStatus: Record<string, string> = ar
    ? { Incoming: "واردة", Assigned: "مُسندة", InProgress: "قيد العمل", AwaitingReview: "بانتظار المراجعة",
      Returned: "مُعادة للتصحيح", AwaitingRemoval: "بانتظار قرار الإزالة", Approved: "معتمدة", Closed: "مغلقة" }
    : { Incoming: "Incoming", Assigned: "Assigned", InProgress: "In progress", AwaitingReview: "Awaiting review",
      Returned: "Returned for correction", AwaitingRemoval: "Awaiting removal decision", Approved: "Approved", Closed: "Closed" };
  const mirrorStatus: Record<string, string> = ar
    ? { Pending: "قيد النسخ", Verified: "نسخة مطابقة", Retrying: "في انتظار إعادة المحاولة", NeedsAttention: "تحتاج متابعة",
      Conflict: "تعارض", Missing: "النسخة مفقودة", Changed: "النسخة اتغيّرت" }
    : { Pending: "Pending", Verified: "Verified", Retrying: "Retrying", NeedsAttention: "Needs attention",
      Conflict: "Conflict", Missing: "Missing", Changed: "Changed" };
  const events: Record<string, string> = ar
    ? { SourceUploaded: "رفع مصدر", TaskClaimed: "استلام مهمة", ProposalSaved: "حفظ مقترح",
      Submitted: "إرسال للمراجعة", Approved: "اعتماد", Returned: "إعادة للتصحيح", TaskReleased: "إعادة المهمة للطابور",
      TaskReassigned: "إعادة إسناد", Commented: "تعليق", ClarificationRequested: "مطلوب استيضاح" }
    : { SourceUploaded: "Source uploaded", TaskClaimed: "Task claimed", ProposalSaved: "Proposal saved",
      Submitted: "Submitted for review", Approved: "Approved", Returned: "Returned for correction",
      TaskReleased: "Task returned to queue", TaskReassigned: "Task reassigned", Commented: "Commented",
      ClarificationRequested: "Clarification requested" };

  const sourcePath = (ticket: string, source: Source) =>
    "/api/v1/tickets/" + ticket + "/sources/" + source.documentId + "/versions/" + source.versionNo;

  useEffect(() => {
    let closed = false;
    let connection: ReturnType<HubConnectionBuilder["build"]> | undefined;
    const changed = () => { if (!closed) setRefresh(value => value + 1); };
    async function connect() {
      try {
        const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store" });
        if (!csrf.ok || closed) return;
        const { token } = await csrf.json();
        if (closed) return;
        connection = new HubConnectionBuilder().withUrl("/api/v1/work/live", {
          transport: HttpTransportType.LongPolling, headers: { "X-CSRF-Token": token },
        }).configureLogging(LogLevel.None).withAutomaticReconnect().build();
        connection.on("Changed", changed);
        connection.onreconnected(changed);
        await connection.start();
        if (closed) await connection.stop();
      } catch { /* The persisted notifications remain available after reconnect. */ }
    }
    void connect();
    window.addEventListener("online", changed);
    document.addEventListener("visibilitychange", changed);
    return () => {
      closed = true;
      window.removeEventListener("online", changed);
      document.removeEventListener("visibilitychange", changed);
      void connection?.stop();
    };
  }, []);

  async function markRead(id: number) {
    try {
      if ((await sessionPost("work/notifications/" + id + "/read")).ok) notifications.retry();
    } catch { /* An unread notification remains available. */ }
  }

  async function postDiscussion(ticketId: string, clarification: boolean) {
    if (busy || !discussion.trim()) return;
    setBusy(true);
    try {
      const result = await sessionPost("tickets/" + ticketId + "/discussion", { body: discussion, clarification });
      if (!result.ok) throw new Error();
      setDiscussion("");
      detail.retry();
    } catch {
      setNotice(ar ? "تعذّر حفظ التعليق." : "Could not save the discussion.");
    } finally {
      setBusy(false);
    }
  }

  async function requestCadRemoval(source: Source, latest: number) {
    const reason = window.prompt(ar ? "سبب طلب إزالة مصدر CAD" : "CAD removal request reason")?.trim();
    if (!reason) return;
    try {
      const result = await sessionPost("document-removals/documents/" + source.documentId, {
        versionNo: source.versionNo, expectedVersion: latest, reason,
      });
      setNotice(result.ok ? (ar ? "اتسجّل طلب الإزالة." : "Removal request saved.")
        : (ar ? "تعذّر تقديم طلب الإزالة." : "Could not submit the removal request."));
    } catch {
      setNotice(ar ? "تعذّر تقديم طلب الإزالة." : "Could not submit the removal request.");
    }
  }

  async function pick() {
    try {
      setFolder(await chooseDirectory());
      setNotice(ar ? "تم اختيار مجلد نسخة الجهاز." : "Device copy folder selected.");
    } catch {
      setFolder(undefined);
      setNotice(ar ? "يمكنك استخدام تنزيل ZIP المرتّب." : "You can use the structured ZIP download.");
    }
  }

  async function copySource(destination: FileSystemDirectoryHandle, ticket: string, source: Source) {
    try {
      if (!source.relativePath) throw new Error("unavailable");
      await saveLocalCopy(destination, source.relativePath, sourcePath(ticket, source) + "/download", source.sha256Hex);
      setNotice(ar ? "اتحفظت نسخة الجهاز وتم التحقق منها." : "Device copy saved and verified.");
    } catch (error) {
      setNotice(error instanceof Error && error.message === "conflict"
        ? (ar ? "تعارض مع ملف موجود في المجلد. نزّل ZIP لنسخة منفصلة." : "A different file exists at that path. Use ZIP for a separate copy.")
        : (ar ? "تعذّر حفظ نسخة الجهاز. يمكنك تنزيل ZIP." : "Could not save the device copy. Use ZIP to download it."));
    }
  }

  async function upload(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    const form = event.currentTarget;
    const body = new FormData(form);
    const ordinal = Number(body.get("grant"));
    const grant = grants[ordinal];
    const features = String(body.get("parcels") ?? "").split(/[\s,]+/).filter(Boolean);
    if (!grant || features.some(id => !uuid.test(id))) {
      setNotice(ar ? "راجع معرّفات القطع والنطاق." : "Check the parcel IDs and scope.");
      return;
    }
    body.delete("grant");
    body.delete("parcels");
    if (!body.get("rootId")) body.delete("rootId");
    if (!body.get("area")) body.delete("area");
    for (const feature of features) body.append("featureIds", feature);
    body.append("layerId", grant.layerId);
    body.append("scopeId", grant.scopeId);
    if (previous) body.append("expectedVersion", String(previous.versionNo));
    key.current ??= crypto.randomUUID();
    setBusy(true);
    try {
      const path = previous ? "planning/sources/" + previous.documentId + "/versions" : "planning/sources";
      const response = await sessionUpload(path, body, key.current);
      if (!response.ok) {
        setNotice(response.status === 409
          ? (ar ? "الإصدار اتغيّر. حدّث التذكرة." : "The version changed. Refresh the ticket.")
          : (ar ? "تعذّر حفظ المصدر. راجع الملف والنطاق." : "Could not save the drawing. Check the file and your scope."));
        return;
      }
      const receipt = await response.json() as { ticketId: string; documentId: string; versionNo: number };
      form.reset();
      setIntakeGrant(0);
      setArea("");
      setParcels("");
      key.current = null;
      setPrevious(null);
      tickets.retry();
      setNotice(ar ? "المصدر اتحفظ في الداتابيز." : "Source saved in the database.");
      if (folder) {
        const saved = await fetch("/api/v1/tickets/" + receipt.ticketId, { cache: "no-store" });
        if (saved.ok) {
          const result = await saved.json() as TicketDetail;
          const source = result.sources.find(item => item.documentId === receipt.documentId && item.versionNo === receipt.versionNo);
          if (source) await copySource(folder, receipt.ticketId, source);
        }
      }
      if (receipt.ticketId === selected) detail.retry();
    } catch {
      setNotice(ar ? "تعذّر تأكيد نتيجة الطلب. أعد المحاولة بنفس المدخلات." : "Could not confirm the result. Retry with the same inputs.");
    } finally {
      setBusy(false);
    }
  }

  async function claim(ticket: string) {
    setBusy(true);
    try {
      const response = await sessionPost("tickets/" + ticket + "/claim");
      setNotice(response.ok ? (ar ? "تم استلام المهمة." : "Task claimed.")
        : (ar ? "المهمة غير متاحة للاستلام." : "This task is unavailable for claiming."));
      detail.retry();
      tickets.retry();
    } catch {
      setNotice(ar ? "تعذّر استلام المهمة." : "Could not claim the task.");
    } finally {
      setBusy(false);
    }
  }

  async function documentDecision(ticket: Ticket, action: "submit" | "approve" | "return", source?: Source) {
    if (busy || (action !== "approve" && !decisionReason.trim())) return;
    setBusy(true);
    try {
      const endpoint = "tickets/" + ticket.ticketId + (action === "submit" ? "/submit-document" : "/decide-document");
      const input = action === "submit"
        ? { revision: ticket.revision, documentId: source?.documentId, versionNo: source?.versionNo, reason: decisionReason }
        : { revision: ticket.revision, approve: action === "approve", reason: decisionReason || undefined };
      const response = await sessionPost(endpoint, input);
      setNotice(response.ok ? (ar ? "تم حفظ القرار." : "Action saved.")
        : (ar ? "تعذّر حفظ الإجراء. حدّث التذكرة." : "The action was unavailable. Refresh the ticket."));
      if (response.ok) setDecisionReason("");
      tickets.retry();
      detail.retry();
    } catch {
      setNotice(ar ? "تعذّر حفظ الإجراء." : "Could not save the action.");
    } finally {
      setBusy(false);
    }
  }

  return <div className="office-panel">
    <h1>{ar ? "مهام وتذاكر العمل" : "Work tickets"}</h1>
    <p role="status">{notice}</p>
    {notifications.data && notifications.data.length > 0 && <details>
      <summary>{ar ? "إشعارات العمل" : "Work notifications"} · {notifications.data.filter(item => !item.readAt).length}</summary>
      <ul className="office-results">{notifications.data.map(item => <li key={item.eventId}>
        <Link href={"/workspace/planning?ticket=" + item.ticketId} onClick={() => void markRead(item.eventId)}>
          {events[item.action] ?? item.action} · {new Date(item.happenedAt).toLocaleString(locale)}
        </Link>
      </li>)}</ul>
    </details>}
    {grants.length > 0 && <details open={previous ? true : undefined}>
      <summary>{previous ? (ar ? "رفع إصدار جديد" : "Upload next version")
        : (ar ? "رفع تحديث CAD" : "Upload CAD update")}</summary>
      <form className="ui-form" onSubmit={upload} onChange={() => { key.current = null; }}>
        <fieldset disabled={busy}>
          <label>{ar ? "الطبقة والنطاق" : "Layer and scope"} <select name="grant" value={intakeGrant}
            onChange={event => { setIntakeGrant(Number(event.target.value)); setArea(""); setParcels(""); }}>
            {grants.map((grant, i) => <option key={grant.layerId + grant.scopeId} value={i}>
              {grant.layerId} · {grant.scopeCode}</option>)}
          </select></label>
          {roots.data && roots.data.length > 1 && <label>{ar ? "وجهة النسخة المركزية" : "Central copy destination"}
            <select name="rootId" key={target.scopeId + target.layerId}>
              <option value="">{ar ? "حسب التعيين" : "Use assigned destination"}</option>
              {roots.data.map(root => <option key={root.rootId} value={root.rootId}>{root.label}</option>)}
            </select></label>}
          <label>{ar ? "عنوان المستند" : "Document title"} <input name="title" maxLength={240} /></label>
          <label>{ar ? "سبب التحديث" : "Reason for update"} <textarea name="reason" required maxLength={4000} /></label>
          {target && <details>
            <summary>{ar ? "اختار قطع أو ارسم منطقة العمل" : "Pick parcels or draw the work area"}</summary>
            <WorkMap key={target.scopeId + target.layerId} catalog={workCatalog} scope={target.scopeId}
              selected={undefined} onSelect={selectParcel} onArea={drawArea} />
          </details>}
          <label>{ar ? "معرّفات القطع" : "Parcel IDs"} <textarea name="parcels" value={parcels} onChange={event => setParcels(event.target.value)} /></label>
          <label>{ar ? "منطقة العمل GeoJSON بنظام EPSG:22992" : "Work area GeoJSON in EPSG:22992"}
            <textarea name="area" maxLength={48000} value={area} onChange={event => setArea(event.target.value)} /></label>
          <label>{ar ? "ملف DXF أو DWG حتى ٨ ميبي بايت" : "DXF or DWG file up to 8 MiB"}
            <input name="file" type="file" accept=".dxf,.dwg" required /></label>
          <button className="ui-button primary" type="submit">{ar ? "رفع الملف" : "Upload drawing"}</button>
          {previous && <button className="ui-button secondary" type="button" onClick={() => setPrevious(null)}>
            {ar ? "إلغاء الإصدار الجديد" : "Cancel next version"}</button>}
        </fieldset>
      </form>
    </details>}
    {pickerAvailable && <button className="ui-button secondary" type="button" onClick={pick}>
      {ar ? "اختيار مجلد نسخة الجهاز" : "Choose device copy folder"}</button>}
    <button className="ui-button secondary" type="button" onClick={() => { tickets.retry(); detail.retry(); }}>
      {ar ? "تحديث" : "Refresh"}</button>
    {tickets.data?.length === 0 && <p>{ar ? "لا توجد تذاكر متاحة." : "No tickets are available."}</p>}
    <ul className="office-results">{tickets.data?.map(ticket => <li key={ticket.ticketId}>
      <Link href={"/workspace/planning?ticket=" + ticket.ticketId} aria-current={selected === ticket.ticketId ? "page" : undefined}>
        <bdi>T{ticket.ticketNumber} {ticket.title}</bdi> · {workStatus[ticket.status] ?? ticket.status}
      </Link>
    </li>)}</ul>
    <div className="office-inline-actions">
      <button type="button" className="ui-button secondary" disabled={page === 1} onClick={() => setPage(page - 1)}>
        {ar ? "السابق" : "Previous"}</button>
      <button type="button" className="ui-button secondary" disabled={tickets.data?.length !== 30} onClick={() => setPage(page + 1)}>
        {ar ? "التالي" : "Next"}</button>
    </div>
    {detail.data && <section>
      <h2 ref={detailHeading}><bdi>T{detail.data.ticket.ticketNumber} {detail.data.ticket.title}</bdi></h2>
      <p>{[workStatus[detail.data.ticket.status], detail.data.ticket.createdBy, detail.data.ticket.assignedTo].filter(Boolean).join(" · ")}</p>
      {detail.data.ticket.canClaim && <button className="ui-button primary" disabled={busy} type="button"
        onClick={() => void claim(detail.data!.ticket.ticketId)}>{ar ? "استلام المهمة" : "Claim task"}</button>}
      {profile.roles.includes("GIS Editor") && detail.data.ticket.assignedTo === profile.userName
        && <Link className="ui-button secondary" href={"/workspace/editor?ticket=" + detail.data.ticket.ticketId
          + (detail.data.ticket.proposalId && detail.data.ticket.status !== "Returned" && detail.data.ticket.proposalSourceIsCurrent
            ? "&draft=" + detail.data.ticket.proposalId : "")}>
          {ar ? "فتح في محرر GIS" : "Open in GIS editor"}</Link>}
      {!detail.data.ticket.proposalSourceIsCurrent && <p role="status">
        {ar ? "فيه إصدار أحدث للمصدر. افتحه واعمل مسودة مرتبطة به." : "A newer source is available. Open it and create a linked draft."}
      </p>}
      {profile.roles.includes("GIS Reviewer") && detail.data.ticket.proposalId
        && <Link className="ui-button secondary" href={"/workspace/review?request=" + detail.data.ticket.proposalId}>
          {ar ? "مراجعة مقترح GIS" : "Review GIS proposal"}</Link>}
      {(detail.data.ticket.canSubmitDocument || detail.data.ticket.canDecideDocument) && <fieldset>
        <label>{ar ? "سبب الإجراء" : "Reason for action"}
          <textarea value={decisionReason} onChange={event => setDecisionReason(event.target.value)} maxLength={4000} />
        </label>
        {detail.data.ticket.canSubmitDocument && detail.data.sources[0] && !detail.data.ticket.proposalId && <button
          className="ui-button secondary" disabled={busy || !decisionReason.trim()} type="button"
          onClick={() => void documentDecision(detail.data!.ticket, "submit", detail.data!.sources[0])}>
          {ar ? "إرسال كمستند فقط" : "Submit document only"}</button>}
        {detail.data.ticket.canDecideDocument && <>
          <button className="ui-button primary" disabled={busy} type="button"
            onClick={() => void documentDecision(detail.data!.ticket, "approve")}>{ar ? "اعتماد المستند" : "Approve document"}</button>
          <button className="ui-button secondary" disabled={busy || !decisionReason.trim()} type="button"
            onClick={() => void documentDecision(detail.data!.ticket, "return")}>{ar ? "إعادة للتصحيح" : "Return for correction"}</button>
        </>}
      </fieldset>}
      <ul className="office-versions">{detail.data.sources.map((source, i) => {
        const ticket = detail.data!.ticket;
        const path = sourcePath(ticket.ticketId, source);
        return <li key={source.documentId + "/" + source.versionNo}>
          <div className="version-name"><strong><bdi>{source.originalFilename} · v{source.versionNo}</bdi></strong>
            <p><bdi>{source.uploadedBy}</bdi> · {new Date(source.uploadedAt).toLocaleString(locale)}</p>
            <p>{ar ? "الأصل في الداتابيز" : "Original in database"} · {mirrorStatus[source.mirrorStatus] ?? source.mirrorStatus}</p>
            {source.relativePath && <p><bdi>{source.relativePath}</bdi></p>}
          </div>
          <div className="office-inline-actions">
            {/\.(pdf|png|jpe?g|webp|xlsx?|csv|docx|txt)$/i.test(source.originalFilename) &&
              <button className="ui-button secondary" type="button" onClick={() => setPreview({ source, path })}>
                {ar ? "معاينة" : "Preview"}</button>}
            <a className="ui-button secondary" href={path + "/download"} download>{ar ? "تنزيل الأصل" : "Download original"}</a>
            {source.relativePath && <a className="ui-button secondary" href={path + "/zip"} download>
              {ar ? "تنزيل ZIP مرتّب" : "Download structured ZIP"}</a>}
            {source.relativePath && folder && <button className="ui-button secondary" type="button"
              onClick={() => void copySource(folder, ticket.ticketId, source)}>{ar ? "حفظ نسخة الجهاز" : "Save device copy"}</button>}
            {i === 0 && grants.length > 0 && /\.(dxf|dwg)$/i.test(source.originalFilename)
              && <button className="ui-button secondary" type="button" onClick={() => { setPrevious(source); key.current = null; }}>
                {ar ? "رفع إصدار جديد" : "Upload next version"}</button>}
            {grants.length > 0 && source.uploadedBy === profile.userName && /\.(dxf|dwg)$/i.test(source.originalFilename)
              && <button className="ui-button secondary" type="button" onClick={() => void requestCadRemoval(source,
                Math.max(...detail.data!.sources.filter(item => item.documentId === source.documentId).map(item => item.versionNo)))}>
                {ar ? "طلب إزالة مصدر CAD" : "Request CAD removal"}</button>}
          </div>
        </li>;
      })}</ul>
      {preview && <FilePreview title={preview.source.originalFilename} name={preview.source.originalFilename}
        type={preview.source.contentType} source={preview.path + "/preview"} download={preview.path + "/download"}
        inspectPath={preview.source.contentType?.startsWith("image/") ? undefined : preview.path + "/inspect"}
        onClose={() => setPreview(undefined)} />}
      <ul className="office-results">{detail.data.events.map(event => <li key={event.eventId}>
        {events[event.action] ?? event.action} · <bdi>{event.actorName}</bdi> · {new Date(event.happenedAt).toLocaleString(locale)}
        {event.reason && <p dir="auto">{event.reason}</p>}
      </li>)}</ul>
      {detail.data.ticket.canDiscuss && <fieldset>
        <label>{ar ? "رسالة داخل التذكرة" : "Ticket discussion"}
          <textarea value={discussion} onChange={event => setDiscussion(event.target.value)} maxLength={4000} />
        </label>
        <button type="button" className="ui-button secondary" disabled={busy || !discussion.trim()}
          onClick={() => void postDiscussion(detail.data!.ticket.ticketId,false)}>{ar ? "إضافة تعليق" : "Add comment"}</button>
        <button type="button" className="ui-button secondary" disabled={busy || !discussion.trim()}
          onClick={() => void postDiscussion(detail.data!.ticket.ticketId,true)}>{ar ? "طلب استيضاح" : "Request clarification"}</button>
      </fieldset>}
    </section>}
  </div>;
}
