
"use client";

import { zipSync } from "fflate";

import dynamic from "next/dynamic";
import Link from "next/link";
import { useRef, useState, type FormEvent } from "react";
import { toast } from "sonner";
import { ApiProblem, sessionUpload, sessionWrite } from "../lib/session-client";
import { managedFields, textDirection, workspaceRoles, type Locale, type Profile } from "../lib/workspace";
import { readOffice, useOfficeRead } from "../office/data";
import { OfficeValue } from "../office/presentation";
import type { Dictionary, Layer } from "../office/types";
import { usePreferences } from "../preferences";
import { importCopy, type ImportCopy } from "./copy";
import { jobPath, type Row, type Staging } from "./model";
import "./imports.css";

const PreviewMap = dynamic(() => import("./preview-map"), { ssr: false });
const emptyRows: Row[] = [];
const pageSize = 12;

export default function ImportWorkbench({ profile, layers, initialJob }: {
  profile: Profile; layers: Layer[]; initialJob?: string;
}) {
  const { locale, copy } = usePreferences();
  const labels = importCopy(locale);
  const [selected, setSelected] = useState(initialJob);
  const [jobPage, setJobPage] = useState(1);
  const [rowPage, setRowPage] = useState(1);
  const [focused, setFocused] = useState<number | null>(null);
  const [record, setRecord] = useState<Staging>();
  const [confirmed, setConfirmed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const active = useRef(false);
  const jobs = useOfficeRead<Staging[]>("imports?page=" + jobPage);
  const saved = useOfficeRead<Staging>(selected ? jobPath(selected) : null);
  const job = record?.jobId === selected ? record ?? saved.data : saved.data;
  const preview = useOfficeRead<Row[]>(job?.total && job.status !== "queued" && job.status !== "failed"
    ? jobPath(job.jobId) + "/rows?pageSize=" + pageSize + "&page=" + rowPage : null);
  const dictionary = useOfficeRead<Dictionary>(job?.targetLayerId && job.status === "preview_ready"
    ? "layers/" + job.targetLayerId + "/dictionary" : null);
  const canUpload = profile.grants.some(grant => grant.action === "ProposeEdit");
  const canEdit = job?.requestedBy === profile.id && profile.grants.some(grant => grant.action === "ProposeEdit"
    && grant.layerId === job.authorityLayerId && grant.scopeId === job.scopeId);
  const rowData = preview.data ?? emptyRows;

  function choose(id: string) {
    setSelected(id);
    setRecord(undefined);
    setRowPage(1);
    setFocused(null);
    setConfirmed(false);
    const url = new URL(location.href);
    url.searchParams.set("job", id);
    history.replaceState(null, "", url);
  }

  function update(next: Staging) {
    if (next.jobId !== selected) choose(next.jobId);
    setRecord(next);
    setConfirmed(false);
    preview.retry();
    jobs.retry();
  }

  async function run(action: () => Promise<void>) {
    if (active.current) return;
    active.current = true;
    setBusy(true);
    setError("");
    try { await action(); }
    catch (problem) {
      const msg = problem instanceof Error ? problem.message : labels.error;
      setError(msg);
      toast.error(msg);
      if (problem instanceof ApiProblem && problem.status === 409) { setRecord(undefined); saved.retry(); }
    } finally { active.current = false; setBusy(false); }
  }

  async function decode(target: Staging, srid?: number, encoding?: string, layerName?: string) {
    const path = jobPath(target.jobId);
    const submit = (revision: number) => sessionWrite<Staging>(path + "/decode", {
      revision, sourceSrid: srid, encoding, layerName,
    });
    const fresh = await readOffice<Staging>(path);
    try {
      return await submit(fresh.revision);
    } catch (problem) {
      if (!(problem instanceof ApiProblem) || problem.status !== 409) throw problem;
      const latest = await readOffice<Staging>(path);
      try {
        return await submit(latest.revision);
      } catch (retry) {
        if (!(retry instanceof ApiProblem) || retry.status !== 409) throw retry;
        throw new ApiProblem(409, locale === "ar"
          ? "اتغيّر طلب الاستيراد مرة تانية. حدّث المعاينة وحاول من جديد."
          : "This import changed again. Refresh the preview and try again.");
      }
    }
  }

  function upload(form: FormData, key: string) {
    void run(async () => {
      const response = await sessionUpload("imports", form, key);
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        throw new Error(problem?.title ?? labels.error);
      }
      const uploaded = await response.json() as Staging;
      choose(uploaded.jobId);
      setRecord(uploaded);
      if (uploaded.status === "queued" && !uploaded.total) {
        const decoded = await decode(uploaded);
        update(decoded);
        if (decoded.status === "preview_ready") toast.success(labels.preview_ready);
        else if (decoded.errors?.length) toast.error(decoded.errors[0]);
      } else {
        jobs.retry();
        toast.success(labels.committed);
      }
    });
  }

  return <div className="import-workbench">
    <header className="role-heading"><h1>{labels.title}</h1>
      <button type="button" className="ui-button secondary" disabled={busy} onClick={() => {
        setRecord(undefined); setError(""); jobs.retry(); saved.retry(); preview.retry();
      }}>{copy.refresh}</button>
    </header>
    <div className="import-layout">
      <div className="import-panel">
        {canUpload && <details className="import-group" open={!selected ? true : undefined}>
          <summary>{labels.upload}</summary>
          <UploadForm layers={layers} profile={profile} locale={locale} labels={labels} busy={busy} upload={upload} />
        </details>}
        <section className="import-group" aria-label={labels.jobs}>
          <h2>{labels.jobs}</h2>
          {jobs.pending && <p role="status">{copy.loading}</p>}
          {jobs.error && <p role="alert">{copy.unavailable}</p>}
          {jobs.data?.length === 0 && <p className="import-muted">{labels.noJobs}</p>}
          <ul className="import-jobs">{jobs.data?.map(row => <li key={row.jobId}>
            <button type="button" disabled={busy} aria-pressed={row.jobId === selected} onClick={() => { setError(""); choose(row.jobId); }}>
              <strong><OfficeValue value={row.filename} /></strong>
              <span className="review-badge">{labels[row.status]}</span>
            </button>
          </li>)}</ul>
          <Pager labels={labels} page={jobPage} next={jobs.data?.length === 20} busy={busy} select={setJobPage} />
        </section>
        {!job && (saved.error ? <p role="alert">{copy.unavailable}</p> : saved.pending
          ? <p role="status">{copy.loading}</p> : <p className="import-muted">{labels.noSelection}</p>)}
        {job && <section className="import-preview">
          <div className="import-row">
            <h2><OfficeValue value={job.filename} /></h2><span className="review-badge">{labels[job.status]}</span>
          </div>
          <p className="import-muted"><OfficeValue value={job.layerName ?? layers.find(layer => layer.layerId === job.targetLayerId)?.label
            ?? job.targetLayerId} />
            {job.geometryType && <> · <bdi dir="ltr">{job.geometryType}</bdi></>}
            {job.sourceCrs && <> · <bdi dir="ltr">EPSG:{job.sourceCrs}</bdi></>}
            {job.encoding && <> · <bdi dir="ltr">{job.encoding}</bdi></>}
          </p>
          {job.droppedDimensions && <p className="import-muted">{labels.dimensions}</p>}
          {job.errors?.map(message => <p role="alert" key={message} className="inline-status">{message}</p>)}
          {canEdit && ["queued", "preview_ready", "failed"].includes(job.status) && <details className="import-group"
            open={!job.sourceCrs || !job.encoding ? true : undefined}>
            <summary>{labels.metadata}</summary>
            <MetadataForm key={job.jobId + job.revision} job={job} labels={labels} busy={busy}
              submit={(srid, encoding, gdbLayer) => void run(async () => {
                const decoded = await decode(job, srid, encoding, gdbLayer);
                update(decoded);
                if (decoded.status === "preview_ready") toast.success(labels.preview_ready);
                else if (decoded.errors?.length) toast.error(decoded.errors[0]);
              })} />
          </details>}
          {job.total !== null && <dl className="import-counts" aria-label={labels.totals}>
            <div><dt>{labels.all}</dt><dd>{job.total}</dd></div>
            <div><dt>{labels.ready}</dt><dd>{job.accepted}{job.replacing ? ` (${labels.replacing}: ${job.replacing})` : ""}</dd></div>
            <div><dt>{labels.rejected}</dt><dd>{job.rejected}</dd></div>
            <div><dt>{labels.duplicate}</dt><dd>{job.duplicate}</dd></div>
          </dl>}
          {canEdit && job.status === "preview_ready" && (dictionary.error ? <p role="alert">{copy.unavailable}</p>
            : !job.targetLayerId || dictionary.data ? <MappingForm key={job.jobId + ":" + job.revision} job={job} dictionary={dictionary.data}
              busy={busy} labels={labels} apply={(mapping, keyField, labelField) => void run(async () => {
                const next = await sessionWrite<Staging>(jobPath(job.jobId) + "/mapping", {
                  revision: job.revision, mapping, keyField, labelField,
                }, "PUT");
                update(next);
                toast.success(labels.saveMapping);
              })} /> : <p role="status">{copy.loading}</p>)}
          {preview.error && <p role="alert">{copy.unavailable}</p>}
          {preview.pending && <p role="status">{copy.loading}</p>}
          {rowData.length > 0 && <section aria-label={labels.rows} className="import-rows">
            <h3>{labels.rows}</h3>
            <div className="review-table-frame">
              <table><thead><tr><th scope="col">{labels.row}</th><th scope="col">{labels.tableState}</th>
                <th scope="col">{labels.view}</th></tr></thead>
              <tbody>{rowData.map(row => <tr key={row.sourceRow} data-state={row.status}>
                <th scope="row">
                  {row.geometry ? <button type="button" className="ui-button secondary" aria-label={labels.focus + " " + row.sourceRow}
                    aria-pressed={focused === row.sourceRow} onClick={() => setFocused(focused === row.sourceRow ? null : row.sourceRow)}>
                    <bdi dir="ltr">{row.sourceRow}</bdi></button> : <bdi dir="ltr">{row.sourceRow}</bdi>}
                </th>
                <td>{labels[row.status]}{row.matchedFeatureId ? ` (${labels.replacing})` : ""}{row.errors.map(error => <p key={error} className="import-muted">{error}</p>)}</td>
                <td><details><summary>{labels.view}</summary>
                  <dl className="data-list">{Object.entries(row.mapped ?? row.source).map(([key, value]) => <div key={key}>
                    <dt><OfficeValue value={key} /></dt><dd><OfficeValue value={value} /></dd>
                  </div>)}</dl>
                </details></td>
              </tr>)}</tbody></table>
            </div>
            <Pager labels={labels} page={rowPage} next={rowPage * pageSize < (job.total ?? 0)} busy={busy}
              select={page => { setFocused(null); setRowPage(page); }} />
          </section>}
          {canEdit && job.status === "preview_ready" && job.configured && job.accepted > 0 && <div className="import-submit">
            <label><input type="checkbox" checked={confirmed} onChange={event => setConfirmed(event.target.checked)} />{labels.verify}</label>
            <button type="button" className="ui-button primary" disabled={busy || !confirmed} onClick={() => void run(async () => {
              const submitted = await sessionWrite<Staging>(jobPath(job.jobId) + "/submit", { revision: job.revision });
              update(submitted);
              toast.success(labels.submitted);
              window.dispatchEvent(new Event("acud:work-updated"));
            })}>
              {labels.submit}
            </button>
          </div>}
          {job.reviewId && <p>
            {profile.roles.includes(workspaceRoles.review)
              ? <Link className="ui-button secondary" href={"/workspace/review?request=" + job.reviewId}>{labels.openReview}</Link>
              : <>{labels.reviewLink} <bdi dir="ltr" className="technical">{job.reviewId}</bdi></>}
          </p>}
          {job.publishedLayerId && <p>{labels.layer} <bdi dir="ltr" className="technical">{job.publishedLayerId}</bdi></p>}
          {canEdit && job.status === "rejected" && <button className="ui-button primary" disabled={busy}
            type="button" onClick={() => void run(async () => {
              const next = await sessionWrite<Staging>(jobPath(job.jobId) + "/retry", { clientJobId: crypto.randomUUID() });
              update(next);
              update(await decode(next, job.sourceCrs ? Number(job.sourceCrs) : undefined, job.encoding ?? undefined));
            })}>{labels.retry}</button>}
        </section>}
        {busy && <p role="status" className="import-muted">{copy.loading}</p>}
        {error && <p role="alert" className="inline-status">{error}</p>}
      </div>
      <PreviewMap rows={rowData} focused={focused} />
    </div>
  </div>;
}

