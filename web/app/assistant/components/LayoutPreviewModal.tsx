"use client";

import { useEffect, useRef, useState, type FormEvent, type MouseEvent as ReactMouseEvent } from "react";
import { toast } from "sonner";
import { Icon } from "../../icons";
import type { AssistantLayoutResult, LayoutSlot, LayoutTemplateItem } from "../types";
import { apiJson, apiUploadForm, downloadBlobWithProgress } from "./api";
import { detectLayoutSlots } from "./layout-slot-detection";

const SLOT_KEYS = [
  { key: "map", labelAr: "نافذة الخريطة (Vector)", labelEn: "Vector Map Window" },
  { key: "parcel_number", labelAr: "كود القطعة", labelEn: "Parcel Number" },
  { key: "district_name", labelAr: "الحي / القطاع", labelEn: "District Name" },
  { key: "project_name", labelAr: "المشروع", labelEn: "Project Name" },
  { key: "total_area", labelAr: "المساحة (م² / فدان)", labelEn: "Total Area (m² / Feddan)" },
  { key: "landuse", labelAr: "الاستخدام", labelEn: "Land Use" },
  { key: "developer", labelAr: "المطور والتراخيص", labelEn: "Developer & License" },
];

function parseSlotsSafe(json?: string | null): LayoutSlot[] {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json);
    return Array.isArray(parsed) ? (parsed as LayoutSlot[]) : [];
  } catch {
    return [];
  }
}

