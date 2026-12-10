"use client";

import Link from "next/link";
import { Fragment, useEffect, useRef, useState, type FormEvent } from "react";
import { toast } from "sonner";
import { Icon } from "../icons";
import { sessionPost } from "../lib/session-client";
import { primaryParcelRole, rolePath, textDirection, type Profile, type WorkspaceRole } from "../lib/workspace";
import { usePreferences } from "../preferences";
import "./assistant.css";

type AssistantKpi = {
  key: string;
  labelEn: string;
  labelAr: string;
  value: string;
  subtextEn: string;
  subtextAr: string;
  accent: string;
};

type AssistantBreakdown = {
  labelEn: string;
  labelAr: string;
  percent: number;
  count: number;
  detailEn: string;
  detailAr: string;
};

type AssistantSource = {
  featureId: string;
  featureVersion: number;
  title: string;
  district: string | null;
  areaSqM: number;
  category: string;
  path: string;
};

type MatchCandidate = {
  featureId: string;
  label: string;
  district: string | null;
  project: string | null;
};

type AssistantReplyPayload = {
  status: "Answered" | "ChooseParcel" | "NoEvidence";
  mode?: "portfolio" | "parcel";
  provider?: string;
  answerEn?: string;
  answerAr?: string;
  kpis?: AssistantKpi[];
  breakdown?: AssistantBreakdown[];
  facts?: Record<string, string>;
  sources?: AssistantSource[];
  matches?: MatchCandidate[];
};

type ConversationTurn = {
  id: string;
  question: string;
  parcelHint?: string;
  reply: AssistantReplyPayload;
};

type ChatSession = {
  id: string;
  title: string;
  createdAt: string;
  turns: ConversationTurn[];
};

const quickPrompts = {
  en: [
    { label: "Portfolio Land Summary", question: "Summarize all transacted, untransacted, and service utility parcels across districts with area totals and completion metrics." },
    { label: "Service Utilities & Kiosks", question: "Analyze service utility parcels including electrical kiosks and infrastructure allocations." },
    { label: "Untransacted Land Reserve", question: "Show available untransacted reserve land inventory by district and cite key parcels." },
    { label: "Parcel NAC-A-01 Inspection", question: "Summarize parcel NAC-A-01 ownership, land use, documents, and area.", parcel: "NAC-A-01" },
  ],
  ar: [
    { label: "ملخص محفظة الأراضي", question: "اعرض ملخص الأراضي التي تم التصرف بها والأراضي المتاحة وأراضي الخدمات والمرافق حسب الأحياء مع المساحات ونسب الإنجاز." },
    { label: "أراضي الخدمات والمرافق", question: "حلل أراضي الخدمات والمرافق بما فيها أكشاك الكهرباء وتوزيعها على القطع." },
    { label: "مخزون الأراضي غير المتصرف بها", question: "اعرض الأراضي غير المتصرف بها والمتاحة للتخصيص مع أبرز القطع في النطاق." },
    { label: "فحص القطعة NAC-A-01", question: "لخّص بيانات القطعة NAC-A-01 والاستخدام والمستندات والمساحة.", parcel: "NAC-A-01" },
  ],
};

function renderFormattedText(text: string) {
  const parts = text.split(/(\*\*[^*]+\*\*)/g);
  return parts.map((part, idx) => {
    if (part.startsWith("**") && part.endsWith("**")) {
      return <strong key={idx}>{part.slice(2, -2)}</strong>;
    }
    return <Fragment key={idx}>{part}</Fragment>;
  });
}