function UploadForm({ layers, profile, locale, labels, busy, upload }: {
  layers: Layer[]; profile: Profile; locale: Locale; labels: ImportCopy; busy: boolean; upload: (form: FormData, key: string) => void;
}) {
  const available = layers.filter(layer => profile.grants.some(grant => grant.layerId === layer.layerId && grant.action === "ProposeEdit"));
  const [mode, setMode] = useState<"append" | "replace" | "new">("append");
  const newLayer = mode === "new";
  const [name, setName] = useState("");
  const [layer, setLayer] = useState(available.find(layer => layer.layerId === "cp_parcel")?.layerId ?? available[0]?.layerId ?? "");
  const [bundling, setBundling] = useState(false);
  const scopes = profile.grants.filter(grant => grant.layerId === layer && grant.action === "ProposeEdit");
  const key = useRef<string | null>(null);
  const formRef = useRef<HTMLFormElement>(null);
  const folderInputRef = useRef<HTMLInputElement>(null);

  function buildFormData(sourceForm: HTMLFormElement) {
    const form = new FormData(sourceForm);
    if (!newLayer) form.set("targetLayerId", layer);
    if (mode === "replace") form.set("replaceMatching", "true");
    else form.delete("replaceMatching");
    return form;
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || bundling) return;
    const form = buildFormData(event.currentTarget);
    const files = form.getAll("file").filter((item): item is File => item instanceof File && Boolean(item.name));
    const extensions = /\.(shp|shx|dbf|prj|cpg)$/i;
    const ar = locale === "ar";
    if (!files.length) {
      toast.error(ar ? "اختر ملفًا مكانيًا للرفع." : "Choose a spatial file to upload.");
      return;
    }
    if (files.some(file => extensions.test(file.name)) || files.length > 1) {
      const shp = files.find(file => /\.shp$/i.test(file.name));
      const stem = shp?.name.slice(0, -4);
      const names = new Set(files.map(file => file.name.toLowerCase()));
      if (!stem || names.size !== files.length
        || !files.every(file => extensions.test(file.name) && file.name.slice(0, -4).toLowerCase() === stem.toLowerCase())
        || ![".dbf", ".shx"].every(ext => names.has(stem.toLowerCase() + ext))) {
        toast.error(ar ? "اختر مجموعة Shapefile واحدة بنفس الاسم تشمل SHP وDBF وSHX."
          : "Choose one Shapefile with matching SHP, DBF and SHX files.");
        return;
      }
      if (files.reduce((bytes, file) => bytes + file.size, 0) > 250 * 1024 * 1024) {
        toast.error(ar ? "إجمالي حجم الملفات يتجاوز 250 ميجابايت." : "The files exceed the 250 MiB upload limit.");
        return;
      }
      setBundling(true);
      try {
        const entries: Record<string, Uint8Array> = {};
        for (const file of files) entries[stem + file.name.slice(-4).toLowerCase()] = new Uint8Array(await file.arrayBuffer());
        form.set("file", new File([new Uint8Array(zipSync(entries, { level: 1 }))], stem + ".zip", { type: "application/zip" }));
      } catch {
        toast.error(labels.error);
        return;
      } finally {
        setBundling(false);
      }
    }
    key.current ??= crypto.randomUUID();
    upload(form, key.current);
  }

  async function handleGdbFolder(fileList: FileList | null) {
    if (!fileList?.length || !formRef.current) return;
    if (!formRef.current.reportValidity()) {
      if (folderInputRef.current) folderInputRef.current.value = "";
      return;
    }
    const rawFiles = Array.from(fileList).filter(file => {
      const rel = (file.webkitRelativePath || file.name).replaceAll("\\", "/");
      const base = rel.split("/").pop()?.toLowerCase() ?? "";
      return rel && !rel.includes("__MACOSX/") && !base.startsWith("._") && base !== ".ds_store"
        && base !== "thumbs.db" && !base.endsWith(".lock");
    });
    const hasGdbContent = rawFiles.some(file => {
      const rel = (file.webkitRelativePath || file.name).toLowerCase();
      return rel.endsWith(".gdbtable") || rel.includes(".gdb/");
    });
    if (!rawFiles.length || !hasGdbContent) {
      toast.error(labels.gdbInvalidFolder);
      if (folderInputRef.current) folderInputRef.current.value = "";
      return;
    }
    setBundling(true);
    try {
      const firstRel = (rawFiles[0].webkitRelativePath || rawFiles[0].name).replaceAll("\\", "/");
      const segments = firstRel.split("/").filter(Boolean);
      const gdbSegment = segments.find(seg => seg.toLowerCase().endsWith(".gdb"))
        ?? `${(segments[0] || "dataset").replace(/\.gdb$/i, "")}.gdb`;
      const entries: Record<string, Uint8Array> = {};
      for (const file of rawFiles) {
        const rel = (file.webkitRelativePath || file.name).replaceAll("\\", "/").replace(/^\/+/, "");
        const parts = rel.split("/").filter(Boolean);
        const zipPath = rel.toLowerCase().includes(".gdb/")
          ? rel
          : `${gdbSegment}/${parts.length > 1 ? parts.slice(1).join("/") : file.name}`;
        entries[zipPath] = new Uint8Array(await file.arrayBuffer());
      }
      const zipped = zipSync(entries, { level: 1 });
      const zipFile = new File([new Uint8Array(zipped)], `${gdbSegment}.zip`, { type: "application/zip" });
      const form = buildFormData(formRef.current);
      form.set("file", zipFile);
      upload(form, crypto.randomUUID());
    } catch {
      toast.error(labels.gdbInvalidFolder);
    } finally {
      if (folderInputRef.current) folderInputRef.current.value = "";
      setBundling(false);
    }
  }

  return <form ref={formRef} className="import-form" onSubmit={submit} onChange={() => { key.current = null; }}>
    <fieldset disabled={busy || bundling}>
      <div className="import-fields">
        <label>{labels.mode}<select value={mode} onChange={event => setMode(event.target.value as "append" | "replace" | "new")}>
          <option value="append">{labels.append}</option>
          <option value="replace">{labels.replace}</option>
          <option value="new">{labels.create}</option>
        </select></label>
        <label>{newLayer ? labels.authority : labels.target}<select name="authorityLayerId" value={layer}
          onChange={event => setLayer(event.target.value)}>
          {available.map(layer => <option key={layer.layerId} value={layer.layerId}>{layer.label}</option>)}
        </select></label>
        <input type="hidden" name="scopeId" value={scopes[0]?.scopeId ?? ""} />
      </div>
      {newLayer && <>
        <div className="import-fields">
          <label>{labels.layerName}<input name="layerName" required maxLength={100} dir={textDirection(name)} value={name}
            onChange={event => setName(event.target.value)} /></label>
          <label>{labels.key}<input name="layerKey" required maxLength={32} pattern="[a-z][a-z0-9_]*" dir="ltr" /></label>
          <label>{labels.color}<input type="color" name="stroke" defaultValue="#4f7fac" /></label>
        </div>
        <label className="import-check"><input type="checkbox" name="inheritReaders" value="true" />{labels.readers}</label>
      </>}
      <label>{labels.file}<input type="file" name="file" multiple
        accept=".zip,.rar,.shp,.dbf,.shx,.prj,.cpg,.dwg,.dxf,.geojson,.json,.gpkg,.kml,.kmz,application/zip,application/vnd.rar,application/x-rar-compressed,application/geo+json,application/json,application/geopackage+sqlite3,application/vnd.google-earth.kml+xml,application/vnd.google-earth.kmz" /></label>
      <input ref={folderInputRef} type="file" hidden multiple
        {...({ webkitdirectory: "", directory: "" } as Record<string, string>)}
        onChange={event => void handleGdbFolder(event.currentTarget.files)} />
      <p className="import-muted">{labels.zipHelp}</p>
      <div className="import-actions">
        <button className="ui-button primary" disabled={!layer || !scopes.length || bundling}>{labels.upload}</button>
        <button className="ui-button secondary" type="button" disabled={!layer || !scopes.length || bundling}
          onClick={() => folderInputRef.current?.click()}>{bundling ? labels.bundlingGdb : labels.selectGdbFolder}</button>
      </div>
    </fieldset>
  </form>;
}

