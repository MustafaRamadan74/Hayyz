"use client";

import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { Icon } from "../icons";
import { managedFields } from "../lib/workspace";
import { usePreferences } from "../preferences";
import { officeCopy } from "./copy";
import { useOfficeRead } from "./data";
import { FilePreview } from "./dialog";
import Documents from "./documents";
import { dateLabel, OfficePager, OfficeValue, ReadNotice } from "./presentation";
import type { ApprovedVersion, Dictionary, DocumentVersion, FeatureDetails, SheetRow } from "./types";

const allTabs = ["attributes", "documents", "sheets", "history"] as const;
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
      const response = await fetch(pdfPath, { cache: "no-store", signal: controller.signal });
      if (!response.ok || !response.headers.get("content-type")?.includes("application/pdf")) throw new Error();
      const content = await response.blob();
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
          type="application/pdf"
          download={url}
          name="parcel.pdf"
          onClose={() => setUrl(null)}
        />
      )}
    </div>
  );
}

function Attributes({
  parcel,
  sheetsData,
  onOpenSheets,
}: {
  parcel: FeatureDetails;
  sheetsData?: SheetRow[];
  onOpenSheets: () => void;
}) {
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

      {/* Compact Linked Sheets summary card directly below Attributes */}
      <section className="office-linked-summary" aria-label={labels.linkedSheetsSummary}>
        <div className="office-linked-summary-head">
          <div style={{ display: "flex", alignItems: "center", gap: "8px" }}>
            <Icon name="link" size={16} />
            <h4>{labels.linkedSheetsSummary}</h4>
            <span className="record-state active-state" dir="ltr">{sheetsData?.length ?? 0}</span>
          </div>
          <button type="button" className="ui-button secondary" style={{ minBlockSize: "32px", fontSize: "0.78rem" }} onClick={onOpenSheets}>
            {labels.openSheetsTab}
          </button>
        </div>
        {!sheetsData ? (
          <p className="office-note">{labels.loading}</p>
        ) : sheetsData.length === 0 ? (
          <p className="office-note">{labels.noSheets}</p>
        ) : (
          <ul className="office-linked-chips">
            {sheetsData.slice(0, 6).map(row => (
              <li key={row.sheetId + "/" + row.sourceRowKey} className="office-linked-chip">
                <strong><OfficeValue value={row.sheetName} /></strong>
                <span className="technical">{labels.row} <OfficeValue value={row.sourceRowKey} /></span>
              </li>
            ))}
          </ul>
        )}
      </section>
    </div>
  );
}

function Sheets({ featureId }: { featureId: string }) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const [page, setPage] = useState(1);
  const rows = useOfficeRead<SheetRow[]>("features/" + featureId + "/sheets?page=" + page);
  if (!rows.data) return <ReadNotice {...rows} labels={labels} />;
  return (
    <>
      {!rows.data.length && <p className="office-note" role="status">{labels.noSheets}</p>}
      <ul className="office-linked-rows">
        {rows.data.map(row => (
          <li key={row.sheetId + "/" + row.sourceRowKey}>
            <strong><OfficeValue value={row.sheetName} /></strong>
            <span className="list-detail">{labels.row} <OfficeValue value={row.sourceRowKey} /></span>
            <dl className="data-list">
              {Object.entries(row.values).map(([key, value]) => (
                <div key={key}><dt><OfficeValue value={key} /></dt><dd><OfficeValue value={value} /></dd></div>
              ))}
            </dl>
          </li>
        ))}
      </ul>
      <OfficePager labels={labels} page={page} canNext={rows.data.length === 25} change={setPage} />
    </>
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

export default function ParcelFile({ parcel, canExport, canUpload, canOpenDocuments, tab, onTab }: {
  parcel: FeatureDetails; canExport: boolean; canUpload: boolean; canOpenDocuments: boolean;
  tab: FileTab; onTab: (next: FileTab) => void;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const id = useId();
  const tabList = useRef<HTMLDivElement>(null);
  const tabs: readonly FileTab[] = canOpenDocuments ? allTabs : allTabs.filter(key => key !== "documents");

  const sheetsSummary = useOfficeRead<SheetRow[]>("features/" + parcel.featureId + "/sheets?page=1");
  const docsSummary = useOfficeRead<DocumentVersion[]>(
    canOpenDocuments ? "features/" + parcel.featureId + "/documents?page=1" : null,
  );
  const historySummary = useOfficeRead<ApprovedVersion[]>("features/" + parcel.featureId + "/history?page=1");

  const tabCounts: Partial<Record<FileTab, number | undefined>> = {
    documents: docsSummary.data?.length,
    sheets: sheetsSummary.data?.length,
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
    attributes: <Attributes parcel={parcel} sheetsData={sheetsSummary.data} onOpenSheets={() => onTab("sheets")} />,
    documents: <Documents featureId={parcel.featureId} canUpload={canUpload} />,
    sheets: <Sheets featureId={parcel.featureId} />,
    history: <History featureId={parcel.featureId} />,
  };

  return (
    <section className="office-file" aria-labelledby={id + "-title"}>
      <header className="office-file-heading">
        <div>
          <h3 id={id + "-title"}><bdi dir="ltr">{parcel.label}</bdi></h3>
          <p><OfficeValue value={parcel.district ?? parcel.project} /></p>
        </div>
        <div style={{ display: "grid", justifyItems: "end", gap: "4px" }}>
          <span className="record-state active-state">v{parcel.version}</span>
          <bdi className="technical" dir="ltr">EPSG:{parcel.srid}</bdi>
        </div>
      </header>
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
    </section>
  );
}
