"use client";

import { useEffect, useRef, useState } from "react";
import type { PDFDocumentLoadingTask, PDFDocumentProxy, RenderTask } from "pdfjs-dist";
import "./pdf-canvas-viewer.css";

function PdfPage({ pdf, number, width, zoom, arabic, retry }: {
  pdf: PDFDocumentProxy; number: number; width: number; zoom: number; arabic: boolean; retry: () => void;
}) {
  const element = useRef<HTMLDivElement>(null);
  const [nearby, setNearby] = useState(false);
  const [aspect, setAspect] = useState(Math.SQRT2);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    const wrapper = element.current;
    if (!wrapper) return;
    const observer = new IntersectionObserver(([entry]) => setNearby(entry.isIntersecting),
      { root: wrapper.closest(".pdf-canvas-scroll"), rootMargin: "420px" });
    observer.observe(wrapper);
    return () => observer.disconnect();
  }, []);

  useEffect(() => {
    const wrapper = element.current;
    if (!wrapper || !nearby || !width) return;
    let disposed = false;
    let task: RenderTask | undefined;
    const canvas = document.createElement("canvas");
    canvas.setAttribute("aria-label", arabic ? `صفحة ${number}` : `Page ${number}`);
    void (async () => {
      try {
        const page = await pdf.getPage(number);
        if (disposed) return;
        const base = page.getViewport({ scale: 1 });
        const viewport = page.getViewport({ scale: width * zoom / base.width });
        setAspect(base.height / base.width);
        const resolution = Math.min(window.devicePixelRatio || 1, 3, Math.sqrt(8_000_000 / (viewport.width * viewport.height)),
          4096 / viewport.width, 4096 / viewport.height);
        canvas.width = Math.ceil(viewport.width * resolution);
        canvas.height = Math.ceil(viewport.height * resolution);
        canvas.style.width = `${viewport.width}px`;
        canvas.style.height = `${viewport.height}px`;
        task = page.render({ canvas, viewport, transform: [resolution, 0, 0, resolution, 0, 0] });
        await task.promise;
        if (!disposed) wrapper.appendChild(canvas);
      } catch {
        if (!disposed) setFailed(true);
      }
    })();
    return () => {
      disposed = true;
      task?.cancel();
      canvas.remove();
    };
  }, [pdf, number, width, zoom, arabic, nearby]);

  return <div ref={element} className="pdf-canvas-page" style={{ minHeight: width * zoom * aspect }}>
    {failed && <div role="alert">{arabic ? "تعذّر عرض الصفحة." : "This page could not be rendered."}{" "}
      <button type="button" onClick={retry}>{arabic ? "إعادة المحاولة" : "Retry"}</button></div>}
  </div>;
}

export default function PdfCanvasViewer({ source, title, locale }: { source: string; title: string; locale: "ar" | "en" }) {
  const arabic = locale === "ar";
  const [attempt, setAttempt] = useState(0);
  const [loaded, setLoaded] = useState<{ source: string; attempt: number; pdf?: PDFDocumentProxy }>();
  const [zoom, setZoom] = useState(1);
  const [width, setWidth] = useState(0);
  const scroll = useRef<HTMLDivElement>(null);
  const current = loaded?.source === source && loaded.attempt === attempt ? loaded : undefined;

  useEffect(() => {
    const controller = new AbortController();
    let task: PDFDocumentLoadingTask | undefined;
    void (async () => {
      try {
        const url = new URL(source, location.href);
        if (url.origin !== location.origin || (url.protocol !== "blob:" && !url.pathname.startsWith("/api/v1/")))
          throw new Error("Expected an ACUD document URL");
        const response = await fetch(url, { credentials: "include", cache: "no-store", signal: controller.signal });
        if (!response.ok) throw new Error("PDF unavailable");
        const [data, pdfjs] = await Promise.all([response.arrayBuffer(), import("pdfjs-dist/legacy/build/pdf.mjs")]);
        if (controller.signal.aborted) return;
        pdfjs.GlobalWorkerOptions.workerSrc = "/pdf.worker.min.mjs";
        task = pdfjs.getDocument({ data });
        const pdf = await task.promise;
        if (!controller.signal.aborted) setLoaded({ source, attempt, pdf });
      } catch {
        if (!controller.signal.aborted) setLoaded({ source, attempt });
      }
    })();
    return () => {
      controller.abort();
      void task?.destroy().catch(() => {});
    };
  }, [source, attempt]);

  useEffect(() => {
    const element = scroll.current;
    if (!element) return;
    const observer = new ResizeObserver(([entry]) => setWidth(Math.min(940, Math.max(0, entry.contentRect.width - 24))));
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  const retry = () => setAttempt(value => value + 1);
  return <section className="pdf-canvas-viewer" aria-label={title}>
    {current?.pdf && <div className="pdf-canvas-toolbar">
      <span>{arabic ? `${current.pdf.numPages} صفحة` : `${current.pdf.numPages} ${current.pdf.numPages === 1 ? "page" : "pages"}`}</span>
      <button type="button" aria-label={arabic ? "تصغير" : "Zoom out"} disabled={zoom <= 0.75} onClick={() => setZoom(value => value - 0.25)}>−</button>
      <output>{Math.round(zoom * 100)}%</output>
      <button type="button" aria-label={arabic ? "تكبير" : "Zoom in"} disabled={zoom >= 2.5} onClick={() => setZoom(value => value + 0.25)}>+</button>
    </div>}
    <div className="pdf-canvas-scroll" ref={scroll}>
      {!current ? <div className="pdf-canvas-status" role="status"><span className="pdf-canvas-spinner" aria-hidden="true" />{arabic ? "جارٍ تحميل PDF…" : "Loading PDF…"}</div>
        : !current.pdf ? <div className="pdf-canvas-status" role="alert">
          {arabic ? "تعذّرت معاينة الملف." : "PDF preview could not be loaded."} <button type="button" onClick={retry}>{arabic ? "إعادة المحاولة" : "Retry"}</button>
        </div>
        : width > 0 && Array.from({ length: current.pdf.numPages }, (_, index) =>
          <PdfPage key={source + attempt + "-" + index} pdf={current.pdf!} number={index + 1} width={width} zoom={zoom} arabic={arabic} retry={retry} />)}
    </div>
  </section>;
}