export default function AssistantWorkbench({ profile, roles }: { profile: Profile; roles: WorkspaceRole[] }) {
  const { locale, copy } = usePreferences();
  const storageKey = `acud_assistant_sessions_${profile.id}`;
  const [sessions, setSessions] = useState<ChatSession[]>([]);
  const [activeId, setActiveId] = useState<string>("");
  const [question, setQuestion] = useState("");
  const [parcel, setParcel] = useState("");
  const [busy, setBusy] = useState(false);
  const [exportingPdf, setExportingPdf] = useState(false);
  const [reportTurnId, setReportTurnId] = useState<string | null>(null);
  const threadEndRef = useRef<HTMLDivElement>(null);

  const inspectRole = primaryParcelRole(roles);

  useEffect(() => {
    try {
      const saved = window.localStorage.getItem(storageKey);
      if (saved) {
        const parsed = JSON.parse(saved) as ChatSession[];
        if (Array.isArray(parsed) && parsed.length > 0) {
          setSessions(parsed);
          setActiveId(parsed[0].id);
          return;
        }
      }
    } catch { /* ignore storage errors */ }
    const fresh: ChatSession = {
      id: crypto.randomUUID(),
      title: locale === "ar" ? "جلسة جديدة" : "New analysis session",
      createdAt: new Date().toISOString(),
      turns: [],
    };
    setSessions([fresh]);
    setActiveId(fresh.id);
  }, [storageKey, locale]);

  function persistSessions(next: ChatSession[]) {
    setSessions(next);
    try {
      window.localStorage.setItem(storageKey, JSON.stringify(next.slice(0, 20)));
    } catch { /* ignore */ }
  }

  function createSession() {
    const fresh: ChatSession = {
      id: crypto.randomUUID(),
      title: locale === "ar" ? "جلسة تحليل جديدة" : "New executive session",
      createdAt: new Date().toISOString(),
      turns: [],
    };
    persistSessions([fresh, ...sessions]);
    setActiveId(fresh.id);
  }

  const activeSession = sessions.find(s => s.id === activeId) ?? sessions[0];
  const answeredTurns = (activeSession?.turns ?? []).filter(t => t.reply.status === "Answered");
  const reportTurn = answeredTurns.find(t => t.id === reportTurnId) ?? answeredTurns[answeredTurns.length - 1] ?? null;

  async function exportReportPdf(targetTurn?: ConversationTurn | null) {
    const turn = targetTurn ?? reportTurn;
    if (!turn || turn.reply.status !== "Answered") {
      toast.info(locale === "ar" ? "أرسل سؤالاً أولاً لتصدير تقرير التحليل." : "Run a query first to export a structured PDF report.");
      return;
    }
    setReportTurnId(turn.id);
    const answerText = locale === "ar"
      ? (turn.reply.answerAr ?? turn.reply.answerEn ?? "")
      : (turn.reply.answerEn ?? turn.reply.answerAr ?? "");

    setExportingPdf(true);
    try {
      const response = await sessionPost("assistant/export-pdf", {
        title: turn.parcelHint ? `${turn.parcelHint} — ${turn.question}` : turn.question,
        answer: answerText,
        lang: locale,
        provider: turn.reply.provider,
        kpis: turn.reply.kpis,
        breakdown: turn.reply.breakdown,
        facts: turn.reply.facts,
        sources: turn.reply.sources,
      });
      if (response.ok) {
        const buffer = await response.arrayBuffer();
        if (buffer.byteLength > 0) {
          const url = URL.createObjectURL(new Blob([buffer], { type: "application/pdf" }));
          const a = document.createElement("a");
          a.href = url;
          a.download = `acud-report-${turn.parcelHint || "summary"}.pdf`;
          document.body.appendChild(a);
          a.click();
          a.remove();
          setTimeout(() => URL.revokeObjectURL(url), 2000);
          toast.success(locale === "ar" ? "تم تصدير تقرير PDF المنظم." : "Structured PDF report downloaded.");
          return;
        }
      }
      window.print();
    } catch {
      window.print();
    } finally {
      setExportingPdf(false);
    }
  }

  async function askQuestion(text: string, parcelToken?: string, featureId?: string) {
    const trimmed = text.trim();
    if (!trimmed || busy) return;
    setBusy(true);
    try {
      const response = await sessionPost("assistant/ask", {
        question: trimmed,
        parcel: parcelToken?.trim() || undefined,
        featureId: featureId || undefined,
        lang: locale,
      });
      if (!response.ok) {
        toast.error(locale === "ar" ? "تعذر الوصول إلى المساعد الذكي." : "Could not reach AI Assistant.");
        return;
      }
      const payload = (await response.json()) as AssistantReplyPayload;
      const newTurn: ConversationTurn = {
        id: crypto.randomUUID(),
        question: trimmed,
        parcelHint: parcelToken?.trim() || undefined,
        reply: payload,
      };
      const updated = sessions.map(s => {
        if (s.id !== (activeSession?.id ?? activeId)) return s;
        const title = s.turns.length === 0 ? trimmed.slice(0, 40) : s.title;
        return { ...s, title, turns: [...s.turns, newTurn] };
      });
      persistSessions(updated);
      setQuestion("");
      window.setTimeout(() => threadEndRef.current?.scrollIntoView({ behavior: "smooth" }), 50);
    } catch {
      toast.error(locale === "ar" ? "حدث خطأ أثناء معالجة السؤال." : "Failed to query GIS Assistant.");
    } finally {
      setBusy(false);
    }
  }

  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    void askQuestion(question, parcel);
  }

  const prompts = quickPrompts[locale];

  return (
    <div className="ai-layout">
      <aside className="ai-sidebar">
        <button type="button" className="ui-button primary" style={{ width: "100%" }} onClick={createSession}>
          <Icon name="plus" size={17} />
          {locale === "ar" ? "جلسة جديدة" : "New Session"}
        </button>

        <div className="ai-sidebar-section">
          <h2>{locale === "ar" ? "أوامر سريعة" : "Quick Prompts"}</h2>
          <ul className="ai-prompt-list">
            {prompts.map(item => (
              <li key={item.label}>
                <button
                  type="button"
                  className="ai-prompt-btn"
                  disabled={busy}
                  onClick={() => {
                    if (item.parcel) setParcel(item.parcel);
                    void askQuestion(item.question, item.parcel);
                  }}
                >
                  <Icon name="sparkles" size={15} />
                  <span>{item.label}</span>
                </button>
              </li>
            ))}
          </ul>
        </div>

        <div className="ai-sidebar-section" style={{ overflow: "auto" }}>
          <h2>{locale === "ar" ? "الجلسات السابقة" : "Recent Sessions"}</h2>
          <ul className="ai-session-list">
            {sessions.map(s => (
              <li key={s.id}>
                <button
                  type="button"
                  className="ai-session-btn"
                  aria-current={s.id === activeSession?.id ? "true" : undefined}
                  onClick={() => setActiveId(s.id)}
                >
                  <Icon name="assistant" size={15} />
                  <span style={{ overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" }}>{s.title}</span>
                </button>
              </li>
            ))}
          </ul>
        </div>

        <div className="ai-status-foot">
          <span style={{ display: "inline-flex", alignItems: "center", gap: "6px", color: "var(--success)", fontWeight: 650 }}>
            ● {locale === "ar" ? "متصل بقاعدة بيانات ACUD" : "API Status: Active"}
          </span>
          <span>{locale === "ar" ? "مقيد بصلاحيات النطاق المصرح به" : "Scoped to authorized parcels"}</span>
        </div>
      </aside>

      <section className="ai-main">
        <header className="ai-topbar">
          <div className="ai-topbar-title">
            <span className="ai-bot-badge"><Icon name="assistant" size={19} /></span>
            <div>
              <h1 style={{ fontSize: "1.05rem" }}>{copy.assistantTitle}</h1>
            </div>
            <span className="ai-db-pill">{locale === "ar" ? "متصل ببيانات GIS" : "Connected to GIS DB"}</span>
          </div>
          <div className="ui-actions">
            <button
              type="button"
              className="ui-button secondary"
              disabled={!reportTurn || exportingPdf}
              onClick={() => void exportReportPdf(reportTurn)}
            >
              <Icon name="printer" size={16} />
              {exportingPdf
                ? (locale === "ar" ? "جارٍ إعداد التقرير…" : "Preparing PDF…")
                : (locale === "ar" ? "تصدير التقرير PDF" : "Export Report PDF")}
            </button>
          </div>
        </header>

        <div className="ai-thread">
          {!activeSession || activeSession.turns.length === 0 ? (
            <div className="ai-empty-hero">
              <span className="ai-bot-badge" style={{ inlineSize: "52px", blockSize: "52px" }}>
                <Icon name="sparkles" size={24} />
              </span>
              <h2>{copy.assistantTitle}</h2>
              <p>
                {locale === "ar"
                  ? "اسأل عن إحصائيات الأراضي، المساحات المتصرف بها أو المتاحة، المرافق والخدمات، أو تفاصيل أي قطعة في نطاقك."
                  : "Ask about transacted vs. untransacted land metrics, utility parcels, or any specific parcel code in your scope."}
              </p>
            </div>
          ) : (
            activeSession.turns.map(turn => {
              const r = turn.reply;
              const answerText = locale === "ar"
                ? (r.answerAr ?? r.answerEn ?? "")
                : (r.answerEn ?? r.answerAr ?? "");

              return (
                <Fragment key={turn.id}>
                  <div className="ai-msg-user">
                    {turn.parcelHint && <span className="ai-msg-user-parcel" dir="ltr">#{turn.parcelHint}</span>}
                    <span dir={textDirection(turn.question)}>{turn.question}</span>
                  </div>

                  <div className="ai-msg-assistant">
                    <div className="ai-msg-meta">
                      <Icon name="sparkles" size={15} />
                      <span>ACUD AI Assistant</span>
                      {r.provider && <span className="record-state">{r.provider}</span>}
                    </div>

                    {r.status === "NoEvidence" && (
                      <p className="ai-answer-text">
                        {locale === "ar"
                          ? "لا توجد بيانات كافية في نطاق صلاحياتك للإجابة على هذا الطلب."
                          : "No evidence available inside your authorized scopes for this parcel."}
                      </p>
                    )}

                    {r.status === "ChooseParcel" && r.matches && (
                      <>
                        <p className="ai-answer-text">
                          {locale === "ar" ? "تطابقت عدة قطع، اختر قطعة واحدة:" : "Multiple matching parcels found. Select one:"}
                        </p>
                        <div className="ai-citations">
                          {r.matches.map(m => (
                            <button
                              key={m.featureId}
                              type="button"
                              className="ai-citation-chip"
                              onClick={() => void askQuestion(turn.question, m.label, m.featureId)}
                            >
                              <Icon name="mapPin" size={14} />
                              <bdi dir="ltr">{m.label}</bdi>
                              {m.district && <span>· {m.district}</span>}
                            </button>
                          ))}
                        </div>
                      </>
                    )}

                    {r.status === "Answered" && (
                      <>
                        <p className="ai-answer-text">{renderFormattedText(answerText)}</p>

                        {r.kpis && r.kpis.length > 0 && (
                          <div className="ai-kpi-grid">
                            {r.kpis.map(kpi => (
                              <div key={kpi.key} className={`ai-kpi-card ${kpi.accent}`}>
                                <span>{locale === "ar" ? kpi.labelAr : kpi.labelEn}</span>
                                <strong dir="ltr">{kpi.value}</strong>
                                <span>{locale === "ar" ? kpi.subtextAr : kpi.subtextEn}</span>
                              </div>
                            ))}
                          </div>
                        )}

                        {r.breakdown && r.breakdown.length > 0 && (
                          <div className="ai-breakdown">
                            {r.breakdown.map((b, idx) => (
                              <div key={idx} className="ai-progress-row">
                                <div className="ai-progress-head">
                                  <strong>{locale === "ar" ? b.labelAr : b.labelEn}</strong>
                                  <span dir="ltr">
                                    {b.percent}% ({locale === "ar" ? b.detailAr : b.detailEn})
                                  </span>
                                </div>
                                <div className="ai-progress-track">
                                  <div className="ai-progress-fill" style={{ width: `${Math.min(100, Math.max(4, b.percent))}%` }} />
                                </div>
                              </div>
                            ))}
                          </div>
                        )}

                        {r.facts && Object.keys(r.facts).length > 0 && (
                          <div className="ai-facts-box">
                            <div style={{ fontSize: "0.78rem", fontWeight: 700, marginBlockEnd: "6px" }}>
                              {locale === "ar" ? "بيانات القطعة الموثقة" : "Verified Parcel Attributes"}
                            </div>
                            <dl className="ai-facts-grid">
                              {Object.entries(r.facts).map(([k, v]) => (
                                <div key={k}>
                                  <dt dir="ltr">{k}</dt>
                                  <dd dir="auto">{v}</dd>
                                </div>
                              ))}
                            </dl>
                          </div>
                        )}

                        {r.sources && r.sources.length > 0 && (
                          <div>
                            <div style={{ fontSize: "0.76rem", color: "var(--muted)", marginBlockEnd: "6px" }}>
                              {locale === "ar" ? "القطع المرجعية (اضغط للفتح على الخريطة):" : "Referenced Parcels (Click to inspect on map):"}
                            </div>
                            <div className="ai-citations">
                              {r.sources.map(src => (
                                <Link
                                  key={src.featureId}
                                  href={rolePath(inspectRole) + "?feature=" + src.featureId}
                                  className="ai-citation-chip"
                                >
                                  <Icon name="mapPin" size={14} />
                                  <bdi dir="ltr">{src.title}</bdi>
                                  <span>· {Math.round(src.areaSqM).toLocaleString(locale)} m²</span>
                                </Link>
                              ))}
                            </div>
                          </div>
                        )}

                        <div style={{ display: "flex", justifyContent: "flex-end", marginBlockStart: "4px" }}>
                          <button
                            type="button"
                            className="ui-button secondary"
                            disabled={exportingPdf}
                            onClick={() => void exportReportPdf(turn)}
                          >
                            <Icon name="download" size={14} />
                            {locale === "ar" ? "تصدير هذا التقرير PDF" : "Export This Report PDF"}
                          </button>
                        </div>
                      </>
                    )}
                  </div>
                </Fragment>
              );
            })
          )}
          <div ref={threadEndRef} />
        </div>

        <form className="ai-composer" onSubmit={submit} aria-busy={busy}>
          <input
            type="text"
            aria-label={locale === "ar" ? "رقم القطعة (اختياري)" : "Parcel code (optional)"}
            placeholder={locale === "ar" ? "رقم القطعة (اختياري)..." : "Parcel code (optional)..."}
            value={parcel}
            dir="ltr"
            onChange={e => setParcel(e.target.value)}
          />
          <input
            type="text"
            required
            aria-label={locale === "ar" ? "اكتب سؤالك هنا" : "Ask a question about land parcels"}
            placeholder={locale === "ar" ? "اسأل المساعد الذكي عن الأراضي أو قطعة محددة…" : "Ask ACUD AI about land parcels, utilities, or areas…"}
            value={question}
            dir={textDirection(question)}
            onChange={e => setQuestion(e.target.value)}
          />
          <button type="submit" className="ui-button primary" disabled={busy}>
            <Icon name="send" size={16} />
            {busy ? (locale === "ar" ? "جاري التحليل…" : "Analyzing…") : (locale === "ar" ? "إرسال" : "Ask AI")}
          </button>
        </form>
      </section>

      {reportTurn && reportTurn.reply.status === "Answered" && (
        <section id="assistant-report-sheet" aria-label={locale === "ar" ? "تقرير المساعد الذكي للطباعة" : "Printable Executive Report"}>
          <header className="report-sheet-head">
            <div style={{ display: "flex", alignItems: "center", gap: "12px" }}>
              <img src="/acud-logo-light.png" alt="ACUD" width={140} height={60} style={{ height: "44px", width: "auto" }} />
              <div>
                <p className="report-sheet-kicker">
                  {locale === "ar" ? "التقرير التنفيذي لبيانات الأراضي — ACUD" : "ACUD Executive GIS Report"}
                </p>
                <h2>{reportTurn.parcelHint ? `${reportTurn.parcelHint} — ${reportTurn.question}` : reportTurn.question}</h2>
              </div>
            </div>
            <div className="report-sheet-date" dir="ltr">
              {new Date().toISOString().slice(0, 16).replace("T", " ")} UTC
              {reportTurn.reply.provider ? ` · ${reportTurn.reply.provider}` : ""}
            </div>
          </header>

          <p className="report-sheet-summary">
            {renderFormattedText(
              locale === "ar"
                ? (reportTurn.reply.answerAr ?? reportTurn.reply.answerEn ?? "")
                : (reportTurn.reply.answerEn ?? reportTurn.reply.answerAr ?? ""),
            )}
          </p>

          {reportTurn.reply.kpis && reportTurn.reply.kpis.length > 0 && (
            <div className="report-sheet-kpis">
              {reportTurn.reply.kpis.map(kpi => (
                <div key={kpi.key} className="report-sheet-kpi">
                  <span>{locale === "ar" ? kpi.labelAr : kpi.labelEn}</span>
                  <strong dir="ltr">{kpi.value}</strong>
                  <span>{locale === "ar" ? kpi.subtextAr : kpi.subtextEn}</span>
                </div>
              ))}
            </div>
          )}

          {reportTurn.reply.facts && Object.keys(reportTurn.reply.facts).length > 0 && (
            <div className="report-sheet-block">
              <h3>{locale === "ar" ? "بيانات وخصائص القطعة" : "Parcel Attributes & Facts"}</h3>
              <table>
                <tbody>
                  {Object.entries(reportTurn.reply.facts).map(([k, v]) => (
                    <tr key={k}>
                      <th dir="ltr">{k}</th>
                      <td dir="auto">{v}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {reportTurn.reply.breakdown && reportTurn.reply.breakdown.length > 0 && (
            <div className="report-sheet-block">
              <h3>{locale === "ar" ? "التوزيع التفصيلي" : "Breakdown Summary"}</h3>
              <table>
                <tbody>
                  {reportTurn.reply.breakdown.map((b, idx) => (
                    <tr key={idx}>
                      <th>{locale === "ar" ? b.labelAr : b.labelEn}</th>
                      <td dir="ltr">{b.percent}% ({locale === "ar" ? b.detailAr : b.detailEn})</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {reportTurn.reply.sources && reportTurn.reply.sources.length > 0 && (
            <div className="report-sheet-block">
              <h3>{locale === "ar" ? "القطع المرجعية" : "Referenced Parcels"}</h3>
              <table>
                <thead>
                  <tr>
                    <th>{locale === "ar" ? "كود القطعة" : "Parcel"}</th>
                    <th>{locale === "ar" ? "الحي" : "District"}</th>
                    <th>{locale === "ar" ? "المساحة (م²)" : "Area (m²)"}</th>
                    <th>{locale === "ar" ? "الإصدار" : "Version"}</th>
                  </tr>
                </thead>
                <tbody>
                  {reportTurn.reply.sources.map(src => (
                    <tr key={src.featureId}>
                      <td dir="ltr">{src.title}</td>
                      <td>{src.district ?? "—"}</td>
                      <td dir="ltr">{Math.round(src.areaSqM).toLocaleString(locale)} m²</td>
                      <td dir="ltr">v{src.featureVersion}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      )}
    </div>
  );
}
