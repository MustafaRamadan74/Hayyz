
"use client";

import dynamic from "next/dynamic";
import Link from "next/link";
import { useEffect, useId, useMemo, useRef, useState, type FormEvent } from "react";
import { toast } from "sonner";
import { WorkspaceLayout } from "../workspace-view";
import { ApiProblem, sessionWrite } from "../lib/session-client";
import { textDirection, type Profile } from "../lib/workspace";
import { readOffice, useOfficeRead } from "../office/data";
import { dateLabel, OfficeValue } from "../office/presentation";
import { usePreferences } from "../preferences";
import { importCopy } from "../imports/copy";
import { jobLink } from "../imports/model";
import { reviewCopy } from "./copy";
import ReviewComparison from "./comparison";
import PlanningReview from "./planning-review";
import { RequestHistory } from "./history";
import { idLabel, requestPath, UUID, type ReviewEvidence, type ReviewItem, type ReviewRecord, type ReviewSummary, type Status } from "./model";
import ParcelFile, { type FileTab } from "../office/parcel-file";
import { FilePreview } from "../office/dialog";
import type { FeatureDetails } from "../office/types";
import "./review.css";

const ReviewMap = dynamic(() => import("./review-map"), { ssr: false });
const empty: ReviewItem[] = [];
const pageSize = 10;
type Decision = "approve" | "reject";

const requestTypes: Record<string, [string, string]> = {
  geometry: ["Geometry edit", "تعديل هندسي"], reshape: ["Reshape", "إعادة تشكيل"],
  split: ["Split", "تقسيم"], merge: ["Merge", "دمج"], attributes: ["Attribute update", "تعديل بيانات"],
  document: ["Document upload", "رفع مستند"], planning: ["Planning source", "مصدر تخطيطي"],
  archive: ["Archive", "أرشفة"], create: ["New feature", "إضافة معلم"], import: ["Import", "استيراد"],
  vertex: ["Vertex edit", "تعديل الرؤوس"],
};

function requestType(code: string, locale: "ar" | "en") {
  return requestTypes[code]?.[locale === "ar" ? 1 : 0] ?? code;
}

