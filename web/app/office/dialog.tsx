"use client";

import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { officeCopy } from "./copy";
import type { InspectDocumentPayload } from "./types";
import { textDirection } from "../lib/workspace";
import { usePdfPreview } from "../lib/pdf-preview";

export function OfficeDialog({ title, locked, onClose, children }: {
  title: string; locked?: boolean; onClose: () => void; children: ReactNode;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const id = useId();
  const dialog = useRef<HTMLDialogElement>(null);
  const [mounted, setMounted] = useState(false);

  useEffect(() => {
    setMounted(true);
  }, []);

  useEffect(() => {
    if (mounted && dialog.current && !dialog.current.open) {
      dialog.current.showModal();
    }
  }, [mounted]);

  if (!mounted) return null;

  return createPortal(
    <dialog
      className="office-dialog"
      aria-labelledby={id}
      ref={dialog}
      onClose={event => {
        event.stopPropagation();
        onClose();
      }}
      onCancel={event => {
        event.stopPropagation();
        if (locked) {
          event.preventDefault();
          return;
        }
        onClose();
      }}
      onClick={event => {
        event.stopPropagation();
        if (event.target === event.currentTarget && !locked) dialog.current?.close();
      }}
    >
      <div className="dialog-surface" onClick={event => event.stopPropagation()}>
        <header className="drawer-heading">
          <h2 id={id}><bdi dir={textDirection(title)}>{title}</bdi></h2>
          <button
            type="button"
            className="icon-button"
            aria-label={labels.close}
            disabled={locked}
            onClick={event => {
              event.stopPropagation();
              dialog.current?.close();
            }}
          >
            <Icon name="close" />
          </button>
        </header>
        {children}
      </div>
    </dialog>,
    document.body,
  );
}

function PdfPreviewFrame({ title, source, download, name }: {
  title: string; source: string; download: string; name?: string;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const ar = locale === "ar";
  const isBlob = source.startsWith("blob:");
  const preview = usePdfPreview(isBlob ? null : source);
  const pdfUrl = isBlob ? source : preview?.url;
  const [isMobile, setIsMobile] = useState(false);
  const [rendering, setRendering] = useState(false);
  const [pageCount, setPageCount] = useState(0);
  const canvasWrap = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (typeof window === "undefined") return;
    const check = () => setIsMobile(window.matchMedia("(max-width: 780px), (pointer: coarse)").matches);
    check();
    window.addEventListener("resize", check);
    return () => window.removeEventListener("resize", check);
  }, []);

  useEffect(() => {
    if (!isMobile || !pdfUrl || !canvasWrap.current) return;
    let cancelled = false;
    const container = canvasWrap.current;
    container.innerHTML = "";
    setRendering(true);
    setPageCount(0);

    (async () => {
      try {
        const pdfjs = await import("pdfjs-dist/legacy/build/pdf.mjs");
        pdfjs.GlobalWorkerOptions.workerSrc = "/pdf.worker.min.mjs";
        const loadingTask = pdfjs.getDocument({ url: pdfUrl });
        const pdf = await loadingTask.promise;
        if (cancelled) return;
        setPageCount(pdf.numPages);
        const maxPages = Math.min(pdf.numPages, 8);
        const targetWidth = Math.max(container.clientWidth - 16, 260);
        for (let p = 1; p <= maxPages; p++) {
          const page = await pdf.getPage(p);
          if (cancelled) return;
          const baseViewport = page.getViewport({ scale: 1 });
          const scale = Math.min(2, (targetWidth / baseViewport.width) * (window.devicePixelRatio || 1));
          const viewport = page.getViewport({ scale });
          const canvas = document.createElement("canvas");
          canvas.width = viewport.width;
          canvas.height = viewport.height;
          canvas.style.width = "100%";
          canvas.style.height = "auto";
          const ctx = canvas.getContext("2d");
          if (ctx) {
            await page.render({ canvas, canvasContext: ctx, viewport }).promise;
            if (!cancelled) container.appendChild(canvas);
          }
        }
      } catch {
        // Fallback smoothly to mobile Open/Download buttons without showing any error banner.
      } finally {
        if (!cancelled) setRendering(false);
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [isMobile, pdfUrl]);

  if (!pdfUrl) {
    return <p className="office-note" role={preview?.failed ? "alert" : "status"}>
      {preview?.failed
        ? (ar ? "تعذرت معاينة الملف. جرّب تنزيل النسخة الأصلية." : "Preview unavailable. Try downloading the original file.")
        : (ar ? "جارٍ تحميل المعاينة…" : "Loading preview…")}
    </p>;
  }

  if (!isMobile) {
    return <iframe title={title} src={pdfUrl} />;
  }

  return (
    <div className="office-preview-mobile-pdf">
      <div className="office-preview-mobile-actions">
        <button
          type="button"
          className="ui-button primary"
          onClick={event => {
            event.stopPropagation();
            window.open(pdfUrl, "_blank", "noopener,noreferrer");
          }}
        >
          <Icon name="file" size={16} />
          {labels.pdf}
        </button>
        <a
          href={download}
          download={name || "document.pdf"}
          className="ui-button secondary"
          onClick={event => event.stopPropagation()}
        >
          <Icon name="download" size={16} />
          {labels.downloadPdf}
        </a>
      </div>
      {rendering && (
        <p className="office-note" role="status" style={{ paddingBlock: 2 }}>
          {labels.rendering}
        </p>
      )}
      <div
        ref={canvasWrap}
        className="office-pdf-canvas-list"
        style={{ display: pageCount > 0 || rendering ? "grid" : "none" }}
        aria-label={ar ? "معاينة صفحات PDF" : "PDF page preview"}
      />
    </div>
  );
}

export function FilePreview({ title, source, type, download, inspectPath, name, parcelHref, onClose }: {
  title: string; source: string; type: string; download: string; inspectPath?: string; name?: string; parcelHref?: string; onClose: () => void;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const [inspecting, setInspecting] = useState(Boolean(inspectPath));
  const [payload, setPayload] = useState<InspectDocumentPayload | null>(null);
  const [inspectError, setInspectError] = useState(false);
  const [activeSheet, setActiveSheet] = useState(0);
  const [filter, setFilter] = useState("");

  useEffect(() => {
    if (!inspectPath) {
      setInspecting(false);
      setPayload(null);
      return;
    }
    const controller = new AbortController();
    setInspecting(true);
    setInspectError(false);
    setActiveSheet(0);
    setFilter("");
    fetch(inspectPath, { cache: "no-store", credentials: "include", signal: controller.signal })
      .then(res => {
        if (!res.ok) throw new Error();
        return res.json() as Promise<InspectDocumentPayload>;
      })
      .then(data => {
        if (!controller.signal.aborted) {
          setPayload(data);
          setInspecting(false);
        }
      })
      .catch(() => {
        if (!controller.signal.aborted) {
          setInspectError(true);
          setInspecting(false);
        }
      });
    return () => controller.abort();
  }, [inspectPath]);

  function formatBytes(bytes?: number) {
    if (!bytes) return "";
    return bytes >= 1024 * 1024
      ? `${(bytes / (1024 * 1024)).toFixed(2)} MiB`
      : `${(bytes / 1024).toFixed(1)} KiB`;
  }

  return (
    <OfficeDialog title={title} onClose={onClose}>
      <div className="office-preview">
        {inspecting ? (
          <p className="viewer-state" role="status">{labels.loading}</p>
        ) : inspectError ? (
          <div className="viewer-card">
            <Icon name="file" size={30} />
            <strong><bdi dir="auto">{name || title}</bdi></strong>
            <p className="office-note">{labels.loadError}</p>
          </div>
        ) : payload?.kind === "spreadsheet" ? (
          <div className="viewer-sheet-wrap">
            <div className="viewer-sheet-toolbar">
              {payload.sheets.length > 1 && (
                <div className="viewer-sheet-tabs" role="tablist">
                  {payload.sheets.map((s, idx) => (
                    <button
                      key={s.name + idx}
                      type="button"
                      className="ui-button secondary"
                      aria-pressed={activeSheet === idx}
                      onClick={() => setActiveSheet(idx)}
                    >
                      {s.name}
                    </button>
                  ))}
                </div>
              )}
              <input
                type="search"
                className="viewer-search"
                placeholder={locale === "ar" ? "تصفية صفوف الجدول…" : "Filter table rows…"}
                value={filter}
                onChange={e => setFilter(e.target.value)}
              />
            </div>
            {(() => {
              const sheet = payload.sheets[activeSheet];
              if (!sheet) return <p className="viewer-state">{labels.noDocuments}</p>;
              const q = filter.trim().toLowerCase();
              const filteredRows = q
                ? sheet.rows.filter(r => r.some(cell => String(cell ?? "").toLowerCase().includes(q)))
                : sheet.rows;
              return (
                <div className="viewer-table-scroll">
                  <table className="viewer-table">
                    <thead>
                      <tr>
                        {sheet.columns.map((col, idx) => (
                          <th key={idx}><bdi dir="auto">{col || `#${idx + 1}`}</bdi></th>
                        ))}
                      </tr>
                    </thead>
                    <tbody>
                      {filteredRows.map((row, rIdx) => (
                        <tr key={rIdx}>
                          {sheet.columns.map((_, cIdx) => (
                            <td key={cIdx}><bdi dir="auto">{row[cIdx] ?? ""}</bdi></td>
                          ))}
                        </tr>
                      ))}
                    </tbody>
                  </table>
                  {!filteredRows.length && (
                    <p className="viewer-state">{locale === "ar" ? "لا توجد صفوف مطابقة." : "No matching rows."}</p>
                  )}
                </div>
              );
            })()}
          </div>
        ) : payload?.kind === "document" ? (
          <article className="viewer-doc" dir="auto">
            {payload.paragraphs.length ? payload.paragraphs.map((p, idx) => <p key={idx}>{p}</p>)
              : <p className="office-note">{locale === "ar" ? "المستند لا يحتوي على فقرات نصية." : "No text paragraphs found."}</p>}
          </article>
        ) : payload?.kind === "text" ? (
          <pre className="viewer-pre" dir="auto">{payload.text}</pre>
        ) : payload?.kind === "card" ? (
          <div className="viewer-card">
            <Icon name="file" size={34} />
            <h3><bdi dir="ltr">{payload.filename}</bdi></h3>
            <div className="viewer-card-meta" dir="ltr">
              {payload.extension && <span className="record-state">{payload.extension.toUpperCase()}</span>}
              {payload.sizeBytes ? <span className="technical">{formatBytes(payload.sizeBytes)}</span> : null}
            </div>
            <p className="office-note">
              {locale === "ar"
                ? "المعاينة التفاعلية غير مدعومة مباشرة لهذه الصيغة؛ يمكنك تنزيل الملف لفتحه."
                : "Direct browser preview is unavailable for this binary/CAD format. Download the file to open it locally."}
            </p>
          </div>
        ) : type.startsWith("image/") ? (
          <img src={source} alt={title} />
        ) : type === "application/pdf" ? (
          <PdfPreviewFrame title={title} source={source} download={download} name={name} />
        ) : type.startsWith("text/") ? (
          <iframe title={title} src={source} />
        ) : (
          <div className="viewer-card">
            <Icon name="file" size={34} />
            <h3><bdi dir="ltr">{name || title}</bdi></h3>
            <p className="office-note">
              {locale === "ar"
                ? "المعاينة التفاعلية غير مدعومة مباشرة لهذه الصيغة؛ يمكنك تنزيل الملف لفتحه."
                : "Direct browser preview is unavailable for this format. Download the file to open it locally."}
            </p>
          </div>
        )}
      </div>
      <footer className="office-dialog-actions">
        {((!payload && (type.startsWith("image/") || type === "application/pdf" || type.startsWith("text/"))) || payload?.kind === "embed") && (
          <a className="ui-button secondary" href={source} target="_blank" rel="noopener">{labels.openTab}</a>
        )}
        {parcelHref && <a className="ui-button primary" href={parcelHref} onClick={onClose}>
          {locale === "ar" ? "عرض تفاصيل القطعة" : "View Parcel Details"}</a>}
        <a className="ui-button primary" href={download} download={name ?? true}><Icon name="download" />{labels.download}</a>
      </footer>
    </OfficeDialog>
  );
}
