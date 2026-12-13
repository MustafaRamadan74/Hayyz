"use client";

import { useId, useRef, useState, type FormEvent } from "react";
import Link from "next/link";
import { toast } from "sonner";
import { usePreferences } from "../preferences";
import { Icon } from "../icons";
import { textDirection } from "../lib/workspace";
import { sessionPost, sessionUpload } from "../lib/session-client";
import { chooseDirectory, saveTicketVersion, useDirectoryPickerSupport } from "../lib/local-copy";
import { officeCopy, type OfficeCopy } from "./copy";
import { useOfficeRead } from "./data";
import CadParcelPreview from "./cad-parcel-preview";
import { FilePreview, OfficeDialog } from "./dialog";
import { dateLabel, OfficePager, OfficeValue, ReadNotice } from "./presentation";
import type { DocumentVersion } from "./types";

function filesPath(featureId: string, document?: DocumentVersion) {
  const root = "features/" + featureId + "/documents";
  return document ? root + "/" + document.documentId + "/versions" : root;
}

type UploadError = "uploadDenied" | "uploadSize" | "uploadType" | "uploadError";

function UploadDialog({ path, previous, close, saved }: {
  path: string; previous: DocumentVersion | null; close: () => void;
  saved: (value: DocumentVersion, device: "verified" | "unavailable" | "conflict" | null) => void;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const id = useId();
  const uploadKey = useRef<string | null>(null);
  const [pending, setPending] = useState(false);
  const [title, setTitle] = useState("");
  const [folder, setFolder] = useState<FileSystemDirectoryHandle>();
  const pickerAvailable = useDirectoryPickerSupport();
  const [error, setError] = useState<UploadError | null>(null);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending) return;
    const payload = new FormData(event.currentTarget);
    if (!payload.get("documentDate")) payload.delete("documentDate");
    if (previous) payload.append("expectedVersion", String(previous.versionNo));
    uploadKey.current ??= crypto.randomUUID();
    setPending(true);
    setError(null);
    try {
      const response = await sessionUpload(path, payload, uploadKey.current);
      if (response.ok) {
        const version = await response.json() as DocumentVersion;
        let device: "verified" | "unavailable" | "conflict" | null = null;
        if (folder && version.ticketId) {
          try {
            await saveTicketVersion(folder,version.ticketId,version.documentId,version.versionNo);
            device = "verified";
          } catch (error) {
            device = error instanceof Error && error.message === "conflict" ? "conflict" : "unavailable";
          }
        }
        saved(version,device);
        return;
      }
      setError(response.status === 403 ? "uploadDenied" : response.status === 413 ? "uploadSize"
        : response.status === 415 ? "uploadType" : "uploadError");
    } catch {
      setError("uploadError");
    } finally {
      setPending(false);
    }
  }

  return <OfficeDialog title={previous ? labels.addVersion : labels.uploadDocument} onClose={close} locked={pending}>
    <form className="ui-form office-upload" onSubmit={submit} onChange={() => { uploadKey.current = null; }} aria-busy={pending}>
      <fieldset disabled={pending}>
        {previous ? <p><OfficeValue value={previous.title} /></p> : <>
          <label htmlFor={id + "-title"}>{labels.title}</label>
          <input id={id + "-title"} name="title" autoComplete="off" required maxLength={240}
            dir={textDirection(title)} value={title} onChange={event => setTitle(event.target.value)} />
        </>}
        <label htmlFor={id + "-date"}>{labels.date}</label>
        <input id={id + "-date"} name="documentDate" type="date" />
        <label htmlFor={id + "-reason"}>{locale === "ar" ? "سبب التحديث" : "Reason for update"}</label>
        <textarea id={id + "-reason"} name="reason" required maxLength={4000} />
        <label htmlFor={id + "-file"}>{labels.file}</label>
        <input
          id={id + "-file"}
          type="file"
          name="file"
          accept=".pdf,.jpg,.jpeg,.png,.webp,.gif,.xlsx,.xls,.csv,.docx,.doc,.pptx,.ppt,.txt,.dwg,.dxf,.zip"
          aria-describedby={id + "-hint"}
          required
        />
        <p id={id + "-hint"} className="office-note">{labels.fileHint}</p>
        {pickerAvailable && <button className="ui-button secondary" type="button" onClick={async () => {
          try { setFolder(await chooseDirectory()); } catch { setFolder(undefined); }
        }}>{folder ? (locale === "ar" ? "تم اختيار مجلد الجهاز" : "Device folder selected")
          : (locale === "ar" ? "اختيار مجلد نسخة الجهاز" : "Choose device copy folder")}</button>}
      </fieldset>
      {error && <p role="alert" className="inline-status">{labels[error]}</p>}
      <div className="office-dialog-actions">
        <button disabled={pending} className="ui-button primary" type="submit"><Icon name="upload" />
          {pending ? labels.uploading : labels.upload}</button>
      </div>
    </form>
  </OfficeDialog>;
}

