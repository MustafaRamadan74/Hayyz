"use client";

import { useCallback, useRef, useState, type DragEvent, type FormEvent } from "react";
import { toast } from "sonner";
import { Icon } from "../icons";
import { sessionUpload } from "../lib/session-client";
import { textDirection, type Profile } from "../lib/workspace";
import { useOfficeRead } from "../office/data";
import { FilePreview } from "../office/dialog";
import type { SearchPage } from "../office/types";
import { usePreferences } from "../preferences";

type PlanningSourceItem = {
  documentId: string;
  versionNo: number;
  ticketId: string | null;
  title: string;
  originalFilename: string;
  fileExtension: string;
  contentType: string;
  sizeBytes: number;
  uploadedBy: string;
  uploadedAt: string;
  isMaster: boolean;
  featureIds: string[];
  parcelLabels: string[];
};

const acceptedExtensions = [
  ".dwg", ".dxf", ".shp", ".shx", ".dbf", ".prj", ".cpg", ".gdb",
  ".geojson", ".json", ".gpkg", ".kml", ".kmz",
  ".pdf", ".xlsx", ".xls", ".csv", ".doc", ".docx", ".pptx", ".ppt", ".txt",
  ".png", ".jpg", ".jpeg", ".webp", ".tif", ".tiff",
  ".zip", ".rar", ".7z", ".tar", ".gz",
].join(",");

