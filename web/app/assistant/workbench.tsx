"use client";

import dynamic from "next/dynamic";
import Link from "next/link";
import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from "react";
import { toast } from "sonner";
import { Icon } from "../icons";
import type { ParcelMapFeature, Profile, WorkspaceRole } from "../lib/workspace";
import { primaryParcelRole, rolePath, textDirection } from "../lib/workspace";
import { usePreferences } from "../preferences";
import type { MapHealthBand } from "../workspace-map";
import AssistantTurnCard from "./components/AssistantTurnCard";
import DocumentPreviewModal from "./components/DocumentPreviewModal";
import LayoutPreviewModal from "./components/LayoutPreviewModal";
import OrCommandPanel from "./components/OrCommandPanel";
import SessionSidebar from "./components/SessionSidebar";
import { apiJson, fetchCsrfToken } from "./components/api";
import type {
  AssistantDocumentItem,
  AssistantLayoutResult,
  AssistantOrPayload,
  AssistantReplyPayload,
  AssistantSuggestedAction,
  ConversationTurn,
  SessionDetailDto,
  SessionSummaryDto,
} from "./types";
import "./assistant.css";

const WorkspaceMap = dynamic(() => import("../workspace-map"), { ssr: false });

const QUICK_PROMPTS = {
  ar: [
    { label: "ملخص المحفظة القيادي", question: "اعرض ملخص محفظة الأراضي في العاصمة الإدارية مع المساحات ونسب الإنجاز." },
    { label: "أراضي الحي السابع R7", question: "هات كل قطع الحي السابع R7 مع تصدير جدول البيانات." },
    { label: "مقارنة المطورين", question: "قارن بين شركة طلعت مصطفى وبالم هيلز في المحفظة." },
    { label: "فحص جودة البيانات", question: "اعمل فحص جودة البيانات للقطع التي ينقصها ترخيص أو ملفات." },
    { label: "تحسين المحفظة (OR)", question: "اقترح خطة تحسين المحفظة وطرح الأراضي بالمتابعة والخدمات." },
    { label: "لوحة قطعة NAC-A-01", question: "اعرض اللوحة الهندسية للقطعة NAC-A-01 جاهزة للطباعة.", parcel: "NAC-A-01" },
  ],
  en: [
    { label: "Portfolio Summary", question: "Summarize all transacted, untransacted, and utility parcels with area in feddans." },
    { label: "District R7 Parcels", question: "List all parcels in District R7 with exportable table metrics." },
    { label: "Compare Developers", question: "Compare TMG and Palm Hills across parcel count, area, and licensing." },
    { label: "Data Quality Audit", question: "Run a data quality audit highlighting missing licenses, attachments, or overdue follow-ups." },
    { label: "OR-Tools Plan", question: "Optimize the land portfolio balancing tracking risk, revenue release, and service coverage." },
    { label: "Parcel Sheet NAC-A-01", question: "Generate the architectural parcel layout sheet for NAC-A-01.", parcel: "NAC-A-01" },
  ],
};

function mapDetailToTurns(detail: SessionDetailDto): ConversationTurn[] {
  const turns: ConversationTurn[] = [];
  const msgs = detail.messages ?? [];
  for (let i = 0; i < msgs.length; i++) {
    const m = msgs[i];
    if (m.role !== "user") continue;
    const next = msgs[i + 1]?.role === "assistant" ? msgs[i + 1] : null;
    if (next) i++;
    const structured = (next?.structuredPayload ?? null) as AssistantReplyPayload | null;
    const reply: AssistantReplyPayload = structured
      ? { ...structured }
      : {
          status: "Answered",
          toolName: next?.toolName ?? undefined,
          answerAr: next?.contentText,
          answerEn: next?.contentText,
        };
    turns.push({
      id: next?.messageId || m.messageId,
      question: m.contentText,
      reply,
    });
  }
  return turns;
}

