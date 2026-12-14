"use client";

import { useEffect, useId, useRef, useState, type FormEvent, type KeyboardEvent, type ReactNode } from "react";
import { toast } from "sonner";
import { Icon } from "../icons";
import { managedFields, textDirection } from "../lib/workspace";
import { sessionPost } from "../lib/session-client";
import { usePreferences } from "../preferences";
import { officeCopy } from "./copy";
import { useOfficeRead } from "./data";
import { FilePreview, OfficeDialog } from "./dialog";
import Documents from "./documents";
import { dateLabel, OfficePager, OfficeValue, ReadNotice } from "./presentation";
import type { ApprovedVersion, Dictionary, DocumentVersion, FeatureDetails } from "./types";

const allTabs = ["attributes", "documents", "history"] as const;
export type FileTab = typeof allTabs[number];

function Exports({ featureId }: { featureId: string }) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const [url, setUrl] = useState<string | null>(null);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState(false);
  const request = useRef<AbortController | null>(null);
  const base = "/api/v1/exports?featureId=" + featureId + "&format=";
  const pdfPath = base + "pdf&lang=" + locale;
  useEffect(() => () => { request.current?.abort(); }, []);
  useEffect(() => () => { if (url) URL.revokeObjectURL(url); }, [url]);

  async function openPdf() {
    const controller = new AbortController();
    request.current = controller;
    setError(false);
    setPending(true);
    try {
      const response = await fetch(pdfPath + "&inline=1", {
        cache: "no-store",
        credentials: "include",
        signal: controller.signal,
      });
      if (!response.ok) throw new Error();
      const buffer = await response.arrayBuffer();
      if (buffer.byteLength === 0) throw new Error();
      const content = new Blob([buffer], { type: "application/pdf" });
      if (!controller.signal.aborted) setUrl(URL.createObjectURL(content));
    } catch {
      if (!controller.signal.aborted) setError(true);
    } finally {
      if (!controller.signal.aborted) setPending(false);
    }
  }

  return (
    <div className="office-exports">
      <button type="button" className="ui-button primary" onClick={openPdf} disabled={pending}>
        <Icon name="file" size={16} />{pending ? labels.rendering : labels.pdf}
      </button>
      <details className="export-options">
        <summary className="ui-button secondary"><Icon name="download" size={16} />{labels.exportOptions}</summary>
        <div>
          <a href={pdfPath} download>{labels.downloadPdf}</a>
          <a href={base + "csv"} download>{labels.csv}</a>
          <a href={base + "geojson"} download>{labels.geojson}</a>
        </div>
      </details>
      {error && <p className="inline-status" role="alert">{labels.exportError}</p>}
      {url && (
        <FilePreview
          title={labels.pdfPreview}
          source={url}
          openUrl={pdfPath + "&inline=1"}
          type="application/pdf"
          download={url}
          name="parcel.pdf"
          onClose={() => setUrl(null)}
        />
      )}
    </div>
  );
}

