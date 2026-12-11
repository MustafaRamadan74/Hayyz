"use client";

import { useEffect, useState } from "react";
import { Icon } from "../../icons";
import type { AssistantTablePreview } from "../types";
import { apiJson, downloadBlobWithProgress } from "./api";

export default function ServerPaginatedTable({
  initialTable,
  locale,
  onSelectParcel,
}: {
  initialTable: AssistantTablePreview;
  locale: "ar" | "en";
  onSelectParcel?: (parcelOrId: string) => void;
}) {
  const ar = locale === "ar";
  const [data, setData] = useState<AssistantTablePreview>(initialTable);
  const [page, setPage] = useState(initialTable.page || 1);
  const [pageSize] = useState(50);
  const [sortBy, setSortBy] = useState<string>("parcelNumber");
  const [sortOrder, setSortOrder] = useState<"asc" | "desc">("asc");
  const [searchQ, setSearchQ] = useState("");
  const [loading, setLoading] = useState(false);
  const [pdfOrientation, setPdfOrientation] = useState<"landscape" | "portrait">("landscape");
  const [pdfMode, setPdfMode] = useState<"full" | "summary">("full");

  useEffect(() => {
    setData(initialTable);
    setPage(initialTable.page || 1);
  }, [initialTable]);

  async function fetchPage(nextPage: number, nextSortBy: string, nextOrder: "asc" | "desc", nextQ: string) {
    setLoading(true);
    try {
      const qs = new URLSearchParams({
        page: String(nextPage),
        pageSize: String(pageSize),
        sortBy: nextSortBy,
        sortOrder: nextOrder,
      });
      if (nextQ.trim()) qs.set("q", nextQ.trim());
      const res = await apiJson<AssistantTablePreview>(`assistant/export/${initialTable.exportToken}/rows?${qs.toString()}`);
      setData(res);
      setPage(res.page);
    } finally {
      setLoading(false);
    }
  }

  function handleSort(colKey: string) {
    const nextOrder = sortBy === colKey && sortOrder === "asc" ? "desc" : "asc";
    setSortBy(colKey);
    setSortOrder(nextOrder);
    void fetchPage(1, colKey, nextOrder, searchQ);
  }

  const totalPages = Math.max(1, Math.ceil((data.totalRows || 1) / pageSize));

  return (
    <section className="ai-table-block">
      <div className="ai-table-toolbar">
        <div className="ai-table-search">
          <Icon name="search" size={14} />
          <input
            type="search"
            value={searchQ}
            onChange={e => {
              const v = e.target.value;
              setSearchQ(v);
              void fetchPage(1, sortBy, sortOrder, v);
            }}
            placeholder={ar ? "تصفية داخل الجدول…" : "Filter rows…"}
            aria-label={ar ? "تصفية الجدول" : "Filter table"}
          />
          <span className="ai-row-count">{data.totalRows} {ar ? "سجل" : "rows"}</span>
        </div>

        <div className="ai-export-toolbar">
          <button
            type="button"
            className="ui-button secondary ai-btn-sm"
            onClick={() =>
              void downloadBlobWithProgress(
                `/api/v1/assistant/export/${data.exportToken}?format=xlsx&lang=${locale}`,
                `acud-parcels-${data.exportToken.slice(0, 8)}.xlsx`,
                ar ? "جارٍ تجهيز ملف Excel (SAX)…" : "Generating Streaming Excel (.xlsx)…",
                ar ? "تم تحميل ملف Excel بالبيانات والإجمالي." : "Excel (.xlsx) downloaded with grand totals.",
                ar ? "تعذر تصدير Excel." : "Excel export failed.",
              )
            }
          >
            <Icon name="download" size={14} />
            {ar ? "تصدير Excel (.xlsx)" : "Export Excel (.xlsx)"}
          </button>

          <select
            className="ai-select-sm"
            value={pdfOrientation}
            onChange={e => setPdfOrientation(e.target.value as "landscape" | "portrait")}
            aria-label={ar ? "اتجاه الطباعة" : "PDF Orientation"}
          >
            <option value="landscape">{ar ? "أفقي" : "Landscape"}</option>
            <option value="portrait">{ar ? "رأسي" : "Portrait"}</option>
          </select>

          <select
            className="ai-select-sm"
            value={pdfMode}
            onChange={e => setPdfMode(e.target.value as "full" | "summary")}
            aria-label={ar ? "نطاق PDF" : "PDF Scope"}
          >
            <option value="full">{ar ? "كشف كامل" : "Full Tables"}</option>
            <option value="summary">{ar ? "ملخص تنفيذي" : "Summary Only"}</option>
          </select>

          <button
            type="button"
            className="ui-button secondary ai-btn-sm"
            onClick={() =>
              void downloadBlobWithProgress(
                `/api/v1/assistant/export/${data.exportToken}?format=pdf&orientation=${pdfOrientation}&mode=${pdfMode}&lang=${locale}`,
                `acud-report-${data.exportToken.slice(0, 8)}.pdf`,
                ar ? "جارٍ توليد ودمج ملف PDF (Chromium)…" : "Rendering & merging Chunked PDF…",
                ar ? "تم تصدير ملف PDF بنجاح." : "Chunked PDF report downloaded.",
                ar ? "تعذر تصدير PDF." : "PDF export failed.",
              )
            }
          >
            <Icon name="printer" size={14} />
            {ar ? "تصدير PDF" : "Export PDF"}
          </button>
        </div>
      </div>

      <div className="ai-table-scroll">
        <table className={`ai-data-table ${loading ? "is-loading" : ""}`}>
          <thead>
            <tr>
              {data.columns.map(col => (
                <th key={col.key}>
                  <button type="button" className="ai-sort-btn" onClick={() => handleSort(col.key)}>
                    <span>{ar ? col.labelAr : col.labelEn}</span>
                    <Icon name="sort" size={12} />
                  </button>
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {data.rows.length === 0 ? (
              <tr>
                <td colSpan={Math.max(1, data.columns.length)} className="ai-table-empty">
                  {ar ? "لا توجد نتائج مطابقة في هذه الصفحة." : "No matching rows on this page."}
                </td>
              </tr>
            ) : (
              data.rows.map((row, idx) => (
                <tr key={idx}>
                  {data.columns.map(col => {
                    const val = row[col.key];
                    const isCode = col.key === "parcelNumber";
                    return (
                      <td key={col.key} dir={col.numeric ? "ltr" : undefined} className={col.numeric ? "is-num" : undefined}>
                        {isCode && onSelectParcel && val ? (
                          <button type="button" className="ai-code-link" onClick={() => onSelectParcel(String(val))}>
                            {String(val)}
                          </button>
                        ) : val === null || val === undefined ? (
                          "—"
                        ) : typeof val === "number" ? (
                          val.toLocaleString(ar ? "ar-EG" : "en-US", { maximumFractionDigits: 4 })
                        ) : (
                          String(val)
                        )}
                      </td>
                    );
                  })}
                </tr>
              ))
            )}
          </tbody>
          {data.grandTotals && Object.keys(data.grandTotals).length > 0 && (
            <tfoot>
              <tr>
                {data.columns.map((col, idx) => {
                  if (idx === 0) return <th key={col.key}>{ar ? "الإجمالي الكلي" : "Grand Totals"}</th>;
                  const tv = data.grandTotals[col.key] ?? (col.key === "areaSqM" ? data.grandTotals.totalAreaSqM : col.key === "areaFeddan" ? data.grandTotals.totalAreaFeddan : null);
                  return (
                    <th key={col.key} dir={col.numeric ? "ltr" : undefined} className={col.numeric ? "is-num" : undefined}>
                      {tv === null || tv === undefined
                        ? ""
                        : typeof tv === "number"
                          ? tv.toLocaleString(ar ? "ar-EG" : "en-US", { maximumFractionDigits: 4 })
                          : String(tv)}
                    </th>
                  );
                })}
              </tr>
            </tfoot>
          )}
        </table>
      </div>

      {totalPages > 1 && (
        <div className="ai-pager">
          <button type="button" className="ui-button subtle ai-btn-sm" disabled={page <= 1 || loading} onClick={() => void fetchPage(page - 1, sortBy, sortOrder, searchQ)}>
            {ar ? "السابق" : "Previous"}
          </button>
          <span>{page} / {totalPages}</span>
          <button type="button" className="ui-button subtle ai-btn-sm" disabled={page >= totalPages || loading} onClick={() => void fetchPage(page + 1, sortBy, sortOrder, searchQ)}>
            {ar ? "التالي" : "Next"}
          </button>
        </div>
      )}
    </section>
  );
}
