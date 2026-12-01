
"use client";

import { useState, type FormEvent } from "react";
import { ApiProblem, sessionUpload, sessionWrite } from "../lib/session-client";
import { textDirection, type Profile } from "../lib/workspace";
import { usePreferences } from "../preferences";
import { useOfficeRead } from "../office/data";
import { OfficeValue } from "../office/presentation";
import type { Dictionary, Layer } from "../office/types";
import type { ReviewSummary } from "../review/model";
import { scopesFor } from "./model";

type Batch = { importId: string; filename: string; worksheet: string | null; sourceKey: string; candidateField: string; total: number };
type Candidate = { featureId: string; label: string; district: string | null; version: number };
type Row = { rowNo: number; matchValue: string | null; values: Record<string, unknown>; candidateCount: number; candidates: Candidate[] };
type Preview = { import: Batch; rows: Row[] };
const matchingFields = new Set(["ID_sheets", "parcel_number", "id", "code", "name"]);

const en = {
  heading: "Link a sheet row", upload: "Stage sheet", label: "Sheet file", sourceKey: "Match column in the sheet",
  candidateField: "Match field on features", layer: "Layer", scope: "Scope", book: "Worksheet name (optional)",
  batches: "Your staged sheets", row: "Row", candidates: "Matches", none: "No matching features.",
  select: "Choose the matching feature", save: "Create link draft", note: "Choose the correct feature before creating the draft.",
  previous: "Previous page", next: "Next page", error: "The sheet could not be processed.", open: "Open staged sheet",
  latest: "Reload candidates", priorMatches: "Previous matches", moreMatches: "Next matches",
};
const ar: typeof en = {
  heading: "ربط صف شيت", upload: "معاينة الشيت", label: "ملف الشيت", sourceKey: "عمود المطابقة في الشيت",
  candidateField: "حقل المطابقة في العناصر", layer: "الطبقة", scope: "النطاق", book: "اسم ورقة العمل (اختياري)",
  batches: "الشيتات المجهزة", row: "صف", candidates: "مطابقات", none: "لا توجد عناصر مطابقة.",
  select: "اختر العنصر المطابق", save: "إنشاء مسودة ربط", note: "اختر العنصر الصحيح قبل إنشاء المسودة.",
  previous: "الصفحة السابقة", next: "الصفحة التالية", error: "تعذّرت معالجة الشيت.", open: "فتح معاينة الشيت",
  latest: "تحديث المطابقات", priorMatches: "المطابقات السابقة", moreMatches: "المطابقات التالية",
};

