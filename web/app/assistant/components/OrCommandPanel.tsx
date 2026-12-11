"use client";

import { useEffect, useState } from "react";
import { toast } from "sonner";
import { Icon } from "../../icons";
import type {
  AssistantOrPayload,
  FollowupItem,
  HealthScoreItem,
  OrPlanCompareResult,
  OrPlanListItem,
} from "../types";
import { apiJson } from "./api";
import type { MapHealthBand } from "../../workspace-map";

function bandBadgeClass(band: string) {
  switch (band.toLowerCase()) {
    case "green": return "band-green";
    case "blue": return "band-blue";
    case "yellow": return "band-yellow";
    default: return "band-red";
  }
}

export default function OrCommandPanel({
  locale,
  externalPlan,
  onHighlightParcels,
  onUpdateHealthOverlay,
  showHealthOverlay,
  onToggleHealthOverlay,
}: {
  locale: "ar" | "en";
  externalPlan?: AssistantOrPayload | null;
  onHighlightParcels: (featureIds: string[], reason: string) => void;
  onUpdateHealthOverlay: (bands: MapHealthBand[]) => void;
  showHealthOverlay: boolean;
  onToggleHealthOverlay: () => void;
}) {
  const ar = locale === "ar";
  const [healthItems, setHealthItems] = useState<HealthScoreItem[]>([]);
  const [bands, setBands] = useState({ green: 0, blue: 0, yellow: 0, red: 0, total: 0 });
  const [plans, setPlans] = useState<OrPlanListItem[]>([]);
  const [activePlan, setActivePlan] = useState<AssistantOrPayload | null>(externalPlan ?? null);
  const [comparePlanId, setComparePlanId] = useState<string>("");
  const [comparison, setComparison] = useState<OrPlanCompareResult | null>(null);
  const [followups, setFollowups] = useState<FollowupItem[]>([]);
  const [openWhyIds, setOpenWhyIds] = useState<Record<string, boolean>>({});
  const [busy, setBusy] = useState(false);
  const [permissions, setPermissions] = useState({ canAdopt: false, canSync: false });

  // What-If MILP Sliders
  const [wRisk, setWRisk] = useState(0.4);
  const [wRelease, setWRelease] = useState(0.35);
  const [wService, setWService] = useState(0.25);
  const [maxTrackingCapacity, setMaxTrackingCapacity] = useState(10);
  const [antiCannibalizationDist, setAntiCannibalizationDist] = useState(100);
  const [serviceRadiusMetres, setServiceRadiusMetres] = useState(800);
  const [districtFilter, setDistrictFilter] = useState("");

  async function refreshAll() {
    try {
      const [hRes, pRes, fRes] = await Promise.all([
        apiJson<{ total: number; bands: { green: number; blue: number; yellow: number; red: number }; items: HealthScoreItem[]; canAdopt: boolean; canSync: boolean }>("or/health-scores"),
        apiJson<OrPlanListItem[]>("or/portfolio-plan"),
        apiJson<FollowupItem[]>("or/followups"),
      ]);
      setHealthItems(hRes.items);
      setPermissions({ canAdopt: hRes.canAdopt, canSync: hRes.canSync });
      setBands({ ...hRes.bands, total: hRes.total });
      onUpdateHealthOverlay(hRes.items.map(i => ({ featureId: i.featureId, colorBand: i.colorBand, score: i.score })));
      setPlans(pRes);
      if (!activePlan && pRes[0]?.result) setActivePlan(pRes[0].result);
      if (pRes.length >= 2 && !comparePlanId) setComparePlanId(pRes[1].planId);
      setFollowups(fRes);
    } catch {
      toast.error(ar ? "تعذر تحميل مؤشرات OR-Tools." : "Could not load OR Portfolio engine data.");
    }
  }

  useEffect(() => {
    void refreshAll();
  }, []);

  useEffect(() => {
    if (externalPlan) {
      setActivePlan(externalPlan);
    }
  }, [externalPlan]);

  async function runOptimization() {
    setBusy(true);
    setComparison(null);
    try {
      const res = await apiJson<AssistantOrPayload>("or/portfolio-plan/optimize", {
        method: "POST",
        body: {
          district: districtFilter.trim() || null,
          wRisk,
          wRelease,
          wService,
          maxTrackingCapacity,
          antiCannibalizationDist,
          serviceRadiusMetres,
          minServiceCoverageRatio: 0,
        },
      });
      setActivePlan(res);
      if (res.status === "OPTIMAL" || res.status === "FEASIBLE") {
        toast.success(ar ? `تم حل خطة المحفظة (${res.solverBackend} · ${res.solveTimeMs}ms)` : `OR plan solved (${res.solverBackend} in ${res.solveTimeMs}ms)`);
      } else {
        toast.warning(ar ? `لا توجد خطة قابلة للاعتماد (${res.status})` : `No feasible plan to adopt (${res.status})`);
      }
      await refreshAll();
    } catch (e) {
      toast.error(e instanceof Error ? e.message : ar ? "فشل تشغيل محرك التحسين." : "OR Optimization failed.");
    } finally {
      setBusy(false);
    }
  }

  async function adoptActivePlan() {
    if (!activePlan) return;
    setBusy(true);
    try {
      const res = await apiJson<{ status: string; followupsCreated: number }>(`or/portfolio-plan/${activePlan.planId}/adopt`, {
        method: "POST",
      });
      toast.success(
        ar
          ? `تم اعتماد الخطة وإنشاء ${res.followupsCreated} تذكرة متابعة.`
          : `Plan adopted — ${res.followupsCreated} parcel follow-ups created.`,
      );
      await refreshAll();
    } catch {
      toast.error(ar ? "تعذر اعتماد الخطة." : "Failed to adopt plan.");
    } finally {
      setBusy(false);
    }
  }

  async function compareWithScenario() {
    if (!activePlan || !comparePlanId || activePlan.planId === comparePlanId) {
      toast.info(ar ? "اختر سيناريو آخر مختلف للمقارنة." : "Select a second saved scenario to compare.");
      return;
    }
    setBusy(true);
    try {
      const cmp = await apiJson<OrPlanCompareResult>(`or/portfolio-plan/${activePlan.planId}/compare/${comparePlanId}`);
      setComparison(cmp);
    } catch {
      toast.error(ar ? "تعذر مقارنة السيناريوهات." : "Scenario comparison failed.");
    } finally {
      setBusy(false);
    }
  }

  async function updateFollowupStatus(id: string, status: string) {
    try {
      await apiJson(`or/followups/${id}`, { method: "PATCH", body: { status } });
      setFollowups(prev => prev.map(f => (f.followupId === id ? { ...f, status } : f)));
      toast.success(ar ? "تم تحديث حالة المتابعة." : "Follow-up status updated.");
    } catch {
      toast.error(ar ? "فشل تحديث الحالة." : "Status update failed.");
    }
  }

  async function syncFollowups() {
    setBusy(true);
    try {
      const res = await apiJson<{ resolvedCount: number }>("or/followups/sync", { method: "POST" });
      toast.success(
        ar
          ? `تمت المزامنة: إغلاق ${res.resolvedCount} متابعة مكتملة تلقائياً.`
          : `Synced with live DB: ${res.resolvedCount} follow-up(s) auto-resolved.`,
      );
      await refreshAll();
    } catch {
      toast.error(ar ? "تعذر المزامنة التلقائية." : "Sync failed.");
    } finally {
      setBusy(false);
    }
  }

  const uniqueDistricts = [...new Set(healthItems.map(h => h.district).filter(Boolean))];
  const wTotal = wRisk + wRelease + wService || 1;

  return (
    <div className="ai-or-panel">
      {/* Health Band Strip */}
      <section className="ai-or-section">
        <div className="ai-or-head">
          <div>
            <h3>{ar ? "صحة المحفظة العقارية (Deterministic Health Scores)" : "Portfolio Health Index (Green / Blue / Yellow / Red)"}</h3>
            <p className="review-subtle">
              {ar ? `إجمالي ${bands.total} قطعة مقيّمة حتمياً من بيانات PostGIS والتراخيص` : `${bands.total} parcels scored deterministically from PostGIS & licenses`}
            </p>
          </div>
          <button
            type="button"
            className={`ui-button ai-btn-sm ${showHealthOverlay ? "primary" : "secondary"}`}
            onClick={onToggleHealthOverlay}
          >
            <Icon name="layers" size={14} />
            {showHealthOverlay ? (ar ? "إخفاء التلوين على الخريطة" : "Hide Map Health Colors") : (ar ? "عرض ألوان الصحة على الخريطة" : "Overlay Health on Map")}
          </button>
        </div>

        <div className="ai-band-grid">
          <div className="ai-band-card band-green"><strong>{bands.green}</strong><span>{ar ? "أخضر (مكتمل/سليم)" : "Green (Healthy)"}</span></div>
          <div className="ai-band-card band-blue"><strong>{bands.blue}</strong><span>{ar ? "أزرق (متاح للطرح)" : "Blue (Release Ready)"}</span></div>
          <div className="ai-band-card band-yellow"><strong>{bands.yellow}</strong><span>{ar ? "أصفر (تحذير/تعثر)" : "Yellow (Warning)"}</span></div>
          <div className="ai-band-card band-red"><strong>{bands.red}</strong><span>{ar ? "أحمر (تدخل عاجل)" : "Red (Critical Risk)"}</span></div>
        </div>
      </section>

      {/* What-If Optimization Workbench */}
      <section className="ai-or-section">
        <div className="ai-or-head">
          <div>
            <h3>{ar ? "محاكاة خطة الإدارة والطرح (Google OR-Tools MILP)" : "What-If Portfolio & Land Release Optimizer (OR-Tools HiGHS)"}</h3>
            <p className="review-subtle">{ar ? "موازنة بين متابعة المخاطر وأولوية الطرح والتغطية الخدمية، مع مراعاة التباعد المكاني" : "Balances risk follow-up, release priority, and service coverage while enforcing spatial separation."}</p>
          </div>
          <button type="button" className="ui-button primary ai-btn-sm" disabled={busy} onClick={() => void runOptimization()}>
            <Icon name="activity" size={14} />
            {busy ? (ar ? "جارٍ التحسين…" : "Solving MILP…") : (ar ? "تشغيل المحسن (MILP)" : "Run Optimization")}
          </button>
        </div>

        <div className="ai-slider-grid">
          <label>
            <span>{ar ? "وزن المخاطر والمتابعة" : "Risk Weight"} ({Math.round((wRisk / wTotal) * 100)}%)</span>
            <input type="range" min={0} max={1} step={0.05} value={wRisk} onChange={e => setWRisk(Number(e.target.value))} />
          </label>
          <label>
            <span>{ar ? "وزن الطرح والعائد" : "Release Weight"} ({Math.round((wRelease / wTotal) * 100)}%)</span>
            <input type="range" min={0} max={1} step={0.05} value={wRelease} onChange={e => setWRelease(Number(e.target.value))} />
          </label>
          <label>
            <span>{ar ? "وزن تغطية الخدمات (MCLP)" : "Service MCLP"} ({Math.round((wService / wTotal) * 100)}%)</span>
            <input type="range" min={0} max={1} step={0.05} value={wService} onChange={e => setWService(Number(e.target.value))} />
          </label>
          <label>
            <span>{ar ? "سعة التفتيش" : "Tracking Cap"}: {maxTrackingCapacity}</span>
            <input type="range" min={1} max={30} step={1} value={maxTrackingCapacity} onChange={e => setMaxTrackingCapacity(Number(e.target.value))} />
          </label>
          <label>
            <span>{ar ? "مسافة منع التزاحم" : "Anti-Cannibalization"}: {antiCannibalizationDist}m</span>
            <input type="range" min={0} max={400} step={25} value={antiCannibalizationDist} onChange={e => setAntiCannibalizationDist(Number(e.target.value))} />
          </label>
          <label>
            <span>{ar ? "نصف قطر الخدمة" : "Service Radius"}: {serviceRadiusMetres}m</span>
            <input type="range" min={150} max={1500} step={50} value={serviceRadiusMetres} onChange={e => setServiceRadiusMetres(Number(e.target.value))} />
          </label>
          <label>
            <span>{ar ? "تصفية بالحي" : "District Scope"}</span>
            <select value={districtFilter} onChange={e => setDistrictFilter(e.target.value)}>
              <option value="">{ar ? "جميع الأحياء (51 قطعة)" : "All Districts"}</option>
              {uniqueDistricts.map(d => <option key={d} value={d}>{d}</option>)}
            </select>
          </label>
        </div>

        {activePlan && (
          <div className="ai-or-result">
            <div className="ai-or-meta-bar">
              <span className="ai-badge-accent">{activePlan.status} · {activePlan.solverBackend} · {activePlan.solveTimeMs}ms</span>
              {activePlan.relaxedConstraints.length > 0 && (
                <span className="ai-badge-warn">
                  {ar ? "تخفيف قيود:" : "Relaxed:"} {activePlan.relaxedConstraints.join(", ")}
                </span>
              )}
              <div className="ai-modal-actions">
                <button
                  type="button"
                  className="ui-button secondary ai-btn-sm"
                  onClick={() =>
                    onHighlightParcels(
                      activePlan.assignments.filter(a => a.action !== "hold").map(a => a.featureId),
                      ar ? "القطع المختارة في خطة OR-Tools" : "OR-Tools Selected Portfolio Parcels",
                    )
                  }
                >
                  <Icon name="mapPin" size={14} />
                  {ar ? "تحديد على الخريطة" : "Highlight on Map"}
                </button>
                {permissions.canAdopt && <button type="button" className="ui-button primary ai-btn-sm" disabled={busy || !activePlan.assignments.some(item => item.action !== "hold")} onClick={() => void adoptActivePlan()}>
                  <Icon name="check" size={14} />
                  {ar ? "اعتماد الخطة وإنشاء المتابعات" : "Adopt Plan & Generate Follow-ups"}
                </button>}
              </div>
            </div>

            <div className="ai-or-summary-strip">
              <div><small>{ar ? "متابعة وتدخل" : "Track"}</small><strong>{activePlan.summary.trackedCount}</strong></div>
              <div><small>{ar ? "طرح استثماري" : "Release"}</small><strong>{activePlan.summary.releasedCount}</strong></div>
              <div><small>{ar ? "خدمات مجتمعية" : "Service"}</small><strong>{activePlan.summary.serviceCount}</strong></div>
              <div><small>{ar ? "مساحة الطرح" : "Released Area"}</small><strong dir="ltr">{Math.round(activePlan.summary.totalReleasedAreaSqM).toLocaleString()} m²</strong></div>
              <div><small>{ar ? "السكان المسجّلون ضمن التغطية" : "Recorded population covered"}</small><strong dir="ltr">{activePlan.summary.populationCovered.toLocaleString()}</strong></div>
              <div><small>{ar ? "مجموع مؤشرات المخاطر المتابَعة" : "Tracked Risk Score"}</small><strong dir="ltr">{activePlan.summary.totalValueAtRiskAddressed.toLocaleString()}</strong></div>
            </div>

            {/* Scenario A vs B comparison */}
            {plans.length >= 2 && (
              <div className="ai-or-compare-bar">
                <label className="ai-inline-label">
                  <span>{ar ? "مقارنة مع سيناريو:" : "Compare vs Scenario:"}</span>
                  <select value={comparePlanId} onChange={e => setComparePlanId(e.target.value)}>
                    {plans.map((p, idx) => (
                      <option key={p.planId} value={p.planId}>
                        #{idx + 1} · {p.status} · Track {p.result.summary.trackedCount} / Release {p.result.summary.releasedCount} ({new Date(p.createdAt).toLocaleTimeString()})
                      </option>
                    ))}
                  </select>
                </label>
                <button type="button" className="ui-button secondary ai-btn-sm" disabled={busy} onClick={() => void compareWithScenario()}>
                  {ar ? "مقارنة الفروق (A vs B)" : "Compare A vs B"}
                </button>
              </div>
            )}

            {comparison && (
              <div className="ai-compare-box">
                <h5>{ar ? "فروق السيناريو (B - A)" : "Scenario Deltas (B − A)"}</h5>
                <div className="ai-compare-deltas">
                  <span>{ar ? "متابعة Δ:" : "Track Δ:"} <strong>{comparison.deltas.trackedDelta >= 0 ? `+${comparison.deltas.trackedDelta}` : comparison.deltas.trackedDelta}</strong></span>
                  <span>{ar ? "طرح Δ:" : "Release Δ:"} <strong>{comparison.deltas.releasedDelta >= 0 ? `+${comparison.deltas.releasedDelta}` : comparison.deltas.releasedDelta}</strong></span>
                  <span>{ar ? "خدمات Δ:" : "Service Δ:"} <strong>{comparison.deltas.serviceDelta >= 0 ? `+${comparison.deltas.serviceDelta}` : comparison.deltas.serviceDelta}</strong></span>
                  <span>{ar ? "مساحة الطرح Δ:" : "Released m² Δ:"} <strong dir="ltr">{comparison.deltas.releasedAreaSqMDelta >= 0 ? `+${comparison.deltas.releasedAreaSqMDelta}` : comparison.deltas.releasedAreaSqMDelta}</strong></span>
                  <span>{ar ? "السكان Δ:" : "Population Δ:"} <strong dir="ltr">{comparison.deltas.populationCoveredDelta >= 0 ? `+${comparison.deltas.populationCoveredDelta}` : comparison.deltas.populationCoveredDelta}</strong></span>
                </div>
                {comparison.actionChanges.length > 0 && (
                  <p className="review-subtle">
                    {ar ? `تغيّر القرار لـ ${comparison.actionChanges.length} قطعة:` : `${comparison.actionChanges.length} parcel(s) switched action:`}{" "}
                    {comparison.actionChanges.slice(0, 6).map(c => `${c.parcelNumber} (${c.actionA}→${c.actionB})`).join(" · ")}
                  </p>
                )}
              </div>
            )}

            <div className="ai-table-scroll">
              <table className="ai-data-table">
                <thead>
                  <tr>
                    <th>{ar ? "القطعة" : "Parcel"}</th>
                    <th>{ar ? "الحي" : "District"}</th>
                    <th>{ar ? "الصحة" : "Health"}</th>
                    <th>{ar ? "المساحة (م²)" : "Area (m²)"}</th>
                    <th>{ar ? "القرار الأمثل" : "Action"}</th>
                    <th>{ar ? "التفسير الرياضي" : "Justification"}</th>
                  </tr>
                </thead>
                <tbody>
                  {activePlan.assignments.filter(a => a.action !== "hold").slice(0, 30).map(a => {
                    const expanded = !!openWhyIds[a.featureId];
                    return (
                      <tr key={a.featureId}>
                        <td>
                          <button type="button" className="ai-code-link" onClick={() => onHighlightParcels([a.featureId], a.parcelNumber)}>
                            {a.parcelNumber}
                          </button>
                        </td>
                        <td>{a.district}</td>
                        <td><span className={`ai-band-pill ${bandBadgeClass(a.colorBand)}`}>{a.healthScore} · {a.colorBand}</span></td>
                        <td dir="ltr" className="is-num">{Math.round(a.areaSqM).toLocaleString()}</td>
                        <td><strong className={`ai-action-tag action-${a.action}`}>{a.action.toUpperCase()}</strong></td>
                        <td>
                          <button
                            type="button"
                            className="ai-why-btn"
                            onClick={() => setOpenWhyIds(prev => ({ ...prev, [a.featureId]: !prev[a.featureId] }))}
                          >
                            {expanded ? (ar ? "إخفاء السبب" : "Hide Why") : (ar ? "لماذا اختيرت؟" : "Why Selected?")}
                          </button>
                          {expanded && <div className="ai-why-text">{ar ? a.whySelectedAr : a.whySelectedEn}</div>}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          </div>
        )}
      </section>

      {/* Follow-up Execution Tracker */}
      <section className="ai-or-section">
        <div className="ai-or-head">
          <div>
            <h3>{ar ? "تذاكر المتابعة التنفيذية والمزامنة" : "Active Portfolio Follow-ups & Live Sync"}</h3>
            <p className="review-subtle">{ar ? `${followups.length} إجراء متابعة مرتبط بخطط التحسين` : `${followups.length} actionable parcel follow-ups`}</p>
          </div>
          {permissions.canSync && <button type="button" className="ui-button secondary ai-btn-sm" disabled={busy} onClick={() => void syncFollowups()}>
            <Icon name="refresh" size={14} />
            {ar ? "مزامنة تلقائية مع التراخيص" : "Sync with Live Status"}
          </button>}
        </div>

        {followups.length === 0 ? (
          <p className="review-subtle">{ar ? "اعتمد خطة أعلاه لتوليد مهام المتابعة للقطع." : "Adopt an optimization plan above to generate trackable follow-ups."}</p>
        ) : (
          <div className="ai-table-scroll">
            <table className="ai-data-table">
              <thead>
                <tr>
                  <th>{ar ? "القطعة" : "Parcel"}</th>
                  <th>{ar ? "الحي" : "District"}</th>
                  <th>{ar ? "النوع" : "Action"}</th>
                  <th>{ar ? "الصحة" : "Health"}</th>
                  <th>{ar ? "الحالة" : "Status"}</th>
                </tr>
              </thead>
              <tbody>
                {followups.slice(0, 25).map(f => (
                  <tr key={f.followupId}>
                    <td>
                      <button type="button" className="ai-code-link" onClick={() => onHighlightParcels([f.featureId], f.parcelNumber)}>
                        {f.parcelNumber}
                      </button>
                    </td>
                    <td>{f.district}</td>
                    <td><strong className={`ai-action-tag action-${f.actionType}`}>{f.actionType}</strong></td>
                    <td><span className={`ai-band-pill ${bandBadgeClass(f.colorBand)}`}>{f.healthScore}</span></td>
                    <td>
                      <select
                        className="ai-select-sm"
                        value={f.status}
                        onChange={e => void updateFollowupStatus(f.followupId, e.target.value)}
                      >
                        <option value="open">{ar ? "مفتوحة" : "Open"}</option>
                        <option value="in_progress">{ar ? "قيد التنفيذ" : "In Progress"}</option>
                        <option value="resolved">{ar ? "مغلقة / منتهية" : "Resolved"}</option>
                        <option value="closed">{ar ? "مؤرشفة" : "Closed"}</option>
                      </select>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
