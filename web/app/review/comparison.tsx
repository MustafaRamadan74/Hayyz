
"use client";

import WKB from "ol/format/WKB";
import { useState } from "react";
import { usePreferences } from "../preferences";
import { OfficeValue } from "../office/presentation";
import { managedFields } from "../lib/workspace";
import { reviewCopy } from "./copy";
import { idLabel, itemLabel, type ReviewEvidence, type ReviewItem, type ReviewRecord } from "./model";
import { FilePreview } from "../office/dialog";

const format = new WKB({ hex: true });

function squareMetres(hex: string | null | undefined) {
  const geometry = hex && format.readGeometry(hex);
  return geometry && "getArea" in geometry && typeof geometry.getArea === "function" ? Number(geometry.getArea()) : null;
}

export default function ReviewComparison({ request, evidence, selected, current, focus, defaultExpanded }: {
  request: ReviewRecord; evidence: ReviewEvidence | undefined; selected: string | null;
  current: boolean; focus?: (id: string) => void; defaultExpanded?: boolean;
}) {
  const { locale, copy } = usePreferences();
  const labels = reviewCopy(locale);
  const [preview, setPreview] = useState<{ title: string; filename: string; type: string; path: string }>();
  const number = new Intl.NumberFormat(locale, { maximumFractionDigits: 4 });
  const area = (value: number | null) => value === null ? labels.empty : number.format(value) + (locale === "ar" ? " م²" : " m²");
  const lineage = request.spatialDecision?.lineage ?? [];
  const topology = request.spatialDecision?.operation === "split" || request.spatialDecision?.operation === "merge";
  const parents = request.items.filter(item => item.operation === "archive");
  const children = request.items.filter(item => item.operation === "create");
  const sheetLabel = (id: string) => {
    const row = evidence?.sheetRows.find(item => item.sheetRowId === id);
    return row ? row.sheetName + " / " + row.sourceRowKey : idLabel(id);
  };

  function sheetNames(ids: string[] | undefined) {
    return ids?.length ? <ul className="review-plain-list">{ids.map(id => <li key={id}><OfficeValue value={sheetLabel(id)} /></li>)}</ul>
      : labels.noRows;
  }

  function version(item: ReviewItem) {
    return <span className="review-subtle">{labels.beforeVersion} <bdi dir="ltr">{item.baseVersion ?? labels.empty}</bdi>
      {current && <> · {labels.currentVersion} <bdi dir="ltr">{item.currentVersion ?? labels.empty}</bdi></>}</span>;
  }

  return <section className="review-comparison" aria-label={labels.compare}>
    <h3>{labels.compare}</h3>
    {request.items.map(item => {
      const old = current ? item.current : item.base;
      const changed = new Set(item.changedAttributes);
      if (current) for (const key of new Set([...Object.keys(old?.attributes ?? {}), ...Object.keys(item.proposed.attributes ?? {})])) {
        if (JSON.stringify(old?.attributes?.[key]) !== JSON.stringify(item.proposed.attributes?.[key])) changed.add(key);
      }
      const fields = [...changed].filter(key => !managedFields.has(key));
      const geometrySummary = item.operation === "archive" ? request.status === "approved" ? labels.archived : labels.archiveProposed
        : item.operation === "create" ? labels.newBoundary : item.geometryChanged ? labels.changed : labels.same;
      return <details key={item.itemId} className="review-item" open={Boolean(defaultExpanded) || request.items.length <= 4 || item.itemId === selected}>
        <summary><strong><OfficeValue value={itemLabel(item)} /></strong><span>{labels[item.operation]}</span>{version(item)}</summary>
        <div className="review-item-top">
          <p>{geometrySummary}{current && item.current?.archived && geometrySummary !== labels.archived ? " · " + labels.archived : ""}</p>
          {focus && <button type="button" className="ui-button secondary" aria-pressed={item.itemId === selected}
            onClick={() => focus(item.itemId)}>{labels.focusOne} <OfficeValue value={itemLabel(item)} /></button>}
        </div>
        <div className="review-table-frame">
          <table>
            <thead><tr><th scope="col">{labels.field}</th><th scope="col">{current ? labels.current : labels.before}</th>
              <th scope="col">{labels.proposed}</th></tr></thead>
            <tbody>
              <tr><th scope="row">{labels.area}</th><td>{area(squareMetres(old?.archived ? null : old?.geometryEwkbHex))}</td>
                <td>{area(squareMetres(item.proposed.archived ? null : item.proposed.geometryEwkbHex))}</td></tr>
              {fields.map(key => <tr key={key} className="review-changed-field"><th scope="row">{key === "project_name" ? copy.project : key}</th>
                <td><OfficeValue value={old?.attributes?.[key]} /></td>
                <td><OfficeValue value={item.proposed.attributes?.[key]} /></td></tr>)}
              {item.sheetLinksChanged && <tr><th scope="row">{labels.sheets}</th><td>{sheetNames(old?.sheetRowIds)}</td>
                <td>{sheetNames(item.proposed.sheetRowIds)}</td></tr>}
            </tbody>
          </table>
        </div>
      </details>;
    })}
    {topology && <section className="review-evidence" aria-label={labels.lineage}>
      <h3>{labels.lineage}</h3>
      <p>{labels.parents} {parents.map((item, index) => <span key={item.itemId}>{index > 0 && " · "}
        <OfficeValue value={itemLabel(item)} /></span>)}</p>
      <p>{labels.children} {children.map((item, index) => <span key={item.itemId}>{index > 0 && " · "}
        <OfficeValue value={itemLabel(item)} /></span>)}</p>
      {lineage.length > 0 && <ul className="review-plain-list">{lineage.map(link => <li className="technical" dir="ltr"
        key={link.parentFeatureId + link.childFeatureId}>
        {idLabel(link.parentFeatureId)} → {idLabel(link.childFeatureId)}
      </li>)}</ul>}
      <p className="review-subtle">{labels.lineageRetained}</p>
    </section>}
    {evidence && <section className="review-evidence" aria-label={labels.documents}>
      <h3>{labels.documents}</h3>
      {!evidence.documents.length && <p className="review-subtle">{labels.noDocuments}</p>}
      <ul className="workspace-list">{evidence.documents.map(doc => {
        const path = `/api/v1/review/requests/${request.requestId}/documents/${doc.featureId}/${doc.documentId}/${doc.versionNo}`;
        const item = request.items.find(item => item.featureId === doc.featureId);
        return <li key={doc.documentId + ":" + doc.versionNo}>
        <div><strong><OfficeValue value={doc.title} /></strong><span className="review-subtle">
          {item && <OfficeValue value={itemLabel(item)} />} · v{doc.versionNo}
        </span></div>
        <button type="button" className="ui-button secondary"
          onClick={() => setPreview({ title: doc.title, filename: doc.filename, type: doc.contentType, path })}>
          {locale === "ar" ? "معاينة" : "Preview"} <span className="sr-only">{doc.filename}</span></button>
        <a className="ui-button secondary" download href={path + "/download"}>{labels.download} <span className="sr-only">
          <OfficeValue value={doc.title} /></span></a>
        </li>;
      })}</ul>
    </section>}
    {evidence?.sheetRows.some(row => request.items.some(item => item.sheetLinksChanged && item.proposed.sheetRowIds.includes(row.sheetRowId)))
      && <section className="review-evidence" aria-label={labels.sheets}>
      <h3>{labels.sheets}</h3>
      {evidence.sheetRows.filter(row => request.items.some(item => item.sheetLinksChanged && item.proposed.sheetRowIds.includes(row.sheetRowId)))
        .map(row => <details key={row.sheetRowId}>
          <summary><OfficeValue value={sheetLabel(row.sheetRowId)} /></summary>
          <dl className="data-list">{Object.entries(row.values).map(([key, value]) => <div key={key}>
            <dt><OfficeValue value={key} /></dt><dd><OfficeValue value={value} /></dd>
          </div>)}</dl>
        </details>)}
    </section>}
    {preview && <FilePreview title={preview.title} name={preview.filename} type={preview.type}
      source={preview.path + "/preview"} download={preview.path + "/download"}
      inspectPath={preview.type?.startsWith("image/") ? undefined : preview.path + "/inspect"} onClose={() => setPreview(undefined)} />}
  </section>;
}