function MetadataForm({ job, labels, busy, submit }: {
  job: Staging; labels: ImportCopy; busy: boolean; submit: (srid?: number, encoding?: string, layerName?: string) => void;
}) {
  const [srid, setSrid] = useState(job.sourceCrs ?? "");
  const [encoding, setEncoding] = useState(job.encoding ?? "");
  const [gdbLayer, setGdbLayer] = useState("");
  return <form className="import-form" onSubmit={event => {
    event.preventDefault();
    submit(srid ? Number(srid) : undefined, encoding || undefined, gdbLayer.trim() || undefined);
  }}>
    <p className="import-muted">{labels.metadataHelp}</p>
    <div className="import-fields">
      <label>{labels.epsg}<input type="number" value={srid} min="1" max="999999" dir="ltr" step="1"
        onChange={event => setSrid(event.target.value)} /></label>
      <label>{labels.encoding}<select value={encoding} onChange={event => setEncoding(event.target.value)}>
        <option value="">{labels.auto}</option>
        {["UTF-8", "CP1256", "CP1252", "ISO-8859-6", "CP437"].map(option => <option key={option}>{option}</option>)}
      </select></label>
      <label>{labels.gdbLayer}<input type="text" value={gdbLayer} maxLength={100} dir="ltr"
        onChange={event => setGdbLayer(event.target.value)} /></label>
    </div>
    <button className="ui-button secondary" disabled={busy}>{labels.decode}</button>
  </form>;
}