export default function ReviewWorkbench({ initialShare, initialRequest, initialFeature, initialTicket, initialQueue, profile }: {
  initialShare: number; initialRequest?: string; initialFeature?: string; initialTicket?: string; initialQueue?: boolean; profile: Profile;
}) {
  const { locale, copy } = usePreferences();
  const labels = reviewCopy(locale);
  const batchLabels = importCopy(locale);
  const [filter, setFilter] = useState<Status | "">("submitted");
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState(initialRequest);
  const [sourcePreview, setSourcePreview] = useState<{ filename: string; type: string; path: string }>();
  const [panelFocus, setPanelFocus] = useState<{ target: "queue" | "request" }>();
  const [inspectedFeatureId, setInspectedFeatureId] = useState<string | undefined>(initialFeature);
  const [inspectTab, setInspectTab] = useState<FileTab>("attributes");
  const [updated, setUpdated] = useState<ReviewRecord>();
  const [current, setCurrent] = useState(false);
  const [focused, setFocused] = useState<string | null>(null);
  const [decision, setDecision] = useState<Decision>("approve");
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [outcomeRequestId, setOutcomeRequestId] = useState<string | null>(null);
  const [mapRefresh, setMapRefresh] = useState(0);
  const pending = useRef(false);
  const dialog = useRef<HTMLDialogElement>(null);
  const cancelDecision = useRef<HTMLButtonElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const detailTopRef = useRef<HTMLElement>(null);
  const uid = useId();
  const queue = useOfficeRead<ReviewSummary[]>("review/requests?pageSize=" + pageSize + "&page=" + page + (filter ? "&status=" + filter : ""));
  const details = useOfficeRead<ReviewRecord>(selected ? requestPath(selected) : null);
  const evidence = useOfficeRead<ReviewEvidence>(selected ? requestPath(selected) + "/evidence" : null);
  const inspectedParcel = useOfficeRead<FeatureDetails>(inspectedFeatureId ? "features/" + inspectedFeatureId : null);
  const request = updated?.requestId === selected ? updated ?? details.data : details.data;
  const mapItems = useMemo(() => focused ? request?.items.filter(item => item.itemId === focused) ?? empty : request?.items ?? empty,
    [focused, request]);
  const stale = request?.status === "submitted" && request.items.some(item => item.stale);
  const batch = request?.importDecision;
  const authority = batch ? [batch.authorityLayerId] : request?.items.map(item => item.layerId) ?? [];
  const canDecide = request?.status === "submitted" && request.proposerId !== profile.id
    && authority.length > 0 && authority.every(layerId => profile.grants.some(grant => grant.action === "Review" && grant.scopeId === request.scopeId
      && grant.layerId === layerId));
  const canPublish = !batch?.createsLayer || profile.grants.some(grant => grant.action === "PublishLayer"
    && grant.layerId === batch.authorityLayerId && grant.scopeId === request?.scopeId);
  const scopeLabel = (scopeId: string) => profile.grants.find(grant => grant.scopeId === scopeId)?.scopeCode ?? idLabel(scopeId);

  function open(id: string, updateUrl = true) {
    setSelected(id);
    setPanelFocus({ target: "request" });
    setInspectedFeatureId(undefined);
    setUpdated(undefined);
    setSourcePreview(undefined);
    setCurrent(false);
    setFocused(null);
    setError("");
    setNotice("");
    if (!updateUrl) return;
    const url = new URL(location.href);
    url.searchParams.set("request", id);
    url.searchParams.delete("feature");
    history.replaceState(null, "", url);
  }

  useEffect(() => {
    if (initialRequest) open(initialRequest, false);
    else if (initialQueue) setPanelFocus({ target: "queue" });
  }, [initialRequest, initialQueue]);

  useEffect(() => {
    const showQueue = () => { setFilter("submitted"); setPage(1); setPanelFocus({ target: "queue" }); };
    const showRequest = (event: Event) => {
      const id = (event as CustomEvent<{ requestId: string }>).detail?.requestId;
      if (id && UUID.test(id)) open(id, false);
    };
    window.addEventListener("acud:open-review-queue", showQueue);
    window.addEventListener("acud:open-review-request", showRequest);
    return () => {
      window.removeEventListener("acud:open-review-queue", showQueue);
      window.removeEventListener("acud:open-review-request", showRequest);
    };
  }, []);

  function confirm(action: Decision) {
    setDecision(action);
    setReason("");
    setError("");
    dialog.current?.showModal();
    cancelDecision.current?.focus();
  }

  async function refreshComparison() {
    if (!selected || pending.current) return;
    pending.current = true;
    setBusy(true);
    setError("");
    try {
      const actual = await readOffice<ReviewRecord>(requestPath(selected));
      setUpdated(actual);
      setCurrent(true);
      evidence.retry();
    } catch { setError(labels.unavailable); }
    finally { pending.current = false; setBusy(false); }
  }

  async function decide(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!request || !canDecide || pending.current) return;
    if (!reason.trim()) { setError(labels.reasonNeeded); return; }
    pending.current = true;
    setBusy(true);
    setError("");
    try {
      const actual = await sessionWrite<ReviewRecord>(requestPath(request.requestId) + "/" + decision, { reason: reason.trim() });
      setUpdated(actual);
      setOutcomeRequestId(actual.requestId);
      setCurrent(false);
      setMapRefresh(n => n + 1);
      const message = decision === "approve" && actual.status === "submitted"
        ? (locale === "ar" ? "تم تسجيل الموافقة الفنية. الإزالة في انتظار قرار الإدارة." : "Technical approval recorded. Removal awaits the administrator's decision.")
        : labels.saved;
      setNotice(message);
      toast.success(message);
      window.dispatchEvent(new Event("acud:work-updated"));
      window.dispatchEvent(new Event("acud:map-updated"));
      queue.retry();
      evidence.retry();
      dialog.current?.close();
      requestAnimationFrame(() => {
        detailTopRef.current?.scrollIntoView({ behavior: "smooth", block: "start" });
        heading.current?.focus({ preventScroll: true });
      });
    } catch (problem) {
      if (problem instanceof ApiProblem && problem.status === 409) {
        if (problem.current) setUpdated(problem.current as ReviewRecord);
        setCurrent(true);
        dialog.current?.close();
        heading.current?.focus();
        queue.retry();
      }
      setError(problem instanceof Error ? problem.message : labels.unavailable);
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }

  const panel = <div className="pane-inner review-panel">
    <PlanningReview initialTicket={initialTicket} />
    <section aria-labelledby={uid + "-queue"} className="review-queue-panel" data-workspace-focus="queue">
      <div className="review-row"><h2 id={uid + "-queue"}>{copy.reviewQueue}</h2>
        <label>{labels.statusFilter}<select value={filter} disabled={busy} onChange={event => {
          setFilter(event.target.value as Status | ""); setPage(1);
        }}>
          <option value="submitted">{labels.submitted}</option><option value="approved">{labels.approved}</option>
          <option value="rejected">{labels.rejected}</option><option value="draft">{labels.draft}</option>
          <option value="">{labels.all}</option>
        </select></label>
        <button type="button" className="ui-button secondary" disabled={busy || queue.pending}
          onClick={queue.retry}>{copy.refresh}</button>
      </div>
      {queue.pending && <p role="status">{copy.loading}</p>}
      {queue.error && <p role="alert">{copy.unavailable} <button className="ui-button secondary" onClick={queue.retry}>{copy.refresh}</button></p>}
      {queue.data && !queue.data.length && <p className="review-subtle">{copy.noReviews}</p>}
      <ul className="review-queue">
        {queue.data?.map(item => <li key={item.requestId}>
          <button type="button" aria-pressed={selected === item.requestId} disabled={busy}
            onClick={() => open(item.requestId)}>
            <strong><bdi dir="auto">{item.parcelLabels.join(" · ") || idLabel(item.requestId)}</bdi>
              {item.districts.length > 0 && <> · <bdi dir="auto">{item.districts.join(" · ")}</bdi></>}</strong>
            {item.parcelLabels.length > 0 && <span className="sr-only">{idLabel(item.requestId)}</span>}
            <span>{requestType(item.requestType, locale)} · <bdi dir="auto">{item.submittedBy}</bdi></span>
            <time dateTime={item.submittedAt ?? item.createdAt}>{dateLabel(item.submittedAt ?? item.createdAt, locale, true)}</time>
            <span className="review-subtle">
              {item.sourceFilename && <bdi>{item.sourceFilename} · v{item.sourceVersion}</bdi>}
              {item.changedFields.length > 0 && <bdi>{item.changedFields.join(", ")}</bdi>}
              {item.areaDeltaSqM !== null && <> · <bdi>{new Intl.NumberFormat(locale, { maximumFractionDigits: 2, signDisplay: "exceptZero" }).format(item.areaDeltaSqM)} m²</bdi></>}
              {!item.sourceFilename && !item.changedFields.length && item.areaDeltaSqM === null && scopeLabel(item.scopeId)}
            </span>
            <span className="review-badge">{labels[item.status]}</span>
          </button>
        </li>)}
      </ul>
      {(page > 1 || (queue.data?.length ?? 0) === pageSize) && <div className="review-row">
        <button className="ui-button secondary" disabled={page === 1} onClick={() => setPage(page - 1)}>{labels.previous}</button>
        <bdi dir="ltr">{page}</bdi>
        <button className="ui-button secondary" disabled={(queue.data?.length ?? 0) < pageSize} onClick={() => setPage(page + 1)}>
          {labels.next}</button>
      </div>}
    </section>
    <section ref={detailTopRef} className="review-detail" data-workspace-focus="request">
      {!selected && !inspectedFeatureId && <p className="review-subtle">{labels.none}</p>}
      {!selected && inspectedFeatureId && (
        <div className="review-inspected-parcel" style={{ display: "grid", gap: "10px" }}>
          <div className="review-row">
            <strong>{locale === "ar" ? "معاينة بيانات القطعة المحددة" : "Selected Parcel File (Read-Only)"}</strong>
            <button
              type="button"
              className="ui-button secondary"
              onClick={() => {
                setInspectedFeatureId(undefined);
                const url = new URL(location.href);
                url.searchParams.delete("feature");
                history.replaceState(null, "", url);
              }}
            >
              {copy.close}
            </button>
          </div>
          {inspectedParcel.pending && <p role="status">{copy.loading}</p>}
          {inspectedParcel.data && (
            <ParcelFile
              key={inspectedParcel.data.featureId}
              parcel={inspectedParcel.data}
              canExport={profile.grants.some(g => g.layerId === inspectedParcel.data?.layerId && g.action === "Export")}
              canUpload={false}
              canOpenDocuments={true}
              canRequestRemoval={false}
              tab={inspectTab}
              onTab={setInspectTab}
            />
          )}
        </div>
      )}
      {details.pending && !request && <p role="status">{copy.loading}</p>}
      {details.error && !request && <p role="alert">{labels.unavailable} <button className="ui-button secondary"
        onClick={details.retry}>{copy.refresh}</button></p>}
      {request && <>
        {outcomeRequestId === request.requestId && (
          <div className="review-outcome-card" role="status">
            <div className="review-row">
              <strong>
                {request.status === "approved"
                  ? (locale === "ar" ? "تم اعتماد ونشر التعديلات" : "Approved & Published — Updated Parcel Details")
                  : request.status === "rejected"
                    ? (locale === "ar" ? "تم رفض الطلب وتسجيل الملاحظات" : "Request Rejected — Decision Recorded")
                    : (locale === "ar" ? "نتيجة المراجعة" : "Review Outcome")}
              </strong>
              <span className="review-badge">{labels[request.status]}</span>
            </div>
            {notice && <p style={{ marginBlockStart: "6px" }}>{notice}</p>}
            {request.decisionReason && (
              <p className="review-subtle" style={{ marginBlockStart: "4px" }}>
                <strong>{labels.reason}:</strong> <bdi dir="auto">{request.decisionReason}</bdi>
              </p>
            )}
          </div>
        )}
        <div className="review-row">
          <h2 ref={heading} tabIndex={-1}>{labels.request} <bdi dir="ltr" className="technical">{idLabel(request.requestId)}</bdi></h2>
          <span className="review-badge">{labels[request.status]}</span>
        </div>
        <p className="review-subtle">{labels.revision} <bdi dir="ltr">{request.revision}</bdi></p>
        {batch && <section className="review-evidence" aria-label={batchLabels.jobTitle}>
          <h3>{batchLabels.jobTitle} <OfficeValue value={batch.name} /></h3>
          <p><bdi dir="ltr">{batch.accepted}/{batch.total}</bdi> {batchLabels.ready} · {batch.rejected} {batchLabels.rejected}
            {" · "}{batch.duplicate} {batchLabels.duplicate}</p>
          {batch.accepted > 25 && <p className="review-subtle">{batchLabels.requestSample}</p>}
          <Link href={jobLink(batch.jobId)} className="ui-button secondary">{batchLabels.openJob}</Link>
        </section>}
        {stale && <div className="review-conflict" role="alert"><strong>{labels.conflict}</strong><p>{labels.conflictHint}</p></div>}
        <div className="review-row review-comparison-actions">
          {stale && <button type="button" className="ui-button secondary" disabled={busy} aria-pressed={current}
            onClick={() => current ? setCurrent(false) : void refreshComparison()}>{current ? labels.showBefore : labels.showCurrent}</button>}
          {focused && <button type="button" className="ui-button secondary" onClick={() => setFocused(null)}>{labels.viewAll}</button>}
        </div>
        {evidence.data?.officialSources?.map(source => {
          const path = `/api/v1/tickets/${source.ticketId}/sources/${source.documentId}/versions/${source.versionNo}`;
          return <p key={source.documentId + source.versionNo}>
          <a href={path + "/download"} download>
            <bdi>{source.filename} · v{source.versionNo}</bdi>
          </a>
          {" "}<button type="button" className="ui-button secondary"
            onClick={() => setSourcePreview({ filename: source.filename, type: source.contentType, path })}>
            {locale === "ar" ? "معاينة" : "Preview"}</button>
          {!source.sourceIsCurrent && <span role="status">{locale === "ar" ? " · يوجد إصدار أحدث" : " · Newer source available"}</span>}
        </p>; })}
        {sourcePreview && <FilePreview title={sourcePreview.filename} name={sourcePreview.filename} type={sourcePreview.type}
          source={sourcePreview.path + "/preview"} download={sourcePreview.path + "/download"}
          inspectPath={sourcePreview.type?.startsWith("image/") ? undefined : sourcePreview.path + "/inspect"}
          onClose={() => setSourcePreview(undefined)} />}
        <ReviewComparison
          request={request}
          evidence={batch ? undefined : evidence.data}
          current={current}
          selected={focused}
          defaultExpanded={outcomeRequestId === request.requestId}
          focus={id => setFocused(previous => previous === id ? null : id)}
        />
        {evidence.error && <p role="alert">{copy.unavailable} <button type="button" className="ui-button secondary"
          onClick={evidence.retry}>{copy.refresh}</button></p>}
        <RequestHistory request={request} openPrevious={id => open(id)} />
        {canDecide && <div className="review-actions">
          <button type="button" className="ui-button primary" disabled={busy || stale || !canPublish}
            onClick={() => confirm("approve")}>{labels.approve}</button>
          <button type="button" className="ui-button secondary" disabled={busy} onClick={() => confirm("reject")}>{labels.reject}</button>
        </div>}
        {canDecide && !canPublish && <p className="review-subtle">{batchLabels.publishGrant}</p>}
        {request.status === "submitted" && request.proposerId === profile.id && <p className="review-subtle">{labels.own}</p>}
        {notice && <p className="review-notice" role="status">{notice}</p>}
        {error && <p role="alert" className="inline-status">{error}</p>}
      </>}
    </section>
    <dialog ref={dialog} className="review-dialog" aria-labelledby={uid + "-decision"} onCancel={event => {
      if (busy) event.preventDefault();
    }}>
      <form className="review-form" onSubmit={decide}>
        <h3 id={uid + "-decision"}>{decision === "approve" ? labels.approve : labels.reject}</h3>
        <p>{decision === "approve" ? labels.approveHint : labels.rejectHint}</p>
        <label>{labels.reason}<textarea dir={textDirection(reason)} rows={3} value={reason} required maxLength={2000}
          onChange={event => setReason(event.target.value)} /></label>
        {error && <p role="alert">{error}</p>}
        <div className="review-actions">
          <button type="button" className="ui-button secondary" ref={cancelDecision} disabled={busy}
            onClick={() => dialog.current?.close()}>{copy.close}</button>
          <button className="ui-button primary" disabled={busy} type="submit">
            {decision === "approve" ? labels.confirmApprove : labels.confirmReject}
          </button>
        </div>
      </form>
    </dialog>
  </div>;

  return (
    <WorkspaceLayout
      role="review"
      initialShare={initialShare}
      panelFocus={panelFocus}
      panel={panel}
      map={
        <ReviewMap
          items={mapItems}
          useCurrent={current}
          focusGeometry={!selected ? inspectedParcel.data?.geometry : undefined}
          onSelectRequest={id => {
            setFilter("submitted");
            open(id);
          }}
          onSelectParcel={featureId => {
            setSelected(undefined);
            setInspectedFeatureId(featureId);
            const url = new URL(location.href);
            url.searchParams.delete("request");
            url.searchParams.set("feature", featureId);
            history.replaceState(null, "", url);
          }}
          refreshSignal={mapRefresh}
        />
      }
    />
  );
}
