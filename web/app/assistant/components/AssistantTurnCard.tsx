"use client";

import Link from "next/link";
import { Fragment, useState } from "react";
import { toast } from "sonner";
import { Icon } from "../../icons";
import type {
  AssistantDocumentItem,
  AssistantLayoutResult,
  AssistantOrPayload,
  AssistantSuggestedAction,
  ConversationTurn,
} from "../types";
import { primaryParcelRole, rolePath, type WorkspaceRole } from "../../lib/workspace";
import ServerPaginatedTable from "./ServerPaginatedTable";

function renderFormattedText(text: string) {
  return text.split("\n").map((line, lIdx) => (
    <p key={lIdx} className="ai-para">
      {line.split(/(\*\*[^*]+\*\*)/g).map((part, idx) =>
        part.startsWith("**") && part.endsWith("**") ? (
          <strong key={idx}>{part.slice(2, -2)}</strong>
        ) : (
          <Fragment key={idx}>{part}</Fragment>
        ),
      )}
    </p>
  ));
}

export default function AssistantTurnCard({
  turn,
  locale,
  roles,
  onSelectParcelChoice,
  onFollowupClick,
  onHighlightParcels,
  onOpenDocument,
  onOpenLayout,
  onOpenInOrStudio,
  onRegenerate,
  onExportBriefPdf,
}: {
  turn: ConversationTurn;
  locale: "ar" | "en";
  roles: WorkspaceRole[];
  onSelectParcelChoice: (parcelLabel: string, featureId: string, originalQuestion: string) => void;
  onFollowupClick: (action: AssistantSuggestedAction) => void;
  onHighlightParcels: (ids: string[], reason?: string | null) => void;
  onOpenDocument: (doc: AssistantDocumentItem) => void;
  onOpenLayout: (layout: AssistantLayoutResult) => void;
  onOpenInOrStudio: (plan: AssistantOrPayload) => void;
  onRegenerate: (turn: ConversationTurn) => void;
  onExportBriefPdf: (turn: ConversationTurn) => void;
}) {
  const ar = locale === "ar";
  const inspectRole = primaryParcelRole(roles);
  const { reply } = turn;
  const answer = ar ? (reply.answerAr || reply.answerEn || "") : (reply.answerEn || reply.answerAr || "");
  const [openWhyIds, setOpenWhyIds] = useState<Record<string, boolean>>({});

  async function copyNarrative() {
    if (!answer) return;
    try {
      await navigator.clipboard.writeText(answer);
      toast.success(ar ? "تم نسخ الإجابة التحليلية." : "Analysis copied to clipboard.");
    } catch {
      toast.error(ar ? "تعذر النسخ." : "Copy failed.");
    }
  }

  return (
    <article className="ai-turn">
      <div className="ai-user-msg">
        {turn.parcelHint && <span className="ai-parcel-pill">{turn.parcelHint}</span>}
        <p>{turn.question}</p>
      </div>

      <div className="ai-bot-msg">
        <div className="ai-bot-head">
          <div className="ai-bot-id">
            <span className="ai-bot-badge"><Icon name="assistant" size={14} /></span>
            <strong>{ar ? "مساعد ACUD الذكي" : "ACUD AI Analyst"}</strong>
            {reply.toolName && <span className="ai-tool-tag">{reply.toolName}</span>}
            {reply.fastPath && <span className="ai-fastpath-tag">{ar ? "مسار فوري ($0)" : "FastPath ($0)"}</span>}
            {reply.verifierPassed && <span className="ai-guard-tag">{ar ? "تم تدقيق الأرقام" : "Numbers checked"}</span>}
          </div>

          {!turn.streaming && (
            <div className="ai-bot-telemetry" dir="ltr">
              {reply.provider && <span>{reply.provider}</span>}
              {typeof reply.latencyMs === "number" && reply.latencyMs > 0 && <span>{reply.latencyMs}ms</span>}
              {typeof reply.cachedTokens === "number" && reply.cachedTokens > 0 && <span>Cached:{reply.cachedTokens}t</span>}
              {typeof reply.estimatedCostUsd === "number" && reply.estimatedCostUsd > 0 && (
                <span>${reply.estimatedCostUsd.toFixed(5)}</span>
              )}
            </div>
          )}
        </div>

        {turn.streaming && turn.statusStep && (
          <div className="ai-stream-status" role="status">
            <span className="ai-pulse-dot" aria-hidden="true" />
            <span>{turn.statusStep}</span>
          </div>
        )}

        {answer && <div className="ai-answer-body">{renderFormattedText(answer)}</div>}

        {/* ChooseParcel disambiguation list */}
        {reply.status === "ChooseParcel" && reply.matches && reply.matches.length > 0 && (
          <div className="ai-match-picker">
            {reply.matches.map(m => (
              <button
                key={m.featureId}
                type="button"
                className="ai-match-item"
                onClick={() => onSelectParcelChoice(m.label, m.featureId, turn.question)}
              >
                <strong>{m.label}</strong>
                <span>{m.district ?? "—"} · {m.project ?? ""}</span>
              </button>
            ))}
          </div>
        )}

        {/* Executive KPI Grid */}
        {reply.kpis && reply.kpis.length > 0 && (
          <div className="ai-kpi-grid">
            {reply.kpis.map(k => (
              <div key={k.key} className={`ai-kpi accent-${k.accent}`}>
                <small>{ar ? k.labelAr : k.labelEn}</small>
                <strong dir="ltr">{k.value}</strong>
                <span>{ar ? k.subtextAr : k.subtextEn}</span>
              </div>
            ))}
          </div>
        )}

        {/* Breakdown Progress Bars */}
        {reply.breakdown && reply.breakdown.length > 0 && (
          <div className="ai-breakdown">
            {reply.breakdown.map((b, idx) => (
              <div key={idx} className="ai-bd-row">
                <div className="ai-bd-head">
                  <strong>{ar ? b.labelAr : b.labelEn}</strong>
                  <span dir="ltr">{b.percent}% · {ar ? b.detailAr : b.detailEn}</span>
                </div>
                <div className="ai-bd-track">
                  <div className="ai-bd-fill" style={{ width: `${Math.min(100, Math.max(2, b.percent))}%` }} />
                </div>
              </div>
            ))}
          </div>
        )}

        {/* Key Facts Grid */}
        {reply.facts && Object.keys(reply.facts).length > 0 && (
          <dl className="ai-facts-grid">
            {Object.entries(reply.facts).map(([k, v]) => (
              <div key={k}>
                <dt>{k}</dt>
                <dd>{v}</dd>
              </div>
            ))}
          </dl>
        )}

        {/* Comparison Matrix */}
        {reply.comparison && reply.comparison.items.length > 0 && (
          <div className="ai-card-panel">
            <div className="ai-panel-title">
              <strong>{ar ? "مصفوفة المقارنة الموضوعية (فدان = 4200.8335 م²)" : "Entity Comparison Matrix (1 Feddan = 4200.8335 m²)"}</strong>
            </div>
            <div className="ai-table-scroll">
              <table className="ai-data-table">
                <thead>
                  <tr>
                    <th>{ar ? "الكيان المطلوب" : "Entity"}</th>
                    <th>{ar ? "الحالة" : "Registry"}</th>
                    <th>{ar ? "القطع" : "Parcels"}</th>
                    <th>{ar ? "المساحة (م²)" : "Area (m²)"}</th>
                    <th>{ar ? "فدان" : "Feddan"}</th>
                    <th>{ar ? "نسبة التصرف" : "Transacted %"}</th>
                    <th>{ar ? "التراخيص" : "Licensed %"}</th>
                    <th>{ar ? "المخالفات" : "Violations"}</th>
                    <th>{ar ? "متوسط الصحة" : "Health"}</th>
                  </tr>
                </thead>
                <tbody>
                  {reply.comparison.items.map((item, i) => (
                    <tr key={i}>
                      <td><strong>{item.resolvedEntity}</strong></td>
                      <td>
                        {item.registeredInSystem
                          ? <span className="ai-badge-ok">{ar ? "مسجل" : "Registered"}</span>
                          : <span className="ai-badge-warn">{ar ? "غير مسجل" : "Unregistered"}</span>}
                      </td>
                      <td dir="ltr" className="is-num">{item.parcelCount}</td>
                      <td dir="ltr" className="is-num">{Math.round(item.totalAreaSqM).toLocaleString()}</td>
                      <td dir="ltr" className="is-num">{item.totalAreaFeddan.toFixed(4)}</td>
                      <td dir="ltr" className="is-num">{item.transactedPercent}%</td>
                      <td dir="ltr" className="is-num">{item.licensedPercent}%</td>
                      <td dir="ltr" className="is-num">{item.violationCount}</td>
                      <td dir="ltr" className="is-num">{item.avgHealthScore}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        )}

        {/* Data Quality Audit Card */}
        {reply.qualityAudit && (
          <div className="ai-card-panel">
            <div className="ai-panel-title">
              <strong>{ar ? "فحص جودة البيانات وتدقيق الفجوات" : "Data Quality & Freshness Audit"}</strong>
              <span>
                {ar
                  ? `تم فحص ${reply.qualityAudit.auditedCount} · مكتمل ${reply.qualityAudit.cleanCount} · يحتاج استكمال ${reply.qualityAudit.flaggedCount}`
                  : `Audited ${reply.qualityAudit.auditedCount} · Clean ${reply.qualityAudit.cleanCount} · Flagged ${reply.qualityAudit.flaggedCount}`}
              </span>
            </div>
            {reply.qualityAudit.items.length > 0 && (
              <div className="ai-audit-list">
                {reply.qualityAudit.items.slice(0, 12).map(q => (
                  <div key={q.featureId} className="ai-audit-item">
                    <div>
                      <strong>{q.parcelNumber}</strong> · <small>{q.district}</small>
                      <div className="ai-gap-pills">
                        {q.gapCodes.map(g => <span key={g} className="ai-badge-warn">{g}</span>)}
                      </div>
                    </div>
                    <div className="ai-modal-actions">
                      <button type="button" className="ui-button subtle ai-btn-sm" onClick={() => onHighlightParcels([q.featureId], q.parcelNumber)}>
                        <Icon name="mapPin" size={13} />
                      </button>
                      <Link href={q.fixPath} className="ui-button secondary ai-btn-sm">
                        <Icon name="edit" size={13} />
                        {ar ? "إصلاح فوري (1-Click)" : "1-Click Fix"}
                      </Link>
                    </div>
                  </div>
                ))}
              </div>
            )}
          </div>
        )}

        {/* Timeline & Geometry Diff */}
        {reply.history && reply.history.length > 0 && (
          <div className="ai-card-panel">
            <div className="ai-panel-title">
              <strong>{ar ? "السجل الزمني والفروقات الهندسية (Geometry Diff)" : "Parcel Timeline & Geometry Diff"}</strong>
            </div>
            <div className="ai-timeline">
              {reply.history.map(h => (
                <div key={h.requestId} className="ai-tl-row">
                  <div className="ai-tl-dot" />
                  <div className="ai-tl-body">
                    <div className="ai-tl-head">
                      <strong>{h.operation} · {h.status}</strong>
                      {h.isDraft && <span className="ai-badge-warn">{ar ? "مسودة / مقيدة" : "Draft / Gated"}</span>}
                      <span className="review-subtle" dir="ltr">{new Date(h.occurredAt).toLocaleString()}</span>
                    </div>
                    {h.geometryDiff && (
                      <div className="ai-geom-diff" dir="ltr">
                        Area: {h.geometryDiff.areaBeforeSqM.toLocaleString()} m² → {h.geometryDiff.areaAfterSqM.toLocaleString()} m²
                        {" "}({h.geometryDiff.deltaPercent >= 0 ? `+${h.geometryDiff.deltaPercent}%` : `${h.geometryDiff.deltaPercent}%`})
                        {" · "}Centroid Shift: {h.geometryDiff.centroidShiftMetres} m
                      </div>
                    )}
                    {h.notes && <p className="review-subtle">{h.notes}</p>}
                  </div>
                </div>
              ))}
            </div>
          </div>
        )}

        {/* Unified Documents Cards */}
        {reply.documents && reply.documents.length > 0 && (
          <div className="ai-card-panel">
            <div className="ai-panel-title">
              <strong>{ar ? `المستندات والملفات المرتبطة (${reply.documents.length})` : `Matched Documents & Submissions (${reply.documents.length})`}</strong>
            </div>
            <div className="ai-doc-grid">
              {reply.documents.map(doc => (
                <div key={`${doc.sourceType}-${doc.documentId}`} className="ai-doc-card">
                  <div className="ai-doc-info">
                    <Icon name="file" size={16} />
                    <div>
                      <strong>{doc.title || doc.originalFilename}</strong>
                      <small>
                        {doc.parcelLabel ? `${doc.parcelLabel} · ` : ""}
                        {doc.fileExtension.toUpperCase()} · {(doc.sizeBytes / 1024).toFixed(1)} KB
                      </small>
                    </div>
                  </div>
                  <div className="ai-modal-actions">
                    <button
                      type="button"
                      className="ui-button primary ai-btn-sm"
                      onClick={() => onOpenDocument(doc)}
                    >
                      <Icon name="eye" size={13} />
                      {ar ? "معاينة" : "Preview"}
                    </button>
                    {doc.inspectUrl && (
                      <Link href={doc.inspectUrl} className="ui-button secondary ai-btn-sm">
                        <Icon name="external" size={13} />
                      </Link>
                    )}
                  </div>
                </div>
              ))}
            </div>
          </div>
        )}

        {/* Inline SVG Layout Card */}
        {reply.layout && (
          <div className="ai-card-panel">
            <div className="ai-panel-title">
              <strong>{ar ? `اللوحة الهندسية — ${reply.layout.parcelNumber}` : `Architectural Parcel Layout — ${reply.layout.parcelNumber}`}</strong>
              <button type="button" className="ui-button primary ai-btn-sm" onClick={() => onOpenLayout(reply.layout!)}>
                <Icon name="printer" size={14} />
                {ar ? "فتح الاستوديو وتصدير PDF" : "Open Layout Studio & PDF"}
              </button>
            </div>
            <div className="ai-inline-layout-thumb" onClick={() => onOpenLayout(reply.layout!)}>
              <img
                src={`data:image/svg+xml;charset=utf-8,${encodeURIComponent(reply.layout.svgMarkup)}`}
                alt={reply.layout.parcelNumber}
              />
            </div>
          </div>
        )}

        {/* OR-Tools Optimization Summary Card */}
        {reply.optimization && (
          <div className="ai-card-panel">
            <div className="ai-panel-title">
              <strong>{ar ? "خطة الإدارة المثلى للمحفظة (OR-Tools HiGHS)" : "OR-Tools Optimal Portfolio Plan"}</strong>
              <button type="button" className="ui-button primary ai-btn-sm" onClick={() => onOpenInOrStudio(reply.optimization!)}>
                <Icon name="sliders" size={14} />
                {ar ? "تخصيص السيناريو والمقارنة (What-If)" : "Open What-If Studio & Adopt"}
              </button>
            </div>
            <div className="ai-or-summary-strip">
              <div><small>{ar ? "متابعة" : "Track"}</small><strong>{reply.optimization.summary.trackedCount}</strong></div>
              <div><small>{ar ? "طرح" : "Release"}</small><strong>{reply.optimization.summary.releasedCount}</strong></div>
              <div><small>{ar ? "خدمات" : "Service"}</small><strong>{reply.optimization.summary.serviceCount}</strong></div>
              <div><small>{ar ? "السكان المخدومون" : "Pop. Covered"}</small><strong dir="ltr">{reply.optimization.summary.populationCovered.toLocaleString()}</strong></div>
            </div>
            <div className="ai-or-mini-rows">
              {reply.optimization.assignments.filter(a => a.action !== "hold").slice(0, 6).map(a => {
                const open = !!openWhyIds[a.featureId];
                return (
                  <div key={a.featureId} className="ai-or-mini-row">
                    <div>
                      <strong>{a.parcelNumber}</strong> · <span className={`ai-action-tag action-${a.action}`}>{a.action.toUpperCase()}</span>
                      {open && <p className="ai-why-text">{ar ? a.whySelectedAr : a.whySelectedEn}</p>}
                    </div>
                    <button
                      type="button"
                      className="ai-why-btn"
                      onClick={() => setOpenWhyIds(prev => ({ ...prev, [a.featureId]: !prev[a.featureId] }))}
                    >
                      {ar ? "لماذا؟" : "Why?"}
                    </button>
                  </div>
                );
              })}
            </div>
          </div>
        )}

        {/* Server-Paginated Exportable Data Table */}
        {reply.table && (
          <ServerPaginatedTable
            initialTable={reply.table}
            locale={locale}
            onSelectParcel={code => onFollowupClick({ labelEn: code, labelAr: code, prompt: `Inspect parcel ${code}` })}
          />
        )}

        {/* Highlighted Parcel Links */}
        {reply.sources && reply.sources.length > 0 && (
          <div className="ai-source-chips">
            {reply.sources.slice(0, 6).map(s => (
              <Link key={s.featureId} href={`${rolePath(inspectRole)}?feature=${s.featureId}`} className="ai-source-chip">
                <Icon name="mapPin" size={13} />
                <span>{s.title}</span>
              </Link>
            ))}
          </div>
        )}

        {/* 2-4 Smart Follow-Up Chips */}
        {!turn.streaming && reply.followups && reply.followups.length > 0 && (
          <div className="ai-followup-chips">
            {reply.followups.slice(0, 4).map((f, i) => (
              <button key={i} type="button" className="ai-chip" onClick={() => onFollowupClick(f)}>
                <Icon name="sparkles" size={13} />
                <span>{ar ? f.labelAr : f.labelEn}</span>
              </button>
            ))}
          </div>
        )}

        {/* Message Actions Footer */}
        {!turn.streaming && (
          <div className="ai-msg-actions">
            <button type="button" className="ai-text-btn" onClick={() => void copyNarrative()}>
              <Icon name="copy" size={13} />
              <span>{ar ? "نسخ" : "Copy"}</span>
            </button>
            <button type="button" className="ai-text-btn" onClick={() => onRegenerate(turn)}>
              <Icon name="refresh" size={13} />
              <span>{ar ? "إعادة توليد" : "Regenerate"}</span>
            </button>
            {reply.highlightFeatureIds && reply.highlightFeatureIds.length > 0 && (
              <button
                type="button"
                className="ai-text-btn"
                onClick={() =>
                  onHighlightParcels(
                    reply.highlightFeatureIds!,
                    ar ? reply.highlightReasonAr : reply.highlightReasonEn,
                  )
                }
              >
                <Icon name="mapPin" size={13} />
                <span>{ar ? `عرض ${reply.highlightFeatureIds.length} على الخريطة` : `Show ${reply.highlightFeatureIds.length} on Map`}</span>
              </button>
            )}
            <button type="button" className="ai-text-btn" onClick={() => onExportBriefPdf(turn)}>
              <Icon name="printer" size={13} />
              <span>{ar ? "تصدير ملخص PDF" : "Export Summary PDF"}</span>
            </button>
          </div>
        )}
      </div>
    </article>
  );
}