function initialMapping(job: Staging, names: string[]) {
  const mapped = Object.fromEntries(Object.entries(job.mapping).map(([target, source]) => [source, target]));
  if (job.configured) return mapped;
  return Object.fromEntries(job.fields.map((field, index) => {
    const suggestion = field.name.toLowerCase().replace(/[^a-z0-9_]/g, "_");
    const normalized = /^[a-z]/.test(suggestion) && !managedFields.has(suggestion) && suggestion !== "objectid" && suggestion !== "shape"
      ? suggestion : "field_" + (index + 1);
    return [field.name, job.targetLayerId ? names.find(name => name.toLowerCase() === field.name.toLowerCase()) ?? "" : normalized];
  }));
}

function MappingForm({ job, dictionary, labels, busy, apply }: {
  job: Staging; dictionary?: Dictionary; labels: ImportCopy; busy: boolean;
  apply: (mapping: Record<string, string>, keyField: string | null, labelField: string | null) => void;
}) {
  const names = dictionary?.fields.filter(field => !managedFields.has(field.name)).map(field => field.name) ?? [];
  const [fields, setFields] = useState(() => initialMapping(job, names));
  const [key, setKey] = useState(job.keyField ?? "");
  const [label, setLabel] = useState(job.labelField ?? "");
  const [error, setError] = useState(false);
  const selected = Object.entries(fields).filter(([, value]) => value.trim()).map(([source, target]) => [target.trim(), source]);
  const targets = [...new Set(selected.map(([target]) => target))];
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (targets.length !== selected.length) { setError(true); return; }
    setError(false);
    apply(Object.fromEntries(selected), targets.includes(key) ? key : null, targets.includes(label) ? label : null);
  }
  return <form className="import-group import-form" onSubmit={submit}>
    <h3>{labels.mapping}</h3>
    <div className="review-table-frame">
      <table><thead><tr><th scope="col">{labels.source}</th><th scope="col">{labels.type}</th><th scope="col">{labels.destination}</th></tr></thead>
      <tbody>{job.fields.map(field => <tr key={field.name}><th scope="row"><OfficeValue value={field.name} /></th>
        <td>{field.type}</td><td>{job.targetLayerId
          ? <select aria-label={labels.destination + " " + field.name} value={fields[field.name] ?? ""}
            onChange={event => setFields(previous => ({ ...previous, [field.name]: event.target.value }))}>
            <option value="">{labels.ignore}</option>{names.map(name => <option key={name}>{name}</option>)}
          </select>
          : <input aria-label={labels.destination + " " + field.name} value={fields[field.name] ?? ""} maxLength={40}
            pattern="[a-z][a-z0-9_]*" dir="ltr"
            onChange={event => setFields(previous => ({ ...previous, [field.name]: event.target.value }))} />}</td></tr>)}</tbody>
      </table>
    </div>
    <div className="import-fields">
      <label>{labels.business}<select value={targets.includes(key) ? key : ""} onChange={event => setKey(event.target.value)}>
        <option value="">{labels.none}</option>{targets.map(name => <option key={name}>{name}</option>)}
      </select></label>
      {!job.targetLayerId && <label>{labels.label}<select value={targets.includes(label) ? label : ""}
        onChange={event => setLabel(event.target.value)}>
        <option value="">{labels.none}</option>{targets.map(name => <option key={name}>{name}</option>)}
      </select></label>}
    </div>
    {error && <p role="alert">{labels.mappingError}</p>}
    <button className="ui-button secondary" disabled={busy}>{labels.saveMapping}</button>
  </form>;
}

export function Pager({ labels, page, next, busy, select }: {
  labels: ImportCopy; page: number; next: boolean; busy: boolean; select: (page: number) => void;
}) {
  if (page === 1 && !next) return null;
  return <div className="import-row">
    <button className="ui-button secondary" type="button" disabled={busy || page === 1} onClick={() => select(page - 1)}>{labels.pageBack}</button>
    <bdi dir="ltr">{page}</bdi>
    <button className="ui-button secondary" type="button" disabled={busy || !next} onClick={() => select(page + 1)}>{labels.pageNext}</button>
  </div>;
}