export default function SheetWorkbench({ layers, profile, openDraft }: {
  layers: Layer[]; profile: Profile; openDraft: (id: string) => void;
}) {
  const { locale, copy } = usePreferences();
  const labels = locale === "ar" ? ar : en;
  const available = layers.filter(layer => scopesFor(profile, layer.layerId).length > 0);
  const [open, setOpen] = useState(false);
  const [file, setFile] = useState<File | null>(null);
  const [layerId, setLayerId] = useState(available.find(layer => layer.layerId === "cp_parcel")?.layerId ?? available[0]?.layerId ?? "");
  const [scopeId, setScopeId] = useState("");
  const [sourceKey, setSourceKey] = useState("");
  const [candidateField, setCandidateField] = useState("");
  const [worksheet, setWorksheet] = useState("");
  const [sheetId, setSheetId] = useState("");
  const [page, setPage] = useState(1);
  const [batchPage, setBatchPage] = useState(1);
  const [selected, setSelected] = useState<{ rowNo: number; feature: Candidate }>();
  const [pending, setPending] = useState(false);
  const [error, setError] = useState("");
  const dictionary = useOfficeRead<Dictionary>(open && layerId ? "layers/" + layerId + "/dictionary" : null);
  const sheets = useOfficeRead<Batch[]>(open ? "sheets/staging?page=" + batchPage : null);
  const preview = useOfficeRead<Preview>(open && sheetId ? "sheets/staging/" + sheetId + "?pageSize=6&page=" + page : null);
  const scopes = scopesFor(profile, layerId);
  const scope = scopes.find(item => item.scopeId === scopeId) ?? scopes[0];
  const fields = dictionary.data?.fields.filter(field => matchingFields.has(field.name)) ?? [];
  const match = fields.find(field => field.name === candidateField) ?? fields.find(field => field.name === "ID_sheets") ?? fields[0];

  function selectBatch(id: string) {
    setSheetId(id);
    setPage(1);
    setSelected(undefined);
    setError("");
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!file || !scope || !match || !sourceKey.trim() || pending) return;
    setPending(true);
    setError("");
    try {
      const body = new FormData();
      body.set("file", file);
      body.set("layerId", layerId);
      body.set("scopeId", scope.scopeId);
      body.set("sourceKey", sourceKey.trim());
      body.set("candidateField", match.name);
      if (worksheet.trim()) body.set("worksheet", worksheet.trim());
      const response = await sessionUpload("sheets/staging", body, crypto.randomUUID());
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        throw new Error(problem?.message ?? problem?.title ?? labels.error);
      }
      const batch = await response.json() as Pick<Batch, "importId">;
      selectBatch(batch.importId);
      if (batchPage !== 1) setBatchPage(1);
      else sheets.retry();
      setOpen(true);
    } catch (problem) { setError(problem instanceof Error ? problem.message : labels.error); }
    finally { setPending(false); }
  }

  async function create() {
    if (!selected || !sheetId || pending) return;
    setPending(true);
    setError("");
    try {
      const request = await sessionWrite<ReviewSummary>("sheets/staging/" + sheetId + "/proposals", {
        rowNo: selected.rowNo, featureId: selected.feature.featureId, baseVersion: selected.feature.version,
      });
      setSelected(undefined);
      setOpen(false);
      openDraft(request.requestId);
    } catch (problem) {
      setError(problem instanceof Error ? problem.message : labels.error);
      if (problem instanceof ApiProblem && problem.status === 409) { setSelected(undefined); preview.retry(); }
    } finally { setPending(false); }
  }

  if (!available.length) return null;
  return <details className="editor-details sheet-workbench" open={open} onToggle={event => setOpen(event.currentTarget.open)}>
    <summary>{labels.heading}</summary>
    {open && <>
      <form className="editor-tool-form" onSubmit={submit}>
        <div className="editor-fields">
          <label>{labels.layer}<select value={layerId} onChange={event => setLayerId(event.target.value)}>
            {available.map(layer => <option key={layer.layerId} value={layer.layerId}>{layer.label}</option>)}
          </select></label>
          <label>{labels.scope}<select value={scope?.scopeId ?? ""} onChange={event => setScopeId(event.target.value)}>
            {scopes.map(item => <option key={item.scopeId} value={item.scopeId}>{item.scopeCode}</option>)}
          </select></label>
        </div>
        <label>{labels.label}<input type="file" accept=".csv,.xlsx" required
          onChange={event => setFile(event.target.files?.[0] ?? null)} /></label>
        <label>{labels.sourceKey}<input required value={sourceKey} maxLength={100} dir={textDirection(sourceKey)}
          onChange={event => setSourceKey(event.target.value)} /></label>
        <label>{labels.candidateField}<select value={match?.name ?? ""} onChange={event => setCandidateField(event.target.value)}>
          {fields.map(field => <option key={field.name} value={field.name}>{field.label}</option>)}
        </select></label>
        {file?.name.toLowerCase().endsWith(".xlsx") && <label>{labels.book}<input value={worksheet}
          dir={textDirection(worksheet)} maxLength={100} onChange={event => setWorksheet(event.target.value)} /></label>}
        <button className="ui-button secondary" disabled={pending || !match}>{labels.upload}</button>
      </form>
      {Boolean(sheets.data?.length) && <details className="editor-details">
        <summary>{labels.batches}</summary>
        <ul className="workspace-list">{sheets.data?.map(item => <li key={item.importId}>
          <OfficeValue value={item.filename} /><button type="button" className="ui-button secondary" disabled={pending}
            aria-pressed={sheetId === item.importId} onClick={() => selectBatch(item.importId)}>{labels.open}</button>
        </li>)}</ul>
        {(batchPage > 1 || sheets.data?.length === 25) && <div className="editor-pages">
          <button type="button" className="ui-button secondary" disabled={batchPage === 1}
            onClick={() => setBatchPage(batchPage - 1)}>{labels.previous}</button>
          <button type="button" className="ui-button secondary" disabled={sheets.data?.length !== 25}
            onClick={() => setBatchPage(batchPage + 1)}>{labels.next}</button>
        </div>}
      </details>}
      {(dictionary.pending || preview.pending || pending) && <p className="editor-note" role="status">{copy.loading}</p>}
      {(dictionary.error || sheets.error || preview.error) && <p role="alert">{copy.unavailable}</p>}
      {preview.data && <section className="editor-details">
        <h3><OfficeValue value={preview.data.import.filename} /></h3>
        <p className="editor-note">{labels.note}</p>
        {preview.data.rows.map(row => <SheetMatches key={sheetId + "/" + row.rowNo} sheetId={sheetId}
          row={row} labels={labels} pending={pending} selected={selected?.rowNo === row.rowNo ? selected.feature.featureId : undefined}
          select={feature => setSelected({ rowNo: row.rowNo, feature })} />)}
        <div className="editor-pages">
          {page > 1 && <button type="button" className="ui-button secondary" onClick={() => {
            setPage(page - 1); setSelected(undefined);
          }}>{labels.previous}</button>}
          {page * 6 < preview.data.import.total && <button type="button" className="ui-button secondary" onClick={() => {
            setPage(page + 1); setSelected(undefined);
          }}>{labels.next}</button>}
          <button type="button" className="ui-button secondary" disabled={pending} onClick={() => { setSelected(undefined); preview.retry(); }}>
            {labels.latest}</button>
        </div>
        <button type="button" className="ui-button primary" onClick={() => void create()} disabled={!selected || pending}>{labels.save}</button>
      </section>}
      {error && <p role="alert" className="inline-status">{error}</p>}
    </>}
  </details>;
}