function RemovalRequestModal({ parcel, onClose, onSubmitted }: {
  parcel: FeatureDetails; onClose: () => void; onSubmitted: () => void;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const ar = locale === "ar";
  const [reason, setReason] = useState("");
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!reason.trim() || pending) return;
    setPending(true);
    setError("");
    try {
      const response = await sessionPost("admin/removals/request", {
        featureId: parcel.featureId,
        reason: reason.trim(),
      });
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        throw new Error(problem?.title ?? labels.loadError);
      }
      toast.success(ar ? "تم إرسال طلب حذف القطعة لمسؤول النظام." : "Parcel removal request sent for admin approval.");
      window.dispatchEvent(new Event("acud:work-updated"));
      onSubmitted();
      onClose();
    } catch (err) {
      const msg = err instanceof Error && err.message ? err.message : (ar ? "تعذّر إرسال طلب الحذف." : "Could not submit removal request.");
      setError(msg);
      toast.error(msg);
    } finally {
      setPending(false);
    }
  }

  return (
    <OfficeDialog title={labels.removeFeature} locked={pending} onClose={onClose}>
      <form className="ui-form office-upload" onSubmit={submit} aria-busy={pending}>
        <p className="office-note" style={{ paddingBlock: 0 }}>
          {ar ? "سيتم إرسال طلب حذف وأرشفة القطعة التالية لاعتماد مسؤول النظام فقط:" : "Submit a deletion & archive request for System Administrator review:"}
        </p>
        <div className="office-attr-card">
          <dt>{ar ? "القطعة" : "Parcel"}</dt>
          <dd><strong dir="ltr">{parcel.label}</strong> {parcel.district ? `· ${parcel.district}` : ""}</dd>
        </div>
        <label htmlFor="removal-reason">{ar ? "سبب طلب الحذف" : "Removal Reason"}</label>
        <textarea
          id="removal-reason"
          required
          maxLength={2000}
          rows={3}
          dir={textDirection(reason)}
          placeholder={ar ? "اكتب مبرر حذف القطعة…" : "Explain why this parcel should be removed / archived…"}
          value={reason}
          onChange={e => setReason(e.target.value)}
        />
        {error && <p className="inline-status" role="alert">{error}</p>}
        <div className="office-dialog-actions">
          <button type="button" className="ui-button secondary" disabled={pending} onClick={onClose}>
            {labels.cancel}
          </button>
          <button type="submit" className="ui-button danger-outline" disabled={pending || !reason.trim()}>
            <Icon name="trash" size={15} />
            {pending ? (ar ? "جارٍ الإرسال…" : "Submitting…") : (ar ? "إرسال طلب الحذف" : "Submit Removal Request")}
          </button>
        </div>
      </form>
    </OfficeDialog>
  );
}

function Attributes({ parcel }: { parcel: FeatureDetails }) {
  const { copy, locale } = usePreferences();
  const labels = officeCopy(locale);
  const [hideEmpty, setHideEmpty] = useState(false);
  const dictionary = useOfficeRead<Dictionary>("layers/" + parcel.layerId + "/dictionary");
  const fieldsList = dictionary.data?.fields ?? [];
  const fieldNames = new Set(fieldsList.map(f => f.name));
  const fieldMetaMap = new Map(fieldsList.map(f => [f.name, f]));
  const codes = new Map(dictionary.data?.domains.map(d => [d.domain + "/" + d.code, d.label]));

  const coreEntries: { key: string; label: string; value: unknown }[] = [
    { key: "__id", label: "ID", value: parcel.attributes["id"] ?? null },
    { key: "__uuid", label: "UUID", value: parcel.featureId },
    { key: "__parcel_number", label: locale === "ar" ? "رقم القطعة" : "Parcel Code", value: parcel.label },
    { key: "__project", label: copy.project, value: parcel.project },
    { key: "__district", label: copy.district, value: parcel.district },
    { key: "__version", label: copy.version, value: parcel.version },
  ];

  const skipDuplicateCatalog = new Set(["parcel_number", "project_name", "district_name", "id"]);

  const catalogEntries = fieldsList
    .filter(f => !skipDuplicateCatalog.has(f.name) && !managedFields.has(f.name))
    .map(f => ({ key: f.name, label: f.label || f.name, field: f, value: parcel.attributes[f.name] }));

  const extraEntries = Object.entries(parcel.attributes)
    .filter(([key]) => !fieldNames.has(key) && !skipDuplicateCatalog.has(key) && !managedFields.has(key))
    .map(([key, value]) => ({ key, label: fieldMetaMap.get(key)?.label ?? key, field: fieldMetaMap.get(key), value }));

  const allEntries = [...catalogEntries, ...extraEntries];

  function resolveValue(entry: { key: string; field?: { domain: string | null }; value: unknown }) {
    const raw = entry.value;
    if (raw === null || raw === undefined || raw === "") return null;
    if (entry.field?.domain) {
      const domainLabel = codes.get(entry.field.domain + "/" + String(raw));
      if (domainLabel) return `${domainLabel} (${String(raw)})`;
    }
    return raw;
  }

  const displayedCore = hideEmpty
    ? coreEntries.filter(e => e.value !== null && e.value !== undefined && e.value !== "")
    : coreEntries;
  const displayedDynamic = hideEmpty
    ? allEntries.filter(e => resolveValue(e) !== null)
    : allEntries;

  return (
    <div className="office-attributes-wrap">
      <div className="office-attr-toolbar">
        <span className="office-attr-count">
          {displayedCore.length + displayedDynamic.length} {locale === "ar" ? "حقل" : "fields"}
        </span>
        <label className="office-hide-empty">
          <input
            type="checkbox"
            checked={hideEmpty}
            onChange={e => setHideEmpty(e.target.checked)}
          />
          <span>{labels.hideEmptyFields}</span>
        </label>
      </div>

      <dl className="data-list office-attributes-grid">
        {displayedCore.map(item => (
          <div key={item.key} className="office-attr-card">
            <dt>{item.label}</dt>
            <dd><OfficeValue value={item.value} /></dd>
          </div>
        ))}
        {displayedDynamic.map(entry => {
          const resolved = resolveValue(entry);
          return (
            <div key={entry.key} className="office-attr-card">
              <dt><OfficeValue value={entry.label} /></dt>
              <dd className={resolved === null ? "is-empty" : undefined}>
                <OfficeValue value={resolved} />
              </dd>
            </div>
          );
        })}
      </dl>
    </div>
  );
}