export default function AssistantWorkbench({ profile, roles }: { profile: Profile; roles: WorkspaceRole[] }) {
  const { locale } = usePreferences();
  const ar = locale === "ar";
  const inspectRole = primaryParcelRole(roles);
  const canEditTemplates =
    profile.grants.some(g => g.action === "ManageUsers" || g.action === "ManageLayout" || g.action === "PublishLayout") ||
    roles.some(r => r === "board" || r === "planning" || r === "editor" || r === "review" || r === "admin");

  // Navigation & Panels
  const [workspaceTab, setWorkspaceTab] = useState<"chat" | "or">(() => {
    if (typeof window === "undefined") return "chat";
    return new URLSearchParams(window.location.search).get("tab") === "or" ? "or" : "chat";
  });
  const [sidebarOpen, setSidebarOpen] = useState(true);
  const [mapOpen, setMapOpen] = useState(true);

  // Persistent DB Sessions
  const [sessions, setSessions] = useState<SessionSummaryDto[]>([]);
  const [sessionSearch, setSessionSearch] = useState("");
  const [sessionsLoading, setSessionsLoading] = useState(false);
  const [activeSessionId, setActiveSessionId] = useState<string | null>(null);
  const [turns, setTurns] = useState<ConversationTurn[]>([]);
  const [switchingSession, setSwitchingSession] = useState(false);
  const sessionRevision = useRef(0);

  // Composer & SSE Stream
  const [question, setQuestion] = useState("");
  const [parcel, setParcel] = useState("");
  const [streaming, setStreaming] = useState(false);
  const abortRef = useRef<AbortController | null>(null);
  const threadRef = useRef<HTMLDivElement>(null);

  // Map Features & Highlighting
  const [mapFeatures, setMapFeatures] = useState<ParcelMapFeature[]>([]);
  const [highlightFeatureIds, setHighlightFeatureIds] = useState<string[]>([]);
  const [highlightReason, setHighlightReason] = useState<string | null>(null);
  const [healthOverlay, setHealthOverlay] = useState<MapHealthBand[]>([]);
  const [showHealthOverlay, setShowHealthOverlay] = useState(false);

  // Modals & OR Hand-off
  const [previewDoc, setPreviewDoc] = useState<AssistantDocumentItem | null>(null);
  const [previewLayout, setPreviewLayout] = useState<AssistantLayoutResult | null>(null);
  const [handoffPlan, setHandoffPlan] = useState<AssistantOrPayload | null>(null);

  const loadSessions = useCallback(async (q?: string) => {
    setSessionsLoading(true);
    try {
      const qs = new URLSearchParams({ page: "1", pageSize: "40" });
      if (q?.trim()) qs.set("q", q.trim());
      const list = await apiJson<SessionSummaryDto[]>(`assistant/sessions?${qs.toString()}`);
      setSessions(list);
      return list;
    } catch {
      return [];
    } finally {
      setSessionsLoading(false);
    }
  }, []);

  const openSession = useCallback(async (sessionId: string) => {
    const revision = ++sessionRevision.current;
    abortRef.current?.abort();
    abortRef.current = null;
    setStreaming(false);
    setSwitchingSession(true);
    setActiveSessionId(sessionId);
    setTurns([]);
    setParcel("");
    setHighlightFeatureIds([]);
    setHighlightReason(null);
    try {
      const detail = await apiJson<SessionDetailDto>(`assistant/sessions/${sessionId}`);
      if (revision !== sessionRevision.current) return;
      setTurns(mapDetailToTurns(detail));
      const ctxIds = detail.session.activeContext?.activeFeatureIds ?? [];
      if (ctxIds.length > 0) {
        setHighlightFeatureIds(ctxIds);
        setHighlightReason(detail.session.activeContext?.activeParcelLabel || detail.session.title);
      }
      if (detail.session.activeContext?.activeParcelLabel) {
        setParcel(detail.session.activeContext.activeParcelLabel);
      }
    } catch {
      if (revision === sessionRevision.current) {
        setActiveSessionId(null);
        toast.error(ar ? "تعذر تحميل سجل الجلسة." : "Failed to load session history.");
      }
    } finally {
      if (revision === sessionRevision.current) setSwitchingSession(false);
    }
  }, [ar]);

  useEffect(() => {
    let mounted = true;
    void (async () => {
      const list = await loadSessions();
      if (mounted && sessionRevision.current === 0 && list.length > 0) {
        await openSession(list[0].sessionId);
      }
    })();
    return () => { mounted = false; };
  }, [loadSessions, openSession]);

  useEffect(() => {
    const timer = window.setTimeout(() => {
      void loadSessions(sessionSearch);
    }, 220);
    return () => window.clearTimeout(timer);
  }, [sessionSearch, loadSessions]);

  // Load NAC map parcels once for OpenLayers spatial sync
  useEffect(() => {
    void (async () => {
      try {
        const summary = await apiJson<{ parcels: { featureId: string; label: string; district?: string; category: string; geometry: unknown }[] }>("dashboard/summary");
        const mapped: ParcelMapFeature[] = (summary.parcels ?? [])
          .filter(p => Boolean(p.geometry))
          .map(p => ({
            featureId: p.featureId,
            label: p.label,
            geometry: p.geometry as ParcelMapFeature["geometry"],
          }));
        setMapFeatures(mapped);
      } catch {
        // Non-blocking if map catalog fails
      }
    })();
  }, []);

  useEffect(() => {
    const thread = threadRef.current;
    if (thread) thread.scrollTo({ top: thread.scrollHeight, behavior: "smooth" });
  }, [turns.length]);

  async function createNewSession() {
    const revision = ++sessionRevision.current;
    if (streaming) stopStreaming();
    setSwitchingSession(true);
    setActiveSessionId(null);
    setTurns([]);
    setParcel("");
    setHighlightFeatureIds([]);
    setHighlightReason(null);
    try {
      const created = await apiJson<SessionSummaryDto>("assistant/sessions", {
        method: "POST",
        body: { lang: locale },
      });
      if (revision !== sessionRevision.current) return;
      setActiveSessionId(created.sessionId);
      setSwitchingSession(false);
      await loadSessions(sessionSearch);
    } catch {
      if (revision === sessionRevision.current) {
        setSwitchingSession(false);
        toast.error(ar ? "تعذر إنشاء جلسة جديدة." : "Could not create a new session.");
      }
    }
  }

  function stopStreaming() {
    abortRef.current?.abort();
    abortRef.current = null;
    setStreaming(false);
    setTurns(prev =>
      prev.map((t, idx) =>
        idx === prev.length - 1 && t.streaming
          ? {
              ...t,
              streaming: false,
              statusStep: undefined,
              reply: { ...t.reply, status: t.reply.answerAr || t.reply.answerEn ? "Answered" : "Stopped" },
            }
          : t,
      ),
    );
  }

  async function askQuestion(text: string, parcelHint?: string, featureId?: string, actionOverride?: string) {
    const trimmed = text.trim();
    if (!trimmed || streaming || switchingSession) return;
    sessionRevision.current++;

    setWorkspaceTab("chat");
    setQuestion("");
    const activeParcel = parcelHint?.trim() || parcel.trim() || undefined;
    const turnId = crypto.randomUUID();
    const initialTurn: ConversationTurn = {
      id: turnId,
      question: trimmed,
      parcelHint: activeParcel,
      streaming: true,
      statusStep: ar ? "جارٍ فهم السؤال وتنفيذ الأدوات..." : "Routing & running deterministic tools...",
      reply: {
        status: "Answered",
        answerAr: "",
        answerEn: "",
      },
    };
    setTurns(prev => [...prev, initialTurn]);
    setStreaming(true);

    const controller = new AbortController();
    abortRef.current = controller;

    try {
      const csrf = await fetchCsrfToken(controller.signal);
      const response = await fetch("/api/v1/assistant/ask/stream", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf },
        body: JSON.stringify({
          question: trimmed,
          parcel: activeParcel,
          featureId: featureId || undefined,
          lang: locale,
          sessionId: activeSessionId || undefined,
          actionOverride: actionOverride || undefined,
        }),
        signal: controller.signal,
      });

      if (!response.ok || !response.body) {
        throw new Error(`HTTP ${response.status}`);
      }

      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = "";

      while (true) {
        const { done, value } = await reader.read();
        if (done || controller.signal.aborted) break;
        buffer += decoder.decode(value, { stream: true }).replace(/\r\n/g, "\n");

        let boundary: number;
        while ((boundary = buffer.indexOf("\n\n")) !== -1) {
          const rawEvent = buffer.slice(0, boundary);
          buffer = buffer.slice(boundary + 2);
          if (!rawEvent.trim()) continue;

          let eventName = "message";
          const dataLines: string[] = [];
          for (const line of rawEvent.split("\n")) {
            if (line.startsWith("event:")) eventName = line.slice(6).trim();
            else if (line.startsWith("data:")) dataLines.push(line.slice(5).trim());
          }
          if (dataLines.length === 0) continue;

          let parsed: Record<string, unknown>;
          try {
            parsed = JSON.parse(dataLines.join("\n")) as Record<string, unknown>;
          } catch {
            continue;
          }

          if (eventName === "status") {
            const msg = String(parsed.message ?? "");
            setTurns(prev => prev.map(t => (t.id === turnId ? { ...t, statusStep: msg } : t)));
          } else if (eventName === "data") {
            const payload = parsed as unknown as AssistantReplyPayload;
            if (payload.sessionId) setActiveSessionId(payload.sessionId);
            if (payload.highlightFeatureIds && payload.highlightFeatureIds.length > 0) {
              setHighlightFeatureIds(payload.highlightFeatureIds);
              setHighlightReason(ar ? (payload.highlightReasonAr || null) : (payload.highlightReasonEn || null));
            }
            setTurns(prev =>
              prev.map(t =>
                t.id === turnId
                  ? { ...t, reply: { ...t.reply, ...payload } }
                  : t,
              ),
            );
          } else if (eventName === "delta") {
            const delta = String(parsed.text ?? "");
            if (delta) {
              setTurns(prev =>
                prev.map(t => {
                  if (t.id !== turnId) return t;
                  return {
                    ...t,
                    reply: {
                      ...t.reply,
                      answerAr: ar ? (t.reply.answerAr ?? "") + delta : t.reply.answerAr,
                      answerEn: !ar ? (t.reply.answerEn ?? "") + delta : t.reply.answerEn,
                    },
                  };
                }),
              );
            }
          } else if (eventName === "reset_narrative") {
            const replacement = String(parsed.text ?? "");
            setTurns(prev =>
              prev.map(t =>
                t.id === turnId
                  ? {
                      ...t,
                      reply: {
                        ...t.reply,
                        answerAr: ar ? replacement : t.reply.answerAr,
                        answerEn: !ar ? replacement : t.reply.answerEn,
                      },
                    }
                  : t,
              ),
            );
          } else if (eventName === "done") {
            if (typeof parsed.sessionId === "string") setActiveSessionId(parsed.sessionId);
            setTurns(prev =>
              prev.map(t =>
                t.id === turnId
                  ? {
                      ...t,
                      streaming: false,
                      statusStep: undefined,
                      reply: {
                        ...t.reply,
                        provider: typeof parsed.provider === "string" ? parsed.provider : t.reply.provider,
                        fastPath: typeof parsed.fastPath === "boolean" ? parsed.fastPath : t.reply.fastPath,
                        promptTokens: typeof parsed.promptTokens === "number" ? parsed.promptTokens : t.reply.promptTokens,
                        completionTokens: typeof parsed.completionTokens === "number" ? parsed.completionTokens : t.reply.completionTokens,
                        cachedTokens: typeof parsed.cachedTokens === "number" ? parsed.cachedTokens : t.reply.cachedTokens,
                        estimatedCostUsd: typeof parsed.estimatedCostUsd === "number" ? parsed.estimatedCostUsd : t.reply.estimatedCostUsd,
                        latencyMs: typeof parsed.latencyMs === "number" ? parsed.latencyMs : t.reply.latencyMs,
                        verifierPassed: typeof parsed.verifierPassed === "boolean" ? parsed.verifierPassed : t.reply.verifierPassed,
                      },
                    }
                  : t,
              ),
            );
          } else if (eventName === "error") {
            toast.error(String(parsed.message ?? (ar ? "حدث خطأ أثناء البث." : "Streaming error.")));
          }
        }
      }

      await loadSessions(sessionSearch);
    } catch (err) {
      if ((err as Error)?.name !== "AbortError") {
        toast.error(ar ? "تعذر إتمام الطلب للمساعد الذكي." : "Failed to complete AI Assistant request.");
      }
    } finally {
      if (abortRef.current === controller) {
        abortRef.current = null;
        setStreaming(false);
      }
      setTurns(prev => prev.map(t => (t.id === turnId ? { ...t, streaming: false, statusStep: undefined } : t)));
    }
  }

  function handleSubmit(e: FormEvent) {
    e.preventDefault();
    void askQuestion(question);
  }

  function handleFollowup(action: AssistantSuggestedAction) {
    if (action.featureId) {
      void askQuestion(action.prompt, parcel, action.featureId, action.toolHint ?? undefined);
    } else {
      void askQuestion(action.prompt, parcel, undefined, action.toolHint ?? undefined);
    }
  }

  async function handleExportBriefPdf(turn: ConversationTurn) {
    const answerText = ar ? (turn.reply.answerAr || turn.reply.answerEn || "") : (turn.reply.answerEn || turn.reply.answerAr || "");
    if (!answerText) return;
    const token = await fetchCsrfToken();
    const toastId = toast.loading(ar ? "جارٍ توليد تقرير PDF (Chromium)…" : "Rendering executive brief PDF…");
    try {
      const response = await fetch("/api/v1/assistant/export-pdf", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-CSRF-Token": token },
        body: JSON.stringify({
          title: turn.parcelHint ? `${turn.parcelHint} — ${turn.question}` : turn.question,
          answer: answerText,
          lang: locale,
          provider: turn.reply.provider,
          kpis: turn.reply.kpis,
          breakdown: turn.reply.breakdown,
          facts: turn.reply.facts,
          sources: turn.reply.sources,
        }),
      });
      if (!response.ok) throw new Error("PDF error");
      const blob = await response.blob();
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = `acud-brief-${turn.parcelHint || "summary"}.pdf`;
      document.body.appendChild(a);
      a.click();
      a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 2500);
      toast.success(ar ? "تم تحميل التقرير التنفيذي (PDF)." : "Executive PDF brief downloaded.", { id: toastId });
    } catch {
      toast.error(ar ? "تعذر تصدير PDF." : "Failed to export PDF.", { id: toastId });
    }
  }

  const activeSession = useMemo(() => sessions.find(s => s.sessionId === activeSessionId), [sessions, activeSessionId]);
  const lastAnsweredTurn = useMemo(() => [...turns].reverse().find(t => !t.streaming), [turns]);

  return (
    <div className="ai-enterprise-shell" dir={ar ? "rtl" : "ltr"}>
      <SessionSidebar
        locale={locale}
        sessions={sessions}
        activeSessionId={activeSessionId}
        searchQuery={sessionSearch}
        loading={sessionsLoading}
        onSearchChange={setSessionSearch}
        onSelectSession={id => void openSession(id)}
        onNewSession={() => void createNewSession()}
        onRefresh={() => void loadSessions(sessionSearch)}
        open={sidebarOpen}
        onCloseMobile={() => {
          if (window.matchMedia("(max-width: 780px)").matches) setSidebarOpen(false);
        }}
      />

      <main className="ai-main-pane">
        <header className="ai-topbar">
          <div className="ai-topbar-left">
            <button
              type="button"
              className="icon-button"
              onClick={() => setSidebarOpen(v => !v)}
              title={ar ? "قائمة الجلسات" : "Toggle Sessions"}
              aria-label={ar ? "قائمة الجلسات" : "Toggle Sessions"}
              aria-expanded={sidebarOpen}
            >
              <Icon name="panel" size={17} />
            </button>
            <div className="ai-title-wrap">
              <h1>
                <Icon name="assistant" size={18} />
                {ar ? "مساعد ACUD الذكي وتحليلات المحفظة" : "ACUD Assistant & Portfolio Analysis"}
              </h1>
              <span className="ai-sub-status">
                {activeSession ? activeSession.title : (ar ? "متصل ببيانات PostGIS الحية" : "Connected to live PostGIS DB")}
              </span>
            </div>
          </div>

          <div className="ai-topbar-actions">
            <div className="ai-mode-switch" role="tablist">
              <button
                type="button"
                role="tab"
                aria-selected={workspaceTab === "chat"}
                className={workspaceTab === "chat" ? "is-active" : ""}
                onClick={() => setWorkspaceTab("chat")}
              >
                <Icon name="assistant" size={14} />
                {ar ? "المساعد الذكي" : "AI Analyst"}
              </button>
              <button
                type="button"
                role="tab"
                aria-selected={workspaceTab === "or"}
                className={workspaceTab === "or" ? "is-active" : ""}
                onClick={() => setWorkspaceTab("or")}
              >
                <Icon name="sliders" size={14} />
                {ar ? "تحسين المحفظة (OR)" : "OR Portfolio Studio"}
              </button>
            </div>

            <button
              type="button"
              className={`ui-button ai-btn-sm ${mapOpen ? "primary" : "secondary"}`}
              onClick={() => setMapOpen(v => !v)}
            >
              <Icon name="layers" size={14} />
              {mapOpen ? (ar ? "إخفاء الخريطة" : "Hide Map") : (ar ? "إظهار الخريطة" : "Show Map")}
            </button>

            {lastAnsweredTurn && (
              <button
                type="button"
                className="ui-button secondary ai-btn-sm"
                onClick={() => void handleExportBriefPdf(lastAnsweredTurn)}
              >
                <Icon name="printer" size={14} />
                {ar ? "تصدير PDF" : "PDF Brief"}
              </button>
            )}

            <Link href={rolePath(inspectRole)} className="ui-button secondary ai-btn-sm">
              <Icon name="office" size={14} />
              {ar ? "الخريطة التشغيلية" : "Parcels Workspace"}
            </Link>
          </div>
        </header>

        <div className={`ai-body-grid ${mapOpen ? "with-map" : "full-width"}`}>
          <div className="ai-primary-col">
            {workspaceTab === "chat" ? (
              <div className="ai-chat-column">
                <div className="ai-thread" ref={threadRef}>
                  {turns.length === 0 ? (
                    <div className="ai-welcome">
                      <div className="ai-welcome-badge">
                        <Icon name="sparkles" size={26} />
                      </div>
                      <h2>
                        {ar
                          ? "المساعد التنفيذي المدعوم بالتحقق العددي الصارم ومحرك OR-Tools"
                          : "Deterministic GIS Analyst · Hallucination-Guarded · Google OR-Tools"}
                      </h2>
                      <p>
                        {ar
                          ? "اسأل بالعربية الفصحى أو العامية المصرية أو الإنجليزية، استخرج كشوف Excel وملفات PDF، قارن المطورين، اطبع لوحات هندسية، وشغّل خطط الطرح المثلى."
                          : "Ask in Arabic, Egyptian dialect, or English — inspect parcels, search deeds, compare developers, print custom architectural overlays, export SAX Excel, and optimize land release."}
                      </p>
                      <div className="ai-quick-grid">
                        {QUICK_PROMPTS[locale].map(q => (
                          <button
                            key={q.label}
                            type="button"
                            className="ai-quick-card"
                            onClick={() => void askQuestion(q.question, "parcel" in q ? q.parcel : undefined)}
                          >
                            <strong>{q.label}</strong>
                            <span>{q.question}</span>
                          </button>
                        ))}
                      </div>
                    </div>
                  ) : (
                    turns.map(t => (
                      <AssistantTurnCard
                        key={t.id}
                        turn={t}
                        locale={locale}
                        roles={roles}
                        onSelectParcelChoice={(label, fid, origQ) => {
                          setParcel(label);
                          void askQuestion(origQ, label, fid);
                        }}
                        onFollowupClick={handleFollowup}
                        onHighlightParcels={(ids, reason) => {
                          setHighlightFeatureIds(ids);
                          setHighlightReason(reason || null);
                          setMapOpen(true);
                        }}
                        onOpenDocument={setPreviewDoc}
                        onOpenLayout={setPreviewLayout}
                        onOpenInOrStudio={plan => {
                          setHandoffPlan(plan);
                          setWorkspaceTab("or");
                        }}
                        onRegenerate={old => void askQuestion(old.question, old.parcelHint)}
                        onExportBriefPdf={tItem => void handleExportBriefPdf(tItem)}
                      />
                    ))
                  )}
                </div>

                <form className="ai-composer" onSubmit={handleSubmit}>
                  <div className="ai-composer-inputs">
                    <input
                      type="text"
                      className="ai-parcel-input"
                      disabled={switchingSession}
                      dir={textDirection(parcel)}
                      value={parcel}
                      onChange={e => setParcel(e.target.value)}
                      placeholder={ar ? "كود قطعة اختياري (NAC-A-01)…" : "Optional parcel (NAC-A-01)…"}
                      aria-label={ar ? "كود القطعة" : "Parcel Code"}
                    />
                    <input
                      type="text"
                      className="ai-question-input"
                      disabled={switchingSession}
                      dir={textDirection(question)}
                      value={question}
                      onChange={e => setQuestion(e.target.value)}
                      placeholder={
                        ar
                          ? "اكتب سؤالك هنا… (مثال: قارن طلعت مصطفى وبالم هيلز أو هات قطع الحي السابع R7)"
                          : "Ask anything… (e.g., Compare TMG vs Palm Hills or optimize portfolio)"
                      }
                      aria-label={ar ? "سؤال المساعد" : "Assistant question"}
                    />
                    {streaming ? (
                      <button
                        type="button"
                        className="ui-button danger ai-stop-btn"
                        onClick={stopStreaming}
                      >
                        <Icon name="stop" size={15} />
                        {ar ? "إيقاف التوليد" : "Stop"}
                      </button>
                    ) : (
                      <button type="submit" className="ui-button primary ai-send-btn" disabled={switchingSession || !question.trim()}>
                        <Icon name="send" size={16} />
                        {ar ? "إرسال" : "Send"}
                      </button>
                    )}
                  </div>
                </form>
              </div>
            ) : (
              <div className="ai-or-scroll">
                <OrCommandPanel
                  locale={locale}
                  externalPlan={handoffPlan}
                  onHighlightParcels={(ids, reason) => {
                    setHighlightFeatureIds(ids);
                    setHighlightReason(reason);
                    setMapOpen(true);
                  }}
                  onUpdateHealthOverlay={setHealthOverlay}
                  showHealthOverlay={showHealthOverlay}
                  onToggleHealthOverlay={() => {
                    setShowHealthOverlay(v => !v);
                    setMapOpen(true);
                  }}
                />
              </div>
            )}
          </div>

          {mapOpen && (
            <aside className="ai-map-pane" aria-label={ar ? "الخريطة المتزامنة" : "Synced Spatial Map"}>
              <WorkspaceMap
                features={mapFeatures}
                highlightFeatureIds={highlightFeatureIds}
                highlightReason={highlightReason}
                onClearHighlight={() => {
                  setHighlightFeatureIds([]);
                  setHighlightReason(null);
                }}
                healthOverlay={healthOverlay}
                showHealthOverlay={showHealthOverlay}
              />
            </aside>
          )}
        </div>
      </main>

      <DocumentPreviewModal doc={previewDoc} locale={locale} onClose={() => setPreviewDoc(null)} />
      <LayoutPreviewModal
        layout={previewLayout}
        locale={locale}
        canEditTemplates={canEditTemplates}
        onClose={() => setPreviewLayout(null)}
      />
    </div>
  );
}
