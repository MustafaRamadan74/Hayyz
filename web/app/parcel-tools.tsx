"use client";

import { useState, type FormEvent } from "react";
import { sessionPost } from "./lib/session-client";
import type { Profile } from "./lib/workspace";
import { useOfficeRead } from "./office/data";
import type { SearchPage } from "./office/types";
import { usePreferences } from "./preferences";

type Match = { featureId: string; label: string; district: string | null; layerId: string };
type Evidence = { featureId: string; title: string; path: string; featureVersion: number };
type Answer = { status: string; facts?: Record<string, string>; matches?: Match[]; sources?: Evidence[] };
type Layout = {
  layoutId: string; featureId: string; scopeId: string; ownerId: string; title: string; version: number;
  publishedVersion: number | null; extent: number[]; geometry: { coordinates: number[][][][] }; legend: string;
};

const plotWidth = 520;
const plotHeight = 360;

function Preview({ layout }: { layout: Layout }) {
  const [left, bottom, right, top] = layout.extent;
  const scale = Math.min(plotWidth / (right - left), plotHeight / (top - bottom));
  const dx = (plotWidth - (right - left) * scale) / 2;
  const dy = (plotHeight - (top - bottom) * scale) / 2;
  const path = layout.geometry.coordinates.map(polygon => polygon.map(ring => ring.map(([x, y], i) =>
    (i ? "L" : "M") + (dx + (x - left) * scale) + " " + (dy + (top - y) * scale)).join("") + "Z").join("")).join("");
  return <figure dir="ltr">
    <figcaption><bdi>{layout.title}</bdi> · v{layout.version}</figcaption>
    <svg viewBox={`0 0 ${plotWidth} ${plotHeight}`} role="img" aria-label={layout.title} style={{ width: "100%", maxWidth: "38rem" }}>
      <path d={path} fill="#b3dbcb" fillRule="evenodd" stroke="#245a49" strokeWidth="2" />
      <text x={plotWidth - 40} y="30" fill="currentColor">↑ N</text>
    </svg>
    <p>EPSG:22992 · <bdi>{layout.legend}</bdi> · {(plotWidth / scale).toFixed(1)} m</p>
  </figure>;
}