function History({ featureId }: { featureId: string }) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const [page, setPage] = useState(1);
  const entries = useOfficeRead<ApprovedVersion[]>("features/" + featureId + "/history?page=" + page);
  const actions: Record<string, string> = {
    create: labels.created,
    update: labels.updated,
    archive: labels.archived,
    split: labels.split,
    merge: labels.merge,
    document_uploaded: labels.documentUploaded,
  };
  if (!entries.data) return <ReadNotice {...entries} labels={labels} />;
  return (
    <>
      {!entries.data.length && <p className="office-note" role="status">{labels.noHistory}</p>}
      <ol className="office-history">
        {entries.data.map((item, idx) => (
          <li key={`${item.version}/${item.operation}/${item.approvedAt}/${idx}`}>
            <div>
              <strong>
                {item.operation === "document_uploaded"
                  ? (actions[item.operation] ?? item.operation)
                  : `${labels.version} ${item.version}`}
              </strong>
              <span> · <OfficeValue value={item.details ?? actions[item.operation] ?? item.operation} /></span>
              {item.actorName && (
                <span className="record-state" style={{ marginInlineStart: "6px" }}>
                  <bdi>{item.actorName}</bdi>
                </span>
              )}
            </div>
            <time dateTime={item.approvedAt}>{dateLabel(item.approvedAt, locale, true)}</time>
          </li>
        ))}
      </ol>
      <OfficePager labels={labels} page={page} canNext={entries.data.length === 25} change={setPage} />
    </>
  );
}