function VersionList({ featureId, document, open, labels, requestRemoval }: {
  featureId: string; document: DocumentVersion; open: (version: DocumentVersion) => void; labels: OfficeCopy;
  requestRemoval?: (version: DocumentVersion) => void;
}) {
  const [page, setPage] = useState(1);
  const { locale } = usePreferences();
  const versions = useOfficeRead<DocumentVersion[]>(filesPath(featureId, document) + "?page=" + page);
  if (!versions.data) return <ReadNotice {...versions} labels={labels} />;
  return <>
    <ol className="office-versions" aria-label={labels.versions}>
      {versions.data.map(version => {
        const path = "/api/v1/" + filesPath(featureId, version) + "/" + version.versionNo;
        return <li key={version.versionNo}>
          <div className="version-name">
            <strong>{labels.version} <bdi dir="ltr">{version.versionNo}</bdi></strong>
            <span><OfficeValue value={version.originalFilename} /></span>
            <time dateTime={version.uploadedAt}>{labels.uploaded} {dateLabel(version.uploadedAt, locale, true)}</time>
            {version.documentDate && <span>{labels.date.split(" (")[0]} {dateLabel(version.documentDate + "T12:00:00Z", locale)}</span>}
            <bdi dir="ltr" className="technical">{(version.sizeBytes / 1024).toFixed(1)} KiB</bdi>
          </div>
          <div className="office-inline-actions">
            <button className="ui-button secondary" type="button" onClick={() => open(version)}>{labels.preview}</button>
            <a href={path + "/download"} className="ui-button secondary" download><Icon name="download" />{labels.download}</a>
            <Link className="ui-button secondary" href={{ pathname: "/workspace/messages",
              query: { featureId, documentId: version.documentId, versionNo: version.versionNo } }}>
              {locale === "ar" ? "مشاركة في رسالة" : "Share in Chat"}</Link>
            {requestRemoval && <button className="ui-button secondary" type="button" onClick={() => requestRemoval(version)}>
              {locale === "ar" ? "طلب إزالة الإصدار" : "Request version removal"}</button>}
          </div>
        </li>;
      })}
    </ol>
    <OfficePager labels={labels} page={page} canNext={page * 25 < document.versionNo} change={setPage} />
  </>;
}