function SheetMatches({ row, sheetId, labels, pending, selected, select }: {
  row: Row; sheetId: string; labels: typeof en; pending: boolean; selected?: string; select: (feature: Candidate) => void;
}) {
  const [page, setPage] = useState(1);
  const { copy } = usePreferences();
  const remote = useOfficeRead<Row>(page > 1 ? "sheets/staging/" + sheetId + "/rows/" + row.rowNo + "/matches?page=" + page : null);
  const matches = page === 1 ? row : remote.data;
  return <fieldset className="sheet-candidates" disabled={pending}>
    <legend>{labels.row} <bdi dir="ltr">{row.rowNo}</bdi> · <OfficeValue value={row.matchValue} /> · {row.candidateCount} {labels.candidates}</legend>
    <dl className="data-list">{Object.entries(row.values).map(([key, value]) => <div key={key}>
      <dt><OfficeValue value={key} /></dt><dd><OfficeValue value={value} /></dd>
    </div>)}</dl>
    {remote.pending && <p role="status">{copy.loading}</p>}
    {remote.error && <p role="alert">{copy.unavailable}</p>}
    {matches?.candidateCount === 0 && <p className="editor-note">{labels.none}</p>}
    {matches?.candidates.map(match => <label key={match.featureId} className="sheet-candidate">
      <input type="radio" name="sheet-candidate" checked={selected === match.featureId} onChange={() => select(match)} />
      <OfficeValue value={match.label} /><OfficeValue value={match.district} />
      <bdi dir="ltr" className="technical">{match.featureId.slice(0, 8)}</bdi>
    </label>)}
    {(page > 1 || row.candidateCount > 20) && <div className="editor-pages">
      <button type="button" className="ui-button secondary" disabled={page === 1} onClick={() => setPage(page - 1)}>{labels.priorMatches}</button>
      <bdi dir="ltr">{page}</bdi>
      <button type="button" className="ui-button secondary" disabled={remote.pending || page * 20 >= (matches?.candidateCount ?? 0)}
        onClick={() => setPage(page + 1)}>{labels.moreMatches}</button>
    </div>}
  </fieldset>;
}