export default function PlanningSourcesWorkbench({
  profile,
  compact = false,
}: {
  profile: Profile;
  compact?: boolean;
}) {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const canUpload = profile.grants.some(g => g.action === "UploadPlanningSource");
  const sources = useOfficeRead<PlanningSourceItem[]>("planning/sources");

  const [uploadScope, setUploadScope] = useState<"master" | "parcel">("master");
  const [parcelQuery, setParcelQuery] = useState("");
  const parcelSearch = useOfficeRead<SearchPage>(
    uploadScope === "parcel"
      ? "features?pageSize=12&page=1" + (parcelQuery.trim() ? "&q=" + encodeURIComponent(parcelQuery.trim()) : "")
      : null,
  );
  const [selectedParcels, setSelectedParcels] = useState<{ featureId: string; label: string }[]>([]);
  const [file, setFile] = useState<File | null>(null);
  const [title, setTitle] = useState("");
  const [reason, setReason] = useState("");
  const [dragActive, setDragActive] = useState(false);
  const [busy, setBusy] = useState(false);
  const [preview, setPreview] = useState<PlanningSourceItem | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);

  const chooseFile = useCallback((candidate: File | null) => {
    if (!candidate) return;
    if (candidate.size > 100 * 1024 * 1024) {
      toast.error(ar ? "الحد الأقصى لحجم الملف هو 100 ميغابايت." : "Maximum supported file size is 100 MiB.");
      return;
    }
    setFile(candidate);
    if (!title.trim()) {
      setTitle(candidate.name.replace(/\.[^.]+$/, "") || candidate.name);
    }
  }, [ar, title]);

  function onDrop(event: DragEvent<HTMLDivElement>) {
    event.preventDefault();
    setDragActive(false);
    const dropped = event.dataTransfer.files?.[0];
    if (dropped) chooseFile(dropped);
  }

  function toggleParcel(featureId: string, label: string) {
    setSelectedParcels(prev =>
      prev.some(p => p.featureId === featureId)
        ? prev.filter(p => p.featureId !== featureId)
        : [...prev, { featureId, label }],
    );
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!canUpload || !file || busy) return;
    if (uploadScope === "parcel" && selectedParcels.length === 0) {
      toast.error(ar ? "اختر قطعة أرض واحدة على الأقل أو فعّل وضع المخطط العام." : "Select at least one parcel or switch to Master / All Lands mode.");
      return;
    }

    setBusy(true);
    try {
      const form = new FormData();
      form.set("file", file);
      form.set("layerId", "cp_parcel");
      form.set("uploadScope", uploadScope);
      form.set("title", title.trim() || file.name);
      form.set("reason", reason.trim() || (ar ? "رفع ملف تخطيط جديد" : "Planning file upload"));
      if (uploadScope === "parcel") {
        selectedParcels.forEach(p => form.append("featureIds", p.featureId));
      }

      const response = await sessionUpload("planning/sources", form, crypto.randomUUID());
      if (!response.ok) {
        const err = await response.json().catch(() => null);
        throw new Error(err?.title ?? (ar ? "تعذّر رفع الملف." : "Upload failed."));
      }

      toast.success(ar ? "تم رفع ملف التخطيط بنجاح." : "Planning file uploaded successfully.");
      setFile(null);
      setTitle("");
      setReason("");
      setSelectedParcels([]);
      if (fileInput.current) fileInput.current.value = "";
      sources.retry();
      window.dispatchEvent(new Event("acud:work-updated"));
    } catch (err) {
      toast.error(err instanceof Error ? err.message : (ar ? "تعذّر رفع الملف." : "Upload failed."));
    } finally {
      setBusy(false);
    }
  }

  function formatBytes(bytes: number) {
    if (bytes >= 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(2)} MiB`;
    if (bytes >= 1024) return `${(bytes / 1024).toFixed(1)} KiB`;
    return `${bytes} B`;
  }

  const list = sources.data ?? [];

  return (
    <section
      className={compact ? "planning-sources-compact" : "panel-page planning-sources-page"}
      style={compact ? { display: "grid", gap: "14px" } : { inlineSize: "min(100%, 1180px)", marginInline: "auto", display: "grid", gap: "18px" }}
    >
      <header style={{ display: "flex", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", gap: "10px" }}>
        <div>
          <h1 style={{ fontSize: compact ? "1.05rem" : "clamp(1.35rem, 2.2vw, 1.85rem)", margin: 0 }}>
            {ar ? "ملفات ورسومات التخطيط" : "Planning Files & Universal Upload"}
          </h1>
          <p style={{ color: "var(--muted)", fontSize: ".85rem", marginBlockStart: "3px" }}>
            {ar
              ? "رفع وإدارة جميع ملفات التخطيط (CAD، GIS، PDF، Office، الصور، والأرشيف المضغوط حتى 100 ميغابايت)"
              : "Upload & manage CAD (DWG/DXF), GIS (SHP/GDB/GeoJSON/GPKG/KML), PDF, Office docs, imagery & archives up to 100 MiB"}
          </p>
        </div>
        <button type="button" className="ui-button secondary" onClick={() => sources.retry()} disabled={sources.pending}>
          <Icon name="refresh" size={16} />
          {ar ? "تحديث" : "Refresh"}
        </button>
      </header>

      {canUpload && (
        <form
          onSubmit={submit}
          style={{
            background: "var(--surface)",
            border: "1px solid var(--line)",
            borderRadius: "12px",
            padding: compact ? "14px" : "18px",
            display: "grid",
            gap: "12px",
          }}
        >
          <div style={{ display: "flex", flexWrap: "wrap", gap: "8px", alignItems: "center", justifyContent: "space-between" }}>
            <strong style={{ fontSize: ".92rem" }}>
              {ar ? "نطاق الملف" : "Upload Scope"}
            </strong>
            <div style={{ display: "flex", flexWrap: "wrap", gap: "8px" }}>
              <button
                type="button"
                className={uploadScope === "master" ? "ui-button primary" : "ui-button secondary"}
                aria-pressed={uploadScope === "master"}
                onClick={() => setUploadScope("master")}
              >
                <Icon name="layers" size={15} />
                {ar ? "المخطط العام / كل الأراضي" : "Master Plan / All Lands"}
              </button>
              <button
                type="button"
                className={uploadScope === "parcel" ? "ui-button primary" : "ui-button secondary"}
                aria-pressed={uploadScope === "parcel"}
                onClick={() => setUploadScope("parcel")}
              >
                <Icon name="target" size={15} />
                {ar ? "ربط بقطعة محددة" : "Link to Specific Parcel(s)"}
              </button>
            </div>
          </div>

          {uploadScope === "parcel" && (
            <div style={{ display: "grid", gap: "8px", padding: "10px", borderRadius: "8px", border: "1px solid var(--line)", background: "var(--field)" }}>
              <label style={{ fontSize: ".83rem", fontWeight: 600 }}>
                {ar ? "ابحث واختر القطع المرتبطة بالملف" : "Search and pick linked parcels"}
                <input
                  type="search"
                  placeholder={ar ? "رقم القطعة أو الحي…" : "Parcel code or district…"}
                  value={parcelQuery}
                  dir={textDirection(parcelQuery)}
                  onChange={e => setParcelQuery(e.target.value)}
                  style={{ width: "100%", marginBlockStart: "5px", minBlockSize: "36px", padding: "6px 10px", border: "1px solid var(--line)", borderRadius: "6px" }}
                />
              </label>
              {selectedParcels.length > 0 && (
                <div style={{ display: "flex", flexWrap: "wrap", gap: "6px" }}>
                  {selectedParcels.map(p => (
                    <button
                      key={p.featureId}
                      type="button"
                      className="record-state active-state"
                      onClick={() => toggleParcel(p.featureId, p.label)}
                      title={ar ? "إزالة" : "Remove"}
                    >
                      <bdi dir="ltr">{p.label}</bdi> ×
                    </button>
                  ))}
                </div>
              )}
              <div style={{ display: "flex", flexWrap: "wrap", gap: "6px", maxBlockSize: "120px", overflowY: "auto" }}>
                {(parcelSearch.data?.items ?? []).map(item => {
                  const chosen = selectedParcels.some(p => p.featureId === item.featureId);
                  return (
                    <button
                      key={item.featureId}
                      type="button"
                      className="ui-button secondary"
                      aria-pressed={chosen}
                      style={{ minBlockSize: "30px", padding: "4px 9px", fontSize: ".78rem" }}
                      onClick={() => toggleParcel(item.featureId, item.label)}
                    >
                      <bdi dir="ltr">{item.label}</bdi>
                    </button>
                  );
                })}
              </div>
            </div>
          )}

          <div
            onDragOver={e => { e.preventDefault(); setDragActive(true); }}
            onDragLeave={() => setDragActive(false)}
            onDrop={onDrop}
            onClick={() => fileInput.current?.click()}
            role="button"
            tabIndex={0}
            onKeyDown={e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); fileInput.current?.click(); } }}
            style={{
              border: `2px dashed ${dragActive ? "var(--accent)" : "var(--line)"}`,
              borderRadius: "10px",
              padding: "18px 14px",
              textAlign: "center",
              cursor: "pointer",
              background: dragActive ? "var(--accent-soft)" : "var(--field)",
              display: "grid",
              gap: "6px",
              justifyItems: "center",
            }}
          >
            <Icon name="upload" size={24} />
            <strong style={{ fontSize: ".9rem" }}>
              {file ? `${file.name} (${formatBytes(file.size)})` : (ar ? "اسحب وأفلت أي ملف تخطيط هنا أو اضغط للاختيار" : "Drag & drop any project file here, or click to browse")}
            </strong>
            <span style={{ fontSize: ".76rem", color: "var(--muted)" }}>
              DWG, DXF, SHP/GDB, GeoJSON, GPKG, KML, PDF, XLSX/CSV, DOCX/PPTX, PNG/TIFF, ZIP/RAR/7Z (≤ 100 MiB)
            </span>
            <input
              ref={fileInput}
              type="file"
              accept={acceptedExtensions}
              style={{ display: "none" }}
              onChange={e => chooseFile(e.target.files?.[0] ?? null)}
            />
          </div>

          <div style={{ display: "grid", gridTemplateColumns: compact ? "1fr" : "repeat(auto-fit, minmax(220px, 1fr))", gap: "10px" }}>
            <label style={{ display: "grid", gap: "4px", fontSize: ".83rem", fontWeight: 600 }}>
              {ar ? "عنوان الملف (اختياري)" : "Title (optional)"}
              <input
                type="text"
                maxLength={240}
                value={title}
                dir={textDirection(title)}
                onChange={e => setTitle(e.target.value)}
                placeholder={ar ? "اسم المخطط أو التقرير…" : "Drawing or planning report title…"}
                style={{ minBlockSize: "38px", padding: "6px 10px", border: "1px solid var(--line)", borderRadius: "8px" }}
              />
            </label>
            <label style={{ display: "grid", gap: "4px", fontSize: ".83rem", fontWeight: 600 }}>
              {ar ? "وصف / سبب الرفع" : "Upload note / reason"}
              <input
                type="text"
                maxLength={500}
                value={reason}
                dir={textDirection(reason)}
                onChange={e => setReason(e.target.value)}
                placeholder={ar ? "مثال: لوحة التخطيط المحدثة للعاصمة الإدارية…" : "e.g., Master CAD layout for NAC Phase 1"}
                style={{ minBlockSize: "38px", padding: "6px 10px", border: "1px solid var(--line)", borderRadius: "8px" }}
              />
            </label>
          </div>

          <div style={{ display: "flex", justifyContent: "flex-end" }}>
            <button type="submit" className="ui-button primary" disabled={!file || busy}>
              <Icon name="upload" size={16} />
              {busy ? (ar ? "جارٍ الرفع…" : "Uploading…") : (ar ? "رفع ملف التخطيط" : "Upload Planning File")}
            </button>
          </div>
        </form>
      )}

      <div style={{ background: "var(--surface)", border: "1px solid var(--line)", borderRadius: "12px", padding: compact ? "12px" : "16px", display: "grid", gap: "10px" }}>
        <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", gap: "8px" }}>
          <h2 style={{ fontSize: "1rem", margin: 0 }}>
            {ar ? "سجل ملفات التخطيط المرفوعة" : "Uploaded Planning Files"}
          </h2>
          <span className="record-state" dir="ltr">{list.length}</span>
        </div>

        {sources.pending && !sources.data && <p className="office-note">{ar ? "جارٍ التحميل…" : "Loading…"}</p>}
        {!sources.pending && !list.length && (
          <p className="office-note">{ar ? "لا توجد ملفات تخطيط مرفوعة بعد." : "No planning files uploaded yet."}</p>
        )}

        <ul className="office-doc-list">
          {list.map(item => {
            const downloadUrl = `/api/v1/planning/sources/${item.documentId}/versions/${item.versionNo}/download`;
            return (
              <li key={`${item.documentId}:${item.versionNo}`}>
                <div className="office-doc-row">
                  <div className="office-doc-label">
                    <Icon name="file" />
                    <div style={{ display: "grid", gap: "3px" }}>
                      <div style={{ display: "flex", alignItems: "center", gap: "6px", flexWrap: "wrap" }}>
                        <strong dir="auto">{item.title}</strong>
                        <span className="record-state" dir="ltr">
                          {(item.fileExtension || ".file").replace(".", "").toUpperCase()}
                        </span>
                        <span className={item.isMaster ? "record-state active-state" : "record-state"}>
                          {item.isMaster
                            ? (ar ? "المخطط العام / كل الأراضي" : "Master / All Lands")
                            : (item.parcelLabels.length ? item.parcelLabels.join(", ") : (ar ? "نطاق محدد" : "Scoped Parcels"))}
                        </span>
                      </div>
                      <span style={{ fontSize: ".78rem", color: "var(--muted)" }}>
                        <bdi dir="ltr">{item.originalFilename}</bdi> · <bdi dir="ltr">{formatBytes(item.sizeBytes)}</bdi> ·{" "}
                        <bdi>{item.uploadedBy}</bdi> ·{" "}
                        <time dir="ltr">{new Date(item.uploadedAt).toLocaleString(ar ? "ar-EG" : "en-US")}</time>
                      </span>
                    </div>
                  </div>
                  <div className="office-inline-actions">
                    <button type="button" className="ui-button secondary" onClick={() => setPreview(item)}>
                      {ar ? "معاينة" : "Preview"}
                    </button>
                    <a href={downloadUrl} download={item.originalFilename} className="ui-button secondary">
                      <Icon name="download" size={14} />
                      {ar ? "تنزيل" : "Download"}
                    </a>
                  </div>
                </div>
              </li>
            );
          })}
        </ul>
      </div>

      {preview && (
        <FilePreview
          title={preview.title}
          source={`/api/v1/planning/sources/${preview.documentId}/versions/${preview.versionNo}/preview`}
          inspectPath={`/api/v1/planning/sources/${preview.documentId}/versions/${preview.versionNo}/inspect`}
          type={preview.contentType}
          name={preview.originalFilename}
          download={`/api/v1/planning/sources/${preview.documentId}/versions/${preview.versionNo}/download`}
          onClose={() => setPreview(null)}
        />
      )}
    </section>
  );
}