export default function Documents({ featureId, canUpload }: { featureId: string; canUpload: boolean }) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const [page, setPage] = useState(1);
  const [expanded, setExpanded] = useState<string | null>(null);
  const [preview, setPreview] = useState<DocumentVersion | null>(null);
  const [upload, setUpload] = useState<{ previous: DocumentVersion | null } | null>(null);
  const [receipt, setReceipt] = useState<DocumentVersion | null>(null);
  const [removalNotice, setRemovalNotice] = useState("");
  const [removalTarget, setRemovalTarget] = useState<{ document: DocumentVersion; versionNo?: number } | null>(null);
  const [removalReason, setRemovalReason] = useState("");
  const [removalBusy, setRemovalBusy] = useState(false);
  const [device, setDevice] = useState<"verified" | "unavailable" | "conflict" | null>(null);
  const docs = useOfficeRead<DocumentVersion[]>(filesPath(featureId) + "?page=" + page);
  const id = useId();
  const items = docs.data;
  const previewPath = preview && "/api/v1/" + filesPath(featureId, preview) + "/" + preview.versionNo;

  function saved(document: DocumentVersion, deviceStatus: typeof device) {
    if (!upload?.previous) setPage(1);
    setUpload(null);
    setReceipt(document);
    setDevice(deviceStatus);
    setExpanded(document.documentId);
    docs.retry();
    toast.success(labels.uploadDone);
    window.dispatchEvent(new Event("acud:work-updated"));
  }

  async function submitRemoval(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!removalTarget || !removalReason.trim() || removalBusy) return;
    setRemovalBusy(true);
    setRemovalNotice("");
    try {
      const response = await sessionPost(
        "document-removals/documents/" + removalTarget.document.documentId,
        {
          versionNo: removalTarget.versionNo ?? null,
          expectedVersion: removalTarget.document.versionNo,
          reason: removalReason.trim(),
        },
      );
      if (!response.ok) {
        const problem = await response.json().catch(() => null);
        throw new Error(problem?.title ?? (response.status === 404
          ? (locale === "ar" ? "فقط الحساب الذي رفع هذا الإصدار يمكنه طلب إزالته." : "Only the uploader of this document version can request removal.")
          : (locale === "ar" ? "تعذّر تقديم الطلب. راجع الإصدار والصلاحية." : "Could not submit the request. Check the version and access grant.")));
      }
      const msg = locale === "ar" ? "تم تسجيل طلب إزالة المستند وإرساله للمراجعة." : "Document removal request submitted for approval.";
      setRemovalNotice(msg);
      toast.success(msg);
      setRemovalTarget(null);
      setRemovalReason("");
      window.dispatchEvent(new Event("acud:work-updated"));
    } catch (err) {
      const msg = err instanceof Error ? err.message : (locale === "ar" ? "تعذّر تقديم الطلب. راجع الإصدار والصلاحية." : "Could not submit the request. Check the version and access grant.");
      setRemovalNotice(msg);
      toast.error(msg);
    } finally {
      setRemovalBusy(false);
    }
  }

  return <section className="office-documents">
    {canUpload && <div className="office-actions">
      <button type="button" className="ui-button primary" onClick={() => setUpload({ previous: null })}>
        <Icon name="upload" />{labels.uploadDocument}</button>
    </div>}
    {receipt && <p className="office-confirm" role="status">{labels.uploadDone} {labels.version} <bdi dir="ltr">{receipt.versionNo}</bdi></p>}
    {removalNotice && <p role="status">{removalNotice}</p>}
    {device && <p role="status">{device === "verified"
      ? (locale === "ar" ? "اتحفظت نسخة الجهاز وتم التحقق منها." : "Device copy saved and verified.")
      : device === "conflict"
        ? (locale === "ar" ? "فيه ملف مختلف في المجلد. استخدم تنزيل ZIP." : "A different file exists at that path. Use ZIP.")
        : (locale === "ar" ? "تعذّر حفظ نسخة الجهاز. استخدم تنزيل ZIP." : "Could not save the device copy. Use ZIP.")}</p>}
    {!items ? <ReadNotice {...docs} labels={labels} /> : <>
      {!items.length && <p className="office-note" role="status">{labels.noDocuments}</p>}
      <ul className="office-doc-list">
        {items.map(doc => <li key={doc.documentId}>
          <div className="office-doc-row">
            <div className="office-doc-label"><Icon name="file" /><div>
              <h3><OfficeValue value={doc.title} /></h3>
              <span>{labels.version} <bdi dir="ltr">{doc.versionNo}</bdi> · {dateLabel(doc.uploadedAt, locale)}</span>
            </div></div>
            <div className="office-inline-actions">
              <button className="ui-button secondary" type="button" onClick={() => setPreview(doc)}>{labels.preview}</button>
              <Link className="ui-button secondary" href={{ pathname: "/workspace/messages",
                query: { featureId, documentId: doc.documentId, versionNo: doc.versionNo } }}>
                {locale === "ar" ? "مشاركة في الرسائل" : "Share in messages"}</Link>
              <button className="ui-button secondary" aria-expanded={expanded === doc.documentId}
                aria-controls={id + doc.documentId} type="button"
                onClick={() => setExpanded(expanded === doc.documentId ? null : doc.documentId)}>{labels.versions}</button>
              {canUpload && <button className="ui-button secondary" type="button"
                onClick={() => setUpload({ previous: doc })}>{labels.addVersion}</button>}
              {canUpload && <button className="ui-button secondary" type="button" onClick={() => { setRemovalReason(""); setRemovalTarget({ document: doc }); }}>
                {locale === "ar" ? "طلب إزالة المستند" : "Request document removal"}</button>}
            </div>
          </div>
          <div id={id + doc.documentId} hidden={expanded !== doc.documentId}>
            {expanded === doc.documentId && <VersionList featureId={featureId} document={doc} labels={labels} open={setPreview}
              requestRemoval={canUpload ? version => { setRemovalReason(""); setRemovalTarget({ document: doc, versionNo: version.versionNo }); } : undefined} />}
          </div>
        </li>)}
      </ul>
      <OfficePager page={page} canNext={items.length === 25} labels={labels} change={setPage} />
    </>}
    {removalTarget && (
      <OfficeDialog
        title={locale === "ar" ? "طلب إزالة مستند" : "Request document removal"}
        locked={removalBusy}
        onClose={() => { if (!removalBusy) setRemovalTarget(null); }}
      >
        <form onSubmit={e => void submitRemoval(e)} style={{ padding: "16px", display: "grid", gap: "12px" }}>
          <p className="office-note">
            <strong dir="auto">{removalTarget.document.title}</strong>
            {removalTarget.versionNo ? ` · v${removalTarget.versionNo}` : ` · v${removalTarget.document.versionNo}`}
          </p>
          <label style={{ display: "grid", gap: "6px", fontWeight: 600, fontSize: ".88rem" }}>
            {locale === "ar" ? "سبب طلب الإزالة" : "Removal request reason"}
            <textarea
              rows={3}
              required
              maxLength={2000}
              dir={textDirection(removalReason)}
              value={removalReason}
              disabled={removalBusy}
              onChange={e => setRemovalReason(e.target.value)}
              placeholder={locale === "ar" ? "اذكر سبب طلب إزالة المستند…" : "State the reason for removing this document…"}
              style={{ padding: "8px 10px", border: "1px solid var(--line)", borderRadius: "8px" }}
            />
          </label>
          <div style={{ display: "flex", justifyContent: "flex-end", gap: "8px" }}>
            <button type="button" className="ui-button secondary" disabled={removalBusy} onClick={() => setRemovalTarget(null)}>
              {labels.cancel}
            </button>
            <button type="submit" className="ui-button primary" disabled={removalBusy || !removalReason.trim()}>
              {removalBusy ? labels.loading : (locale === "ar" ? "إرسال الطلب" : "Submit request")}
            </button>
          </div>
        </form>
      </OfficeDialog>
    )}
    {upload && <UploadDialog
      path={upload.previous ? filesPath(featureId, upload.previous) : filesPath(featureId)}
      previous={upload.previous} close={() => setUpload(null)} saved={saved} />}
    {preview && previewPath && (/\.(?:dwg|dxf)$/i.test(preview.originalFilename)
      ? <CadParcelPreview featureId={featureId} file={preview} onClose={() => setPreview(null)} />
      : <FilePreview title={preview.title} source={previewPath + "/preview"} inspectPath={previewPath + "/inspect"} type={preview.contentType}
      name={preview.originalFilename} download={previewPath + "/download"} onClose={() => setPreview(null)} />)}
  </section>;
}