export default function ParcelFile({
  parcel,
  canExport,
  canUpload,
  canOpenDocuments,
  canRequestRemoval = true,
  onRemovalRequested,
  tab,
  onTab,
}: {
  parcel: FeatureDetails;
  canExport: boolean;
  canUpload: boolean;
  canOpenDocuments: boolean;
  canRequestRemoval?: boolean;
  onRemovalRequested?: () => void;
  tab: FileTab;
  onTab: (next: FileTab) => void;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const id = useId();
  const tabList = useRef<HTMLDivElement>(null);
  const [showRemoveModal, setShowRemoveModal] = useState(false);
  const tabs: readonly FileTab[] = canOpenDocuments ? allTabs : allTabs.filter(key => key !== "documents");

  const docsSummary = useOfficeRead<DocumentVersion[]>(
    canOpenDocuments ? "features/" + parcel.featureId + "/documents?page=1" : null,
  );
  const historySummary = useOfficeRead<ApprovedVersion[]>("features/" + parcel.featureId + "/history?page=1");

  const tabCounts: Partial<Record<FileTab, number | undefined>> = {
    documents: docsSummary.data?.length,
    history: historySummary.data?.length,
  };

  function handleKey(event: KeyboardEvent<HTMLButtonElement>, active: FileTab) {
    const step = locale === "ar" ? -1 : 1;
    const index = tabs.indexOf(active);
    const next = event.key === "Home" ? 0 : event.key === "End" ? tabs.length - 1
      : event.key === "ArrowLeft" ? (index - step + tabs.length) % tabs.length
        : event.key === "ArrowRight" ? (index + step + tabs.length) % tabs.length : null;
    if (next === null) return;
    event.preventDefault();
    onTab(tabs[next]);
    tabList.current?.querySelectorAll<HTMLButtonElement>('[role="tab"]')[next]?.focus();
  }

  const panels: Record<FileTab, ReactNode> = {
    attributes: <Attributes parcel={parcel} />,
    documents: <Documents featureId={parcel.featureId} canUpload={canUpload} />,
    history: <History featureId={parcel.featureId} />,
  };

  return (
    <section className="office-file" aria-labelledby={id + "-title"}>
      <header className="office-file-heading">
        <div>
          <h3 id={id + "-title"}><bdi dir="ltr">{parcel.label}</bdi></h3>
          <p><OfficeValue value={parcel.district ?? parcel.project} /></p>
        </div>
        <div style={{ display: "grid", justifyItems: "end", gap: "6px" }}>
          <div style={{ display: "flex", alignItems: "center", gap: "6px", flexWrap: "wrap", justifyContent: "flex-end" }}>
            <span className="record-state active-state">v{parcel.version}</span>
            {canRequestRemoval && !parcel.pendingRemoval && (
              <button
                type="button"
                className="ui-button danger-outline"
                onClick={() => setShowRemoveModal(true)}
              >
                <Icon name="trash" size={14} />
                {labels.removeFeature}
              </button>
            )}
          </div>
          <bdi className="technical" dir="ltr">EPSG:{parcel.srid}</bdi>
        </div>
      </header>

      {parcel.pendingRemoval && (
        <div className="pending-removal-banner" role="status">
          <div className="pending-removal-head">
            <Icon name="alert" size={16} />
            <strong>{labels.pendingRemovalApproval}</strong>
            <span className="technical" dir="ltr">· {parcel.pendingRemoval.requestedBy}</span>
          </div>
          <p dir="auto">{parcel.pendingRemoval.reason}</p>
        </div>
      )}

      {canExport && <Exports featureId={parcel.featureId} />}
      <div className="office-tabs" role="tablist" aria-label={labels.parcels} ref={tabList}>
        {tabs.map(key => {
          const count = tabCounts[key];
          return (
            <button
              key={key}
              type="button"
              role="tab"
              id={id + key}
              aria-controls={id + "-" + key}
              aria-selected={tab === key}
              tabIndex={tab === key ? 0 : -1}
              onKeyDown={event => handleKey(event, key)}
              onClick={() => onTab(key)}
            >
              {labels[key]}
              {typeof count === "number" && (
                <span className="office-tab-count" dir="ltr">({count})</span>
              )}
            </button>
          );
        })}
      </div>
      {tabs.map(key => (
        <div
          key={key}
          className="office-tab-panel"
          role="tabpanel"
          id={id + "-" + key}
          aria-labelledby={id + key}
          hidden={tab !== key}
          tabIndex={0}
        >
          {tab === key && panels[key]}
        </div>
      ))}

      {showRemoveModal && (
        <RemovalRequestModal
          parcel={parcel}
          onClose={() => setShowRemoveModal(false)}
          onSubmitted={() => { onRemovalRequested?.(); }}
        />
      )}
    </section>
  );
}
