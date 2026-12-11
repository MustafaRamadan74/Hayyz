"use client";

import Link from "next/link";
import { Icon } from "../../icons";
import type { AssistantDocumentItem } from "../types";
import { downloadBlobWithProgress } from "./api";

export default function DocumentPreviewModal({
  doc,
  locale,
  onClose,
}: {
  doc: AssistantDocumentItem | null;
  locale: "ar" | "en";
  onClose: () => void;
}) {
  if (!doc) return null;
  const ar = locale === "ar";
  const isImage = doc.contentType.startsWith("image/") || /\.(png|jpe?g|webp|gif)$/i.test(doc.originalFilename);
  const isPdf = doc.contentType === "application/pdf" || /\.pdf$/i.test(doc.originalFilename);
  const src = doc.previewUrl || doc.downloadUrl || "";

  return (
    <div className="ai-modal-backdrop" role="dialog" aria-modal="true" aria-label={doc.title}>
      <div className="ai-modal-card ai-modal-wide">
        <header className="ai-modal-head">
          <div>
            <h3>{doc.title || doc.originalFilename}</h3>
            <p className="review-subtle">
              {doc.parcelLabel ? `${doc.parcelLabel} · ` : ""}
              {doc.originalFilename} · {(doc.sizeBytes / 1024).toFixed(1)} KB ·{" "}
              {doc.approved ? (ar ? "مستند معتمد" : "Approved Document") : (ar ? "قيد المراجعة / مسودة" : "Pending / Draft")}
            </p>
          </div>
          <div className="ai-modal-actions">
            {doc.downloadUrl && (
              <button
                type="button"
                className="ui-button secondary"
                onClick={() =>
                  void downloadBlobWithProgress(
                    doc.downloadUrl!,
                    doc.originalFilename,
                    ar ? "جارٍ تحميل المستند…" : "Downloading document…",
                    ar ? "تم تحميل المستند." : "Document downloaded.",
                    ar ? "تعذر تحميل المستند." : "Download failed.",
                  )
                }
              >
                <Icon name="download" size={15} />
                {ar ? "تنزيل" : "Download"}
              </button>
            )}
            {doc.inspectUrl && (
              <Link href={doc.inspectUrl} className="ui-button secondary" onClick={onClose}>
                <Icon name="external" size={15} />
                {ar ? "فتح ملف القطعة" : "Inspect Parcel"}
              </Link>
            )}
            <button type="button" className="icon-button" onClick={onClose} aria-label={ar ? "إغلاق" : "Close"}>
              <Icon name="close" size={16} />
            </button>
          </div>
        </header>

        <div className="ai-modal-body ai-doc-viewer">
          {!doc.canOpen || !src ? (
            <div className="ai-doc-blocked">
              <Icon name="shield" size={28} />
              <p>{ar ? "هذا المستند محمي في مرحلة المراجعة ولا تملك صلاحية فتحه مباشرة." : "This draft/restricted document requires higher review privileges to preview."}</p>
            </div>
          ) : isImage ? (
            <img src={src} alt={doc.title} className="ai-doc-img" />
          ) : isPdf ? (
            <iframe src={src} title={doc.title} className="ai-doc-frame" />
          ) : (
            <div className="ai-doc-blocked">
              <Icon name="file" size={28} />
              <p>{ar ? "المعاينة غير متاحة لهذا الامتداد داخل المتصفح — يمكنك تنزيل الملف مباشرة." : "Inline preview is unavailable for this extension — download the file directly."}</p>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