export function LayoutTemplatesStudio({
  locale,
  canEdit,
  selectedLayout,
  onTemplateSaved,
}: {
  locale: "ar" | "en";
  canEdit: boolean;
  selectedLayout?: { target: string; label: string; basis: string };
  onTemplateSaved?: (templateId: string) => void;
}) {
  const ar = locale === "ar";
  const [templates, setTemplates] = useState<LayoutTemplateItem[]>([]);
  const [selectedId, setSelectedId] = useState<string>("");
  const [slots, setSlots] = useState<LayoutSlot[]>([]);
  const [activeKey, setActiveKey] = useState<string>("map");
  const [busy, setBusy] = useState(false);

  // Upload new template form
  const [newName, setNewName] = useState("");
  const [newOrientation, setNewOrientation] = useState<"portrait" | "landscape">("portrait");
  const [uploadFile, setUploadFile] = useState<File | null>(null);

  const canvasRef = useRef<HTMLDivElement>(null);
  const dragRef = useRef<{
    key: string;
    mode: "move" | "resize";
    startX: number;
    startY: number;
    orig: LayoutSlot;
  } | null>(null);

  async function loadTemplates(keepId?: string) {
    try {
      const list = await apiJson<LayoutTemplateItem[]>("layouts/templates");
      setTemplates(list);
      const target = list.find(t => t.templateId === (keepId || selectedId)) ?? list[0];
      if (target) {
        setSelectedId(target.templateId);
        const parsed = parseSlotsSafe(target.slotsJson);
        setSlots(parsed);
        if (parsed[0]) setActiveKey(parsed[0].key);
      }
    } catch {
      toast.error(ar ? "تعذر تحميل قوالب اللوحات." : "Could not load layout templates.");
    }
  }

  useEffect(() => {
    void loadTemplates();
  }, []);

  const currentTemplate = templates.find(t => t.templateId === selectedId) ?? null;
  const activeSlot = slots.find(s => s.key === activeKey) ?? null;

  function onSelectTemplate(id: string) {
    setSelectedId(id);
    const tpl = templates.find(t => t.templateId === id);
    const parsed = parseSlotsSafe(tpl?.slotsJson);
    setSlots(parsed);
    if (parsed[0]) setActiveKey(parsed[0].key);
  }

  function startDrag(e: ReactMouseEvent, key: string, mode: "move" | "resize") {
    if (!canEdit) return;
    e.preventDefault();
    e.stopPropagation();
    const orig = slots.find(s => s.key === key);
    if (!orig) return;
    setActiveKey(key);
    dragRef.current = { key, mode, startX: e.clientX, startY: e.clientY, orig: { ...orig } };
  }

  function onCanvasMove(e: ReactMouseEvent) {
    const d = dragRef.current;
    const el = canvasRef.current;
    if (!d || !el) return;
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;

    const dxPct = ((e.clientX - d.startX) / rect.width) * 100;
    const dyPct = ((e.clientY - d.startY) / rect.height) * 100;

    setSlots(prev =>
      prev.map(s => {
        if (s.key !== d.key) return s;
        if (d.mode === "move") {
          const xPct = Math.max(0, Math.min(100 - s.wPct, +(d.orig.xPct + dxPct).toFixed(1)));
          const yPct = Math.max(0, Math.min(100 - s.hPct, +(d.orig.yPct + dyPct).toFixed(1)));
          return { ...s, xPct, yPct };
        }
        const wPct = Math.max(5, Math.min(100 - s.xPct, +(d.orig.wPct + dxPct).toFixed(1)));
        const hPct = Math.max(4, Math.min(100 - s.yPct, +(d.orig.hPct + dyPct).toFixed(1)));
        return { ...s, wPct, hPct };
      }),
    );
  }

  function stopDrag() {
    dragRef.current = null;
  }

  function updateSlotProp(key: string, patch: Partial<LayoutSlot>) {
    setSlots(prev => prev.map(s => (s.key === key ? { ...s, ...patch } : s)));
  }

  function addOrFocusSlot(key: string) {
    setActiveKey(key);
    if (!slots.some(s => s.key === key)) {
      setSlots(prev => [
        ...prev,
        {
          key,
          xPct: key === "map" ? 6 : 55,
          yPct: key === "map" ? 14 : 20,
          wPct: key === "map" ? 45 : 35,
          hPct: key === "map" ? 48 : 8,
          fontSizePx: 16,
          textColor: "#0f172a",
          fontWeight: 700,
          maskBackgroundColor: "#ffffff",
        },
      ]);
    }
  }

  async function saveSlots() {
    if (!currentTemplate || !canEdit) return;
    setBusy(true);
    try {
      await apiJson(`layouts/templates/${currentTemplate.templateId}`, {
        method: "PUT",
        body: { slotsJson: JSON.stringify(slots) },
      });
      toast.success(ar ? "تم حفظ مواضع الخانات والأقنعة اللونية بنجاح." : "Saved visual slots & mask colors.");
      await loadTemplates(currentTemplate.templateId);
      onTemplateSaved?.(currentTemplate.templateId);
    } catch {
      toast.error(ar ? "تعذر حفظ تعديلات القالب." : "Failed to save slot coordinates.");
    } finally {
      setBusy(false);
    }
  }

  async function autoDetectSlots() {
    if (!currentTemplate || !canEdit) return;
    setBusy(true);
    try {
      const res = await apiJson<{ slots: LayoutSlot[] }>(`layouts/templates/${currentTemplate.templateId}/detect-slots`, {
        method: "POST",
      });
      if (Array.isArray(res.slots) && res.slots.length > 0) {
        const background = canvasRef.current?.querySelector("img");
        if (background) await background.decode();
        const detected = background && background.naturalWidth > 1
          ? detectLayoutSlots(background, res.slots)
          : res.slots;
        setSlots(detected);
        setActiveKey(detected[0].key);
        toast.success(ar ? "تم إعداد الخانات المقترحة للمراجعة." : "Suggested slots are ready for review.");
      }
    } catch {
      toast.error(ar ? "تعذر الاكتشاف التلقائي." : "Auto-detect failed.");
    } finally {
      setBusy(false);
    }
  }

  async function handleUploadTemplate(e: FormEvent) {
    e.preventDefault();
    if (!canEdit || !newName.trim()) return;
    setBusy(true);
    try {
      const fd = new FormData();
      fd.append("name", newName.trim());
      fd.append("orientation", newOrientation);
      fd.append("widthPx", newOrientation === "landscape" ? "1754" : "1240");
      fd.append("heightPx", newOrientation === "landscape" ? "1240" : "1754");
      if (uploadFile) fd.append("background", uploadFile);

      const created = await apiUploadForm<LayoutTemplateItem>("layouts/templates", fd, "POST");
      setNewName("");
      setUploadFile(null);
      toast.success(ar ? "تم رفع القالب الرسمي الجديد." : "New official ACUD template uploaded.");
      await loadTemplates(created.templateId);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : ar ? "فشل رفع القالب." : "Template upload failed.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="ai-slot-studio" onMouseUp={stopDrag} onMouseLeave={stopDrag}>
      <div className="ai-slot-toolbar">
        <label className="ai-inline-label">
          <span>{ar ? "القالب المعتمد:" : "Active Template:"}</span>
          <select value={selectedId} onChange={e => onSelectTemplate(e.target.value)}>
            {templates.map(t => (
              <option key={t.templateId} value={t.templateId}>
                {t.name} ({t.orientation})
              </option>
            ))}
          </select>
        </label>

        {canEdit && currentTemplate && (
          <div className="ai-modal-actions">
            <button type="button" className="ui-button secondary ai-btn-sm" disabled={busy} onClick={() => void autoDetectSlots()}>
              <Icon name="sparkles" size={14} />
              {ar ? "كشف الخانات تلقائياً" : "Auto-Detect Slots"}
            </button>
            <button type="button" className="ui-button primary ai-btn-sm" disabled={busy} onClick={() => void saveSlots()}>
              <Icon name="check" size={14} />
              {ar ? "حفظ الإحداثيات والأقنعة" : "Save Slots"}
            </button>
            {selectedLayout && (
              <button
                type="button"
                className="ui-button secondary ai-btn-sm"
                onClick={() =>
                  void downloadBlobWithProgress(
                    "/api/v1/layouts/templates/render-parcel?" + new URLSearchParams({
                      parcelId: selectedLayout.target, basis: selectedLayout.basis, templateId: currentTemplate.templateId,
                      orientation: currentTemplate.orientation, format: "pdf", lang: locale,
                    }),
                    "acud-sheet-" + selectedLayout.label + ".pdf",
                    ar ? "جارٍ طباعة اللوحة على القالب…" : "Rendering parcel sheet on template…",
                    ar ? "تم تصدير اللوحة الرسمية (PDF)." : "Template sheet PDF downloaded.",
                    ar ? "تعذر الطباعة." : "PDF render failed.",
                  )
                }
              >
                <Icon name="printer" size={14} />
                {ar ? "طباعة على القالب" : "Print Sheet"}
              </button>
            )}
          </div>
        )}
      </div>

      <div className="ai-slot-workspace">
        <div
          ref={canvasRef}
          className="ai-slot-canvas"
          style={{
            aspectRatio: currentTemplate ? `${currentTemplate.widthPx} / ${currentTemplate.heightPx}` : "1240 / 1754",
          }}
          onMouseMove={onCanvasMove}
          dir="ltr"
        >
          {currentTemplate && (
            <img
              src={currentTemplate.backgroundUrl}
              alt={currentTemplate.name}
              className="ai-slot-bg"
              draggable={false}
            />
          )}
          {slots.map(slot => {
            const active = slot.key === activeKey;
            return (
              <div
                key={slot.key}
                className={`ai-slot-box ${active ? "is-selected" : ""}`}
                style={{
                  left: `${slot.xPct}%`,
                  top: `${slot.yPct}%`,
                  width: `${slot.wPct}%`,
                  height: `${slot.hPct}%`,
                  backgroundColor: slot.maskBackgroundColor || "#ffffff",
                  color: slot.textColor || "#0f172a",
                }}
                onMouseDown={e => startDrag(e, slot.key, "move")}
              >
                <span className="ai-slot-badge">{slot.key}</span>
                <span className="ai-slot-coords">{slot.xPct.toFixed(0)}%,{slot.yPct.toFixed(0)}%</span>
                {canEdit && (
                  <div
                    className="ai-slot-resize"
                    onMouseDown={e => startDrag(e, slot.key, "resize")}
                    title="Resize"
                  />
                )}
              </div>
            );
          })}
        </div>

        <div className="ai-slot-inspector">
          <h4>{ar ? "خانات القالب والقناع اللوني" : "Slots & Mask Properties"}</h4>
          <div className="ai-slot-pills">
            {SLOT_KEYS.map(sk => (
              <button
                key={sk.key}
                type="button"
                className={`ai-chip ${activeKey === sk.key ? "is-selected" : ""}`}
                onClick={() => addOrFocusSlot(sk.key)}
              >
                {ar ? sk.labelAr : sk.labelEn}
              </button>
            ))}
          </div>

          {activeSlot && (
            <div className="ai-slot-fields">
              <div className="ai-grid-2">
                <label>X %
                  <input type="number" step="0.5" min={0} max={98} value={activeSlot.xPct} onChange={e => updateSlotProp(activeSlot.key, { xPct: Number(e.target.value) })} />
                </label>
                <label>Y %
                  <input type="number" step="0.5" min={0} max={98} value={activeSlot.yPct} onChange={e => updateSlotProp(activeSlot.key, { yPct: Number(e.target.value) })} />
                </label>
                <label>W %
                  <input type="number" step="0.5" min={3} max={100} value={activeSlot.wPct} onChange={e => updateSlotProp(activeSlot.key, { wPct: Number(e.target.value) })} />
                </label>
                <label>H %
                  <input type="number" step="0.5" min={3} max={100} value={activeSlot.hPct} onChange={e => updateSlotProp(activeSlot.key, { hPct: Number(e.target.value) })} />
                </label>
              </div>
              <div className="ai-grid-2">
                <label>{ar ? "لون القناع (Mask)" : "Mask Color"}
                  <input type="color" value={activeSlot.maskBackgroundColor || "#ffffff"} onChange={e => updateSlotProp(activeSlot.key, { maskBackgroundColor: e.target.value })} />
                </label>
                <label>{ar ? "لون النص" : "Text Color"}
                  <input type="color" value={activeSlot.textColor || "#0f172a"} onChange={e => updateSlotProp(activeSlot.key, { textColor: e.target.value })} />
                </label>
              </div>
              <label>{ar ? "حجم الخط الأساسي (px)" : "Base Font Size (px)"}
                <input type="number" min={8} max={48} value={activeSlot.fontSizePx ?? 16} onChange={e => updateSlotProp(activeSlot.key, { fontSizePx: Number(e.target.value) })} />
              </label>
            </div>
          )}

          {canEdit && (
            <form className="ai-slot-upload" onSubmit={handleUploadTemplate}>
              <h5>{ar ? "رفع قالب رسمي جديد (PNG/JPG)" : "Upload New Official Template"}</h5>
              <input
                type="text"
                required
                placeholder={ar ? "اسم القالب الرسمي…" : "Official template name…"}
                value={newName}
                onChange={e => setNewName(e.target.value)}
              />
              <div className="ai-grid-2">
                <select value={newOrientation} onChange={e => setNewOrientation(e.target.value as "portrait" | "landscape")}>
                  <option value="portrait">{ar ? "رأسي (Portrait)" : "Portrait"}</option>
                  <option value="landscape">{ar ? "أفقي (Landscape)" : "Landscape"}</option>
                </select>
                <input type="file" accept="image/png,image/jpeg,image/webp" onChange={e => setUploadFile(e.target.files?.[0] ?? null)} />
              </div>
              <button type="submit" className="ui-button secondary ai-btn-sm" disabled={busy || !newName.trim()}>
                <Icon name="upload" size={14} />
                {ar ? "رفع وإضافة القالب" : "Upload Template"}
              </button>
            </form>
          )}
        </div>
      </div>
    </div>
  );
}

export default function LayoutPreviewModal({
  layout,
  locale,
  canEditTemplates,
  onClose,
}: {
  layout: AssistantLayoutResult | null;
  locale: "ar" | "en";
  canEditTemplates: boolean;
  onClose: () => void;
}) {
  const ar = locale === "ar";
  const [tab, setTab] = useState<"preview" | "editor">("preview");
  const [templates, setTemplates] = useState<LayoutTemplateItem[]>([]);
  const [templateId, setTemplateId] = useState<string>(layout?.templateId ?? "");
  const [orientation, setOrientation] = useState<string>(layout?.orientation || "portrait");
  const [svgMarkup, setSvgMarkup] = useState<string>(layout?.svgMarkup ?? "");
  const [zoomPct, setZoomPct] = useState<number>(100);
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    if (!layout) return;
    setTemplateId(layout.templateId ?? "");
    setOrientation(layout.orientation || "portrait");
    setSvgMarkup(layout.svgMarkup);
    setTab("preview");
    void apiJson<LayoutTemplateItem[]>("layouts/templates").then(setTemplates).catch(() => {});
  }, [layout]);

  if (!layout) return null;

  function layoutQuery(format: "pdf" | "svg", id: string, direction: string) {
    const original = new URLSearchParams(layout?.downloadPdfUrl?.split("?")[1]);
    const params = new URLSearchParams({
      parcelId: original.get("parcelId") ?? layout?.parcelNumber ?? "",
      basis: original.get("basis") ?? "count",
      orientation: direction, format, lang: original.get("lang") ?? locale,
    });
    if (id) params.set("templateId", id);
    return params;
  }

  async function reRender(nextTplId: string, nextOrient: string) {
    if (!layout) return;
    setLoading(true);
    try {
      const qs = layoutQuery("svg", nextTplId, nextOrient);
      const res = await fetch(`/api/v1/layouts/templates/render-parcel?${qs.toString()}`, { cache: "no-store" });
      if (res.ok) {
        setSvgMarkup(await res.text());
      }
    } finally {
      setLoading(false);
    }
  }

  const pdfQuery = layoutQuery("pdf", templateId, orientation);
  const pdfUrl = "/api/v1/layouts/templates/render-parcel?" + pdfQuery.toString();
  const svgDataUri = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svgMarkup)}`;

  function downloadSvg() {
    if (!layout) return;
    const blob = new Blob([svgMarkup], { type: "image/svg+xml;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = `acud-layout-${layout.parcelNumber}.svg`;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 2000);
  }

  return (
    <div className="ai-modal-backdrop" role="dialog" aria-modal="true" aria-label={ar ? "معاينة وتصميم اللوحة الهندسية" : "Parcel Architectural Layout Studio"}>
      <div className="ai-modal-card ai-modal-xl">
        <header className="ai-modal-head">
          <div>
            <h3>{ar ? `اللوحة الهندسية — ${layout.parcelNumber}` : `Architectural Layout — ${layout.parcelNumber}`}</h3>
            <p className="review-subtle">
              {layout.templateName} · {orientation}
            </p>
          </div>
          <div className="ai-modal-actions">
            <button type="button" className={`ui-button ai-btn-sm ${tab === "preview" ? "primary" : "secondary"}`} onClick={() => setTab("preview")}>
              <Icon name="eye" size={14} />
              {ar ? "المعاينة والطباعة" : "Preview"}
            </button>
            <button type="button" className={`ui-button ai-btn-sm ${tab === "editor" ? "primary" : "secondary"}`} onClick={() => setTab("editor")}>
              <Icon name="sliders" size={14} />
              {ar ? "محرر الخانات البصري" : "Visual Slot Editor"}
            </button>
            <button type="button" className="icon-button" onClick={onClose} aria-label={ar ? "إغلاق" : "Close"}>
              <Icon name="close" size={16} />
            </button>
          </div>
        </header>

        {tab === "preview" ? (
          <div className="ai-modal-body">
            <div className="ai-layout-controls">
              <label className="ai-inline-label">
                <span>{ar ? "النمط / القالب:" : "Template:"}</span>
                <select
                  value={templateId}
                  onChange={e => {
                    const next = e.target.value;
                    setTemplateId(next);
                    void reRender(next, orientation);
                  }}
                >
                  <option value="">{ar ? "القالب المتجهي القياسي (Standard Vector)" : "Standard Vector Sheet (ACUD)"}</option>
                  {templates.map(t => (
                    <option key={t.templateId} value={t.templateId}>{t.name}</option>
                  ))}
                </select>
              </label>

              <label className="ai-inline-label">
                <span>{ar ? "الاتجاه:" : "Orientation:"}</span>
                <select
                  value={orientation}
                  onChange={e => {
                    const next = e.target.value;
                    setOrientation(next);
                    void reRender(templateId, next);
                  }}
                >
                  <option value="portrait">{ar ? "رأسي (Portrait)" : "Portrait"}</option>
                  <option value="landscape">{ar ? "أفقي (Landscape)" : "Landscape"}</option>
                </select>
              </label>

              <label className="ai-inline-label">
                <span>{ar ? "تكبير:" : "Zoom:"} {zoomPct}%</span>
                <input type="range" min={50} max={180} step={10} value={zoomPct} onChange={e => setZoomPct(Number(e.target.value))} />
              </label>

              <div className="ai-modal-actions">
                <button type="button" className="ui-button secondary ai-btn-sm" onClick={downloadSvg}>
                  <Icon name="download" size={14} />
                  SVG
                </button>
                <button
                  type="button"
                  className="ui-button primary ai-btn-sm"
                  onClick={() =>
                    void downloadBlobWithProgress(
                      pdfUrl,
                      `acud-layout-${layout.parcelNumber}.pdf`,
                      ar ? "جارٍ طباعة اللوحة PDF (Chromium)…" : "Generating Print Layout PDF…",
                      ar ? "تم تنزيل اللوحة الهندسية (PDF)." : "Print Layout PDF downloaded.",
                      ar ? "تعذر طباعة اللوحة." : "Layout PDF failed.",
                    )
                  }
                >
                  <Icon name="printer" size={14} />
                  {ar ? "طباعة PDF" : "Download PDF"}
                </button>
              </div>
            </div>

            <div className={`ai-svg-stage ${loading ? "is-loading" : ""}`}>
              <img
                src={svgDataUri}
                alt={`Layout ${layout.parcelNumber}`}
                style={{ width: `${zoomPct}%`, maxWidth: "none", display: "block", margin: "0 auto" }}
              />
            </div>
          </div>
        ) : (
          <div className="ai-modal-body">
            <LayoutTemplatesStudio
              locale={locale}
              canEdit={canEditTemplates}
              selectedLayout={{
                target: pdfQuery.get("parcelId") ?? layout.featureId,
                label: layout.parcelNumber || layout.featureId,
                basis: pdfQuery.get("basis") ?? "count",
              }}
              onTemplateSaved={savedId => {
                setTemplateId(savedId);
                setTab("preview");
                void reRender(savedId, orientation);
              }}
            />
          </div>
        )}
      </div>
    </div>
  );
}