export default function ParcelTools({ profile }: { profile: Profile }) {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const [parcel, setParcel] = useState("");
  const [question, setQuestion] = useState("");
  const [title, setTitle] = useState("");
  const [answer, setAnswer] = useState<Answer>();
  const [layout, setLayout] = useState<Layout>();
  const [layoutId, setLayoutId] = useState("");
  const [notice, setNotice] = useState("");
  const [pending, setPending] = useState(false);
  const assistant = profile.grants.some(grant => grant.action === "UseAssistant");
  const layouts = profile.grants.filter(grant => grant.action === "ManageLayout");
  const canPublish = profile.grants.some(grant => grant.action === "PublishLayout");
  const canExport = profile.grants.some(grant => grant.action === "Export");
  const feature = answer?.sources?.[0];
  const search = useOfficeRead<Pick<Layout, "layoutId" | "title" | "version">[]>("layouts");
  const parcelDirectory = useOfficeRead<SearchPage>("features?page=1&pageSize=30");
  const [selectedFeatureId, setSelectedFeatureId] = useState("");

  async function ask(selected?: string) {
    setPending(true);
    setNotice("");
    try {
      const response = await sessionPost("assistant/ask", { parcel, question, featureId: selected });
      if (!response.ok) throw new Error();
      setAnswer(await response.json() as Answer);
    } catch {
      setNotice(ar ? "تعذّر البحث في المصادر." : "Could not read the evidence.");
    } finally { setPending(false); }
  }

  async function load(id: string) {
    setNotice("");
    try {
      const response = await fetch("/api/v1/layouts/" + encodeURIComponent(id), { cache: "no-store" });
      if (!response.ok) throw new Error();
      const record = await response.json() as Layout;
      setLayout(record);
      setTitle(record.title);
    } catch {
      setNotice(ar ? "اللوحة غير متاحة." : "The layout is unavailable.");
    }
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const scopeId = layout?.scopeId ?? String(form.get("scope"));
    const featureId = layout?.featureId ?? (String(form.get("featureId") || "") || feature?.featureId);
    const values = String(form.get("extent") ?? "").trim();
    const extent = values ? values.split(/[,\s]+/).map(Number) : undefined;
    setPending(true);
    try {
      const response = await sessionPost(layout ? "layouts/" + layout.layoutId : "layouts", {
        title, featureId, scopeId, extent, expectedVersion: layout?.version,
      }, layout ? "PUT" : "POST");
      if (!response.ok) throw new Error();
      const record = await response.json() as Layout;
      setLayout(record);
      search.retry();
      setNotice(ar ? "تم حفظ مسودة اللوحة." : "Layout draft saved.");
    } catch {
      setNotice(ar ? "تعذّر الحفظ. راجع صلاحية النطاق والإصدار." : "Could not save. Check the scope grant and draft version.");
    } finally { setPending(false); }
  }

  async function confirm(action: "publish" | "export") {
    if (!layout || !window.confirm(action === "publish"
      ? (ar ? "تنشر هذا الإصدار؟" : "Publish this version?")
      : (ar ? "تصدّر هذا الإصدار؟" : "Export this version?"))) return;
    setPending(true);
    try {
      const response = await sessionPost("layouts/" + layout.layoutId + "/" + action, { version: layout.version, confirm: true });
      if (!response.ok) throw new Error();
      if (action === "export") {
        const url = URL.createObjectURL(await response.blob());
        const anchor = document.createElement("a");
        anchor.href = url;
        anchor.download = "ACUD-layout-v" + layout.version + ".pdf";
        anchor.click();
        setTimeout(() => URL.revokeObjectURL(url), 1500);
      } else {
        setLayout({ ...layout, publishedVersion: layout.version });
        search.retry();
      }
      setNotice(action === "publish" ? (ar ? "تم النشر." : "Published.") : (ar ? "بدأ التنزيل." : "Download started."));
    } catch {
      setNotice(ar ? "تعذّر إتمام الإجراء." : "Could not complete the action.");
    } finally { setPending(false); }
  }

  return <div className="office-panel">
    <p role="status">{notice}</p>
    {assistant && <section>
      <h1>{ar ? "المساعد وأدلة القطعة" : "Assistant and parcel evidence"}</h1>
      <form className="ui-form" onSubmit={event => { event.preventDefault(); void ask(); }}>
        <label>{ar ? "رقم القطعة أو الحي" : "Parcel number or district"}
          <input required maxLength={100} value={parcel} onChange={event => setParcel(event.target.value)} /></label>
        <label>{ar ? "السؤال" : "Question"} <textarea required maxLength={2000} value={question}
          onChange={event => setQuestion(event.target.value)} /></label>
        <button className="ui-button primary" disabled={pending}>{ar ? "ابحث في الأدلة" : "Find evidence"}</button>
      </form>
      {answer?.status === "ChooseParcel" && <fieldset><legend>{ar ? "حدد القطعة والحي" : "Choose a parcel and district"}</legend>
        {answer.matches?.map(match => <button key={match.featureId} type="button" className="ui-button secondary"
          onClick={() => void ask(match.featureId)}><bdi>{match.label} · {match.district}</bdi></button>)}</fieldset>}
      {answer?.status === "NoEvidence" && <p>{ar ? "لا توجد أدلة متاحة في نطاقك." : "No evidence is available in your scope."}</p>}
      {answer?.status === "NeedsConfiguration" && <p>{ar ? "المساعد يحتاج إعداد النموذج المعتمد." : "The assistant needs an approved model configuration."}</p>}
      {answer?.facts && <dl>{Object.entries(answer.facts).map(([field,value]) => <div key={field}><dt>{field}</dt><dd dir="auto">{value}</dd></div>)}</dl>}
      {feature && <a href={feature.path} target="_blank" rel="noreferrer"><bdi>{feature.title} · v{feature.featureVersion}</bdi></a>}
    </section>}
    <section>
      <h2>{ar ? "لوحات الخرائط" : "Map layouts"}</h2>
      <ul className="office-results">{search.data?.map(row => <li key={row.layoutId}>
        <button type="button" className="ui-button secondary" onClick={() => void load(row.layoutId)}><bdi>{row.title}</bdi></button>
      </li>)}</ul>
      <form className="ui-form" onSubmit={event => { event.preventDefault(); void load(layoutId); }}>
        <label>{ar ? "معرّف اللوحة" : "Layout ID"} <input value={layoutId} onChange={event => setLayoutId(event.target.value)} required /></label>
        <button className="ui-button secondary">{ar ? "فتح" : "Open"}</button>
      </form>
      {layouts.length > 0 && (!layout || layout.ownerId === profile.id) && <form className="ui-form" onSubmit={save}>
        {!layout && <>
          <label>{ar ? "القطعة المرجعية للوحة" : "Target parcel for layout"}
            <select
              name="featureId"
              value={selectedFeatureId || feature?.featureId || parcelDirectory.data?.items[0]?.featureId || ""}
              onChange={e => setSelectedFeatureId(e.target.value)}
              required
            >
              {feature && <option value={feature.featureId}>{feature.title}</option>}
              {parcelDirectory.data?.items.map(p => (
                <option key={p.featureId} value={p.featureId}>
                  {p.label}{p.district ? ` — ${p.district}` : ""}
                </option>
              ))}
            </select>
          </label>
          <label>{ar ? "النطاق" : "Scope"} <select name="scope" required>
            {layouts.filter((value,index)=>layouts.findIndex(other=>other.scopeId===value.scopeId)===index)
              .map(grant=><option key={grant.scopeId} value={grant.scopeId}>{grant.scopeCode}</option>)}
          </select></label>
        </>}
        <label>{ar ? "عنوان اللوحة" : "Layout title"} <input maxLength={200} required value={title} onChange={event => setTitle(event.target.value)} /></label>
        <label>{ar ? "حدود العرض EPSG:22992 (اختياري)" : "Display extent in EPSG:22992 (optional)"}
          <input name="extent" key={layout?.version} defaultValue={layout?.extent.join(", ")} /></label>
        <button className="ui-button primary" disabled={pending}>{ar ? "حفظ مسودة" : "Save draft"}</button>
      </form>}
      {layout && <>
        <Preview layout={layout} />
        <p><bdi>{layout.layoutId}</bdi></p>
        {canPublish && <button type="button" className="ui-button secondary" disabled={pending}
          onClick={() => void confirm("publish")}>{ar ? "نشر" : "Publish"}</button>}
        {canExport && <button type="button" className="ui-button secondary" disabled={pending}
          onClick={() => void confirm("export")}>{ar ? "تصدير PDF" : "Export PDF"}</button>}
        <button type="button" className="ui-button secondary" disabled={pending}
          onClick={() => { setTitle(""); setLayout(undefined); }}>{ar ? "لوحة جديدة" : "New layout"}</button>
      </>}
    </section>
  </div>;
}
