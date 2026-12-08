"use client";

import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { officeCopy } from "./copy";
import { useOfficeRead } from "./data";
import { FilePreview } from "./dialog";
import Documents from "./documents";
import { dateLabel, OfficePager, OfficeValue, ReadNotice } from "./presentation";
import type { ApprovedVersion, Dictionary, FeatureDetails, SheetRow } from "./types";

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

  return <div className="office-exports">
    <button type="button" className="ui-button primary" onClick={openPdf} disabled={pending}>
      <Icon name="file" />{pending ? labels.rendering : labels.pdf}</button>
    <details className="export-options">
      <summary className="ui-button secondary"><Icon name="download" />{labels.exportOptions}</summary>
      <div><a href={pdfPath} download>{labels.downloadPdf}</a>
        <a href={base + "csv"} download>{labels.csv}</a><a href={base + "geojson"} download>{labels.geojson}</a></div>
    </details>
    {error && <p className="inline-status" role="alert">{labels.exportError}</p>}
    {url && <FilePreview title={labels.pdfPreview} source={url} type="application/pdf" download={url}
      name="parcel.pdf" onClose={() => setUrl(null)} />}
  </div>;
}

function Attributes({ parcel }: { parcel: FeatureDetails }) {
  const { copy } = usePreferences();
  const dictionary = useOfficeRead<Dictionary>("layers/" + parcel.layerId + "/dictionary");
  const shown = new Set(["OBJECTID", "parcel_number", "project_name", "district_name", "name"]);
  const extra = Object.entries(parcel.attributes).filter(([key, value]) => !shown.has(key) && value !== null && value !== "");
  const fields = new Map(dictionary.data?.fields.map(field => [field.name, field]));
  const codes = new Map(dictionary.data?.domains.map(domain => [domain.domain + "/" + domain.code, domain.label]));
  return <dl className="data-list office-attributes">
    <div><dt>{copy.project}</dt><dd><OfficeValue value={parcel.project} /></dd></div>
    <div><dt>{copy.district}</dt><dd><OfficeValue value={parcel.district} /></dd></div>
    <div><dt>{copy.version}</dt><dd><OfficeValue value={parcel.version} /></dd></div>
    {extra.map(([key, value]) => {
      const field = fields.get(key);
      const label = field?.domain ? codes.get(field.domain + "/" + value) : null;
      return <div key={key}><dt><OfficeValue value={field?.label ?? key} /></dt>
        <dd><OfficeValue value={label || value} /></dd></div>;
    })}
  </dl>;
}

function Sheets({ featureId }: { featureId: string }) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const [page, setPage] = useState(1);
  const rows = useOfficeRead<SheetRow[]>("features/" + featureId + "/sheets?page=" + page);
  if (!rows.data) return <ReadNotice {...rows} labels={labels} />;
  return <>
    {!rows.data.length && <p className="office-note" role="status">{labels.noSheets}</p>}
    <ul className="office-linked-rows">
      {rows.data.map(row => <li key={row.sheetId + "/" + row.sourceRowKey}>
        <strong><OfficeValue value={row.sheetName} /></strong>
        <span className="list-detail">{labels.row} <OfficeValue value={row.sourceRowKey} /></span>
        <dl className="data-list">{Object.entries(row.values).map(([key, value]) =>
          <div key={key}><dt><OfficeValue value={key} /></dt><dd><OfficeValue value={value} /></dd></div>)}</dl>
      </li>)}
    </ul>
    <OfficePager labels={labels} page={page} canNext={rows.data.length === 25} change={setPage} />
  </>;
}

function History({ featureId }: { featureId: string }) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const [page, setPage] = useState(1);
  const entries = useOfficeRead<ApprovedVersion[]>("features/" + featureId + "/history?page=" + page);
  const actions: Record<string, string> = { create: labels.created, update: labels.updated, archive: labels.archived,
    split: labels.split, merge: labels.merge };
  if (!entries.data) return <ReadNotice {...entries} labels={labels} />;
  return <>
    {!entries.data.length && <p className="office-note" role="status">{labels.noHistory}</p>}
    <ol className="office-history">
      {entries.data.map(item => <li key={item.version + "/" + item.approvedAt}>
        <strong>{labels.version} <bdi dir="ltr">{item.version}</bdi></strong>
        <span><OfficeValue value={actions[item.operation] ?? item.operation} /></span>
        <time dateTime={item.approvedAt}>{dateLabel(item.approvedAt, locale, true)}</time>
      </li>)}
    </ol>
    <OfficePager labels={labels} page={page} canNext={entries.data.length === 25} change={setPage} />
  </>;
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
    sheets: <Sheets featureId={parcel.featureId} />,
    history: <History featureId={parcel.featureId} />,
  };
  return <section className="office-file" aria-labelledby={id + "-title"}>
    <header className="office-file-heading">
      <div><h3 id={id + "-title"}><bdi dir="ltr">{parcel.label}</bdi></h3>
        <p><OfficeValue value={parcel.district ?? parcel.project} /></p></div>
      <bdi className="technical" dir="ltr">EPSG:{parcel.srid}</bdi>
    </header>
    {canExport && <Exports featureId={parcel.featureId} />}
    <div className="office-tabs" role="tablist" aria-label={labels.parcels} ref={tabList}>
      {tabs.map(key => <button key={key} type="button" role="tab" id={id + key}
        aria-controls={id + "-" + key} aria-selected={tab === key} tabIndex={tab === key ? 0 : -1}
        onKeyDown={event => handleKey(event, key)} onClick={() => onTab(key)}>{labels[key]}</button>)}
    </div>
    {tabs.map(key => <div key={key} className="office-tab-panel" role="tabpanel" id={id + "-" + key}
      aria-labelledby={id + key} hidden={tab !== key} tabIndex={0}>{tab === key && panels[key]}</div>)}
  </section>;
}
