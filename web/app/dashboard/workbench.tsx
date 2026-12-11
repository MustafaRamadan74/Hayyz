"use client";

import dynamic from "next/dynamic";
import Link from "next/link";
import { useEffect, useState } from "react";
import { toast } from "sonner";
import { Icon } from "../icons";
import { useOfficeRead } from "../office/data";
import { primaryParcelRole, rolePath, type Profile, type WorkspaceRole } from "../lib/workspace";
import { usePreferences } from "../preferences";
import type { DashboardParcelItem } from "./dashboard-map";
import "./dashboard.css";

const DashboardMap = dynamic(() => import("./dashboard-map"), { ssr: false });

type DashboardCategory = {
  key: "transacted" | "untransacted" | "utility";
  count: number;
  areaSqM: number;
  percent: number;
};

type DashboardDistrict = {
  district: string;
  transacted: number;
  untransacted: number;
  utility: number;
  total: number;
  areaSqM: number;
};

type DashboardLandUse = {
  code: number;
  label: string;
  count: number;
  areaSqM: number;
};

type DashboardLicenseStatus = {
  status: number;
  labelEn: string;
  labelAr: string;
  count: number;
};

type DashboardDeveloper = {
  developer: string;
  count: number;
  areaSqM: number;
};

type DashboardLandUseOption = {
  code: number;
  label: string;
};

type DashboardSummary = {
  totalParcels: number;
  totalAreaSqM: number;
  totalAreaFeddan: number;
  pendingReviewCount: number;
  pendingRemovalCount: number;
  licensedCount: number;
  licensedPercent: number;
  categories: DashboardCategory[];
  byDistrict: DashboardDistrict[];
  byLandUse: DashboardLandUse[];
  byLicenseStatus: DashboardLicenseStatus[];
  topDevelopers: DashboardDeveloper[];
  allDistricts: string[];
  allLandUses: DashboardLandUseOption[];
  parcels: DashboardParcelItem[];
};

const categoryMeta = {
  transacted: {
    en: "Transacted Lands",
    ar: "أراضي تم التصرف بها",
    subEn: "Active allocations, leases & contracts",
    subAr: "تخصيصات وعقود وحالات جارية",
    color: "#dc2626",
    icon: "layers" as const,
  },
  untransacted: {
    en: "Untransacted Reserve",
    ar: "أراضي لم يتم التصرف بها",
    subEn: "Available / reserve inventory",
    subAr: "مخزون متاح وغير مخصص",
    color: "#64748b",
    icon: "box" as const,
  },
  utility: {
    en: "Service Utility Lands",
    ar: "أراضي الخدمات والمرافق",
    subEn: "Electrical kiosks, substations & utilities",
    subAr: "أكشاك الكهرباء والمحطات والمرافق العامة",
    color: "#f59e0b",
    icon: "shield" as const,
  },
};

function Sparkline({ color, points }: { color: string; points: string }) {
  return (
    <svg width="78" height="28" viewBox="0 0 78 28" aria-hidden="true">
      <polyline
        fill="none"
        stroke={color}
        strokeWidth="2.2"
        strokeLinecap="round"
        strokeLinejoin="round"
        points={points}
      />
    </svg>
  );
}

export default function DashboardWorkbench({ profile, roles }: { profile: Profile; roles: WorkspaceRole[] }) {
  const { locale, copy } = usePreferences();
  const [category, setCategory] = useState<"" | "transacted" | "untransacted" | "utility">("");
  const [district, setDistrict] = useState("");
  const [landUse, setLandUse] = useState("");
  const [selectedParcel, setSelectedParcel] = useState<string | null>(null);
  const [exportingPdf, setExportingPdf] = useState(false);

  const queryParams = new URLSearchParams();
  if (category) queryParams.set("category", category);
  if (district) queryParams.set("district", district);
  if (landUse) queryParams.set("landUse", landUse);
  const queryString = queryParams.toString();
  const { data, error, pending, retry } = useOfficeRead<DashboardSummary>(
    "dashboard/summary" + (queryString ? "?" + queryString : ""),
  );

  async function exportDashboardPdf() {
    if (exportingPdf) return;
    setExportingPdf(true);
    try {
      const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store", credentials: "include" }).catch(() => null);
      const csrfData = csrf?.ok ? (await csrf.json() as { token?: string }) : null;
      const response = await fetch("/api/v1/dashboard/export-pdf", {
        method: "POST",
        credentials: "include",
        headers: {
          "content-type": "application/json",
          ...(csrfData?.token ? { "x-csrf-token": csrfData.token } : {}),
        },
        body: JSON.stringify({
          category: category || null,
          district: district || null,
          landUse: landUse ? Number(landUse) : null,
          lang: locale,
        }),
      });
      if (!response.ok) throw new Error();
      const blob = await response.blob();
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = "acud-dashboard-report.pdf";
      document.body.appendChild(a);
      a.click();
      a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 4000);
      toast.success(locale === "ar" ? "تم تصدير تقرير الداشبورد بنجاح." : "Dashboard PDF report exported.");
    } catch {
      toast.error(locale === "ar" ? "تعذّر إنشاء PDF؛ يمكنك استخدام طباعة الصفحة." : "PDF service unavailable; using print view.");
      window.print();
    } finally {
      setExportingPdf(false);
    }
  }

  useEffect(() => {
    if (error) {
      toast.error(copy.unavailable);
    }
  }, [error, copy.unavailable]);

  useEffect(() => {
    const refresh = () => retry();
    window.addEventListener("acud:map-updated", refresh);
    return () => window.removeEventListener("acud:map-updated", refresh);
  }, [retry]);

  const hasFilters = Boolean(category || district || landUse);
  function clearFilters() {
    setCategory("");
    setDistrict("");
    setLandUse("");
    setSelectedParcel(null);
  }

  const inspectRole = primaryParcelRole(roles);
  const categories = data?.categories ?? [
    { key: "transacted", count: 0, areaSqM: 0, percent: 0 },
    { key: "untransacted", count: 0, areaSqM: 0, percent: 0 },
    { key: "utility", count: 0, areaSqM: 0, percent: 0 },
  ];

  // Build SVG Donut arcs
  const totalCount = Math.max(1, categories.reduce((acc, c) => acc + c.count, 0));
  const radius = 52;
  const circumference = 2 * Math.PI * radius;
  let offsetAcc = 0;

  const landUses = data?.byLandUse ?? [];
  const maxLandUseCount = Math.max(1, ...landUses.map(u => u.count));
  const topDevelopers = data?.topDevelopers ?? [];
  const maxDevArea = Math.max(1, ...topDevelopers.map(d => d.areaSqM));
  const licenseStatuses = data?.byLicenseStatus ?? [];
  const maxLicenseCount = Math.max(1, ...licenseStatuses.map(l => l.count));
  const pendingGov = (data?.pendingReviewCount ?? 0) + (data?.pendingRemovalCount ?? 0);

  return (
    <div className="dash-page">
      <header className="dash-toolbar">
        <div className="dash-toolbar-title">
          <h1>{copy.dashboardTitle}</h1>
          <p>
            {locale === "ar"
              ? "تحليل محفظة أراضي العاصمة الإدارية الجديدة حسب التصرف والحي والاستخدام وحالة التراخيص"
              : "New Administrative Capital real-time GIS portfolio analytics by disposition, district, land use, and licensing"}
          </p>
        </div>
        <div className="dash-filters">
          <select
            aria-label={copy.district}
            value={district}
            onChange={e => {
              setDistrict(e.target.value);
              setSelectedParcel(null);
            }}
          >
            <option value="">{locale === "ar" ? "كل الأحياء" : "All districts"}</option>
            {(data?.allDistricts ?? []).map(d => (
              <option key={d} value={d}>{d}</option>
            ))}
          </select>

          <select
            aria-label={locale === "ar" ? "استخدام الأرض" : "Land use"}
            value={landUse}
            onChange={e => {
              setLandUse(e.target.value);
              setSelectedParcel(null);
            }}
          >
            <option value="">{locale === "ar" ? "كل الاستخدامات" : "All land uses"}</option>
            {(data?.allLandUses ?? []).map(u => (
              <option key={u.code} value={String(u.code)}>{u.label}</option>
            ))}
          </select>

          {hasFilters && (
            <button type="button" className="ui-button subtle" onClick={clearFilters}>
              <Icon name="close" size={15} />
              {locale === "ar" ? "مسح الفلاتر" : "Clear filters"}
            </button>
          )}

          <button type="button" className="ui-button primary" onClick={() => void exportDashboardPdf()} disabled={exportingPdf}>
            <Icon name="file" size={16} />
            {exportingPdf
              ? (locale === "ar" ? "جارٍ التصدير…" : "Exporting PDF…")
              : (locale === "ar" ? "تصدير تقرير الداشبورد (PDF)" : "Export Dashboard Report (PDF)")}
          </button>

          <Link href="/workspace/assistant?tab=or" className="ui-button secondary">
            <Icon name="activity" size={16} />
            {locale === "ar" ? "تحليل وتحسين المحفظة (OR)" : "Analyze & Optimize Portfolio"}
          </Link>

          <button type="button" className="ui-button secondary" onClick={retry}>
            <Icon name="refresh" size={16} />
            {copy.refresh}
          </button>
        </div>
      </header>

      {error && (
        <p className="inline-status" role="alert">
          {copy.unavailable}
        </p>
      )}

      {/* 6-Card Executive KPI Bento */}
      <section className="dash-kpis" aria-label={locale === "ar" ? "مؤشرات الأراضي" : "Land portfolio KPIs"}>
        <div className="dash-kpi-card total">
          <div className="dash-kpi-top">
            <span className="dash-kpi-label">{locale === "ar" ? "إجمالي المحفظة" : "Total Portfolio"}</span>
            <span className="dash-kpi-icon">
              <Icon name="dashboard" size={18} />
            </span>
          </div>
          <div className="dash-kpi-main">
            <div className="dash-kpi-value">
              {pending && !data ? "…" : (data?.totalParcels ?? 0).toLocaleString(locale)}{" "}
              <small>{locale === "ar" ? "قطعة" : "parcels"}</small>
            </div>
            <Sparkline color="var(--acud-red)" points="2,21 18,16 34,18 48,11 62,12 76,5" />
          </div>
          <div className="dash-kpi-sub">
            <span dir="ltr">{Math.round(data?.totalAreaSqM ?? 0).toLocaleString(locale)} m²</span>
            <span className="dash-kpi-badge" dir="ltr">
              {(data?.totalAreaFeddan ?? 0).toFixed(1)} {locale === "ar" ? "فدان" : "Feddan"}
            </span>
          </div>
        </div>

        {categories.map(cat => {
          const meta = categoryMeta[cat.key];
          const pressed = category === cat.key;
          return (
            <button
              key={cat.key}
              type="button"
              aria-pressed={pressed}
              className={`dash-kpi-card ${cat.key}`}
              onClick={() => setCategory(prev => (prev === cat.key ? "" : cat.key))}
            >
              <div className="dash-kpi-top">
                <span className="dash-kpi-label">{locale === "ar" ? meta.ar : meta.en}</span>
                <span className="dash-kpi-icon">
                  <Icon name={meta.icon} size={18} />
                </span>
              </div>
              <div className="dash-kpi-main">
                <div className="dash-kpi-value">
                  {pending && !data ? "…" : cat.count.toLocaleString(locale)}{" "}
                  <small>{locale === "ar" ? "قطعة" : "parcels"}</small>
                </div>
                <Sparkline
                  color={meta.color}
                  points={
                    cat.key === "transacted"
                      ? "2,22 18,17 34,19 48,10 62,13 76,4"
                      : cat.key === "untransacted"
                        ? "2,18 18,16 34,20 48,14 62,15 76,9"
                        : "2,20 18,22 34,14 48,17 62,9 76,7"
                  }
                />
              </div>
              <div className="dash-kpi-sub">
                <span>{locale === "ar" ? meta.subAr : meta.subEn}</span>
                <span className="dash-kpi-badge" dir="ltr">
                  {cat.percent}% · {Math.round(cat.areaSqM).toLocaleString(locale)} m²
                </span>
              </div>
            </button>
          );
        })}

        <div className="dash-kpi-card governance">
          <div className="dash-kpi-top">
            <span className="dash-kpi-label">{locale === "ar" ? "طلبات حوكمة معلّقة" : "Pending Governance"}</span>
            <span className="dash-kpi-icon">
              <Icon name="review" size={18} />
            </span>
          </div>
          <div className="dash-kpi-main">
            <div className="dash-kpi-value">
              {pending && !data ? "…" : pendingGov.toLocaleString(locale)}{" "}
              <small>{locale === "ar" ? "طلب" : "pending"}</small>
            </div>
            <Sparkline color="var(--accent-blue, #3b82f6)" points="2,16 18,14 34,12 48,17 62,11 76,8" />
          </div>
          <div className="dash-kpi-sub">
            <span>{locale === "ar" ? "مراجعات وطلبات حذف" : "Reviews & removal approvals"}</span>
            <span className="dash-kpi-badge" dir="ltr">
              {locale === "ar"
                ? `مراجعة ${data?.pendingReviewCount ?? 0} · حذف ${data?.pendingRemovalCount ?? 0}`
                : `Rev ${data?.pendingReviewCount ?? 0} · Rem ${data?.pendingRemovalCount ?? 0}`}
            </span>
          </div>
        </div>

        <div className="dash-kpi-card licensed">
          <div className="dash-kpi-top">
            <span className="dash-kpi-label">{locale === "ar" ? "موقف التراخيص" : "Licensing Progress"}</span>
            <span className="dash-kpi-icon">
              <Icon name="check" size={18} />
            </span>
          </div>
          <div className="dash-kpi-main">
            <div className="dash-kpi-value" dir="ltr">
              {pending && !data ? "…" : `${data?.licensedPercent ?? 0}%`}
            </div>
            <Sparkline color="var(--success)" points="2,24 18,20 34,15 48,13 62,8 76,4" />
          </div>
          <div className="dash-kpi-sub">
            <span>{locale === "ar" ? "القطع الحاصلة على ترخيص بناء" : "Building permits issued"}</span>
            <span className="dash-kpi-badge" dir="ltr">
              {data?.licensedCount ?? 0} {locale === "ar" ? "مرخصة" : "licensed"}
            </span>
          </div>
        </div>
      </section>

      {/* Main Split: Spatial Map + Charts & Parcels */}
      <div className="dash-main">
        <div className="dash-left-col">
          <section className="dash-card">
            <div className="dash-card-header">
              <h2>{locale === "ar" ? "العرض المكاني لتصنيفات الأراضي" : "Interactive GIS Parcel Viewer"}</h2>
              <div className="dash-pills">
                {(["", "transacted", "untransacted", "utility"] as const).map(key => (
                  <button
                    key={key || "all"}
                    type="button"
                    className="dash-pill"
                    aria-pressed={category === key}
                    onClick={() => setCategory(key)}
                  >
                    {key === ""
                      ? (locale === "ar" ? "الكل" : "All")
                      : (locale === "ar" ? categoryMeta[key].ar : categoryMeta[key].en)}
                  </button>
                ))}
              </div>
            </div>

            <DashboardMap
              parcels={data?.parcels ?? []}
              inspectRole={inspectRole}
              selectedId={selectedParcel}
              onSelect={setSelectedParcel}
            />
          </section>

          {/* Secondary Analytics Row */}
          <div className="dash-sub-grid">
            <section className="dash-card">
              <div className="dash-card-header">
                <h2>{locale === "ar" ? "توزيع استخدامات الأراضي" : "Land Use Breakdown"}</h2>
              </div>
              <div className="dash-bar-list">
                {landUses.slice(0, 6).map(u => (
                  <button
                    key={u.code}
                    type="button"
                    className="dash-bar-item dash-bar-button"
                    aria-pressed={landUse === String(u.code)}
                    onClick={() => setLandUse(prev => (prev === String(u.code) ? "" : String(u.code)))}
                  >
                    <div className="dash-bar-top">
                      <span>{u.label}</span>
                      <span className="technical" dir="ltr">
                        {u.count} · {Math.round(u.areaSqM).toLocaleString(locale)} m²
                      </span>
                    </div>
                    <div className="dash-bar-track">
                      <div className="dash-bar-fill-red" style={{ width: `${(u.count / maxLandUseCount) * 100}%` }} />
                    </div>
                  </button>
                ))}
                {!landUses.length && (
                  <p className="dash-empty-note">{locale === "ar" ? "لا توجد بيانات استخدامات متاحة." : "No land use breakdown available."}</p>
                )}
              </div>
            </section>

            <section className="dash-card">
              <div className="dash-card-header">
                <h2>{locale === "ar" ? "موقف التراخيص وأكبر المطورين" : "Licensing & Top Developers"}</h2>
              </div>
              <div className="dash-bar-list">
                {licenseStatuses.map(ls => (
                  <div key={ls.status} className="dash-bar-item">
                    <div className="dash-bar-top">
                      <span>{locale === "ar" ? ls.labelAr : ls.labelEn}</span>
                      <span className="technical" dir="ltr">{ls.count}</span>
                    </div>
                    <div className="dash-bar-track">
                      <div
                        className={ls.status === 1 ? "dash-bar-fill-emerald" : ls.status === 2 ? "dash-bar-fill-amber" : "dash-bar-fill-ink"}
                        style={{ width: `${(ls.count / maxLicenseCount) * 100}%` }}
                      />
                    </div>
                  </div>
                ))}
              </div>
              {topDevelopers.length > 0 && (
                <div className="dash-dev-section">
                  <div className="dash-subhead">{locale === "ar" ? "أكبر المطورين حسب المساحة" : "Top Developers by Area"}</div>
                  <div className="dash-bar-list">
                    {topDevelopers.slice(0, 4).map(dev => (
                      <div key={dev.developer} className="dash-bar-item">
                        <div className="dash-bar-top">
                          <span className="dash-truncate">{dev.developer}</span>
                          <span className="technical" dir="ltr">{dev.count} · {Math.round(dev.areaSqM).toLocaleString(locale)} m²</span>
                        </div>
                        <div className="dash-bar-track">
                          <div className="dash-bar-fill-red" style={{ width: `${(dev.areaSqM / maxDevArea) * 100}%` }} />
                        </div>
                      </div>
                    ))}
                  </div>
                </div>
              )}
            </section>
          </div>
        </div>

        <aside className="dash-analytics">
          {/* SVG Donut Chart */}
          <section className="dash-card">
            <div className="dash-card-header">
              <h2>{locale === "ar" ? "توزيع الأراضي حسب الفئة" : "Land Distribution by Category"}</h2>
            </div>
            <div className="dash-donut-wrap">
              <svg width="144" height="144" viewBox="0 0 144 144" aria-hidden="true">
                <circle cx="72" cy="72" r={radius} fill="none" stroke="var(--surface-elevated)" strokeWidth="18" />
                {categories.map(cat => {
                  const slice = (cat.count / totalCount) * circumference;
                  const dashArray = `${slice} ${circumference - slice}`;
                  const dashOffset = -offsetAcc;
                  offsetAcc += slice;
                  return (
                    <circle
                      key={cat.key}
                      cx="72"
                      cy="72"
                      r={radius}
                      fill="none"
                      stroke={categoryMeta[cat.key].color}
                      strokeWidth="18"
                      strokeDasharray={dashArray}
                      strokeDashoffset={dashOffset}
                      transform="rotate(-90 72 72)"
                    />
                  );
                })}
                <text x="72" y="68" textAnchor="middle" fill="var(--ink)" fontSize="20" fontWeight="800">
                  {(data?.totalParcels ?? 0).toLocaleString(locale)}
                </text>
                <text x="72" y="86" textAnchor="middle" fill="var(--muted)" fontSize="11">
                  {locale === "ar" ? "إجمالي القطع" : "Parcels"}
                </text>
              </svg>

              <div className="dash-donut-legend">
                {categories.map(cat => (
                  <div key={cat.key} className="dash-donut-row">
                    <span style={{ display: "inline-flex", alignItems: "center", gap: "7px" }}>
                      <span className="dash-legend-swatch" style={{ background: categoryMeta[cat.key].color }} />
                      {locale === "ar" ? categoryMeta[cat.key].ar : categoryMeta[cat.key].en}
                    </span>
                    <strong dir="ltr">{cat.percent}%</strong>
                  </div>
                ))}
              </div>
            </div>
          </section>

          {/* Districts Stacked Bar Chart */}
          <section className="dash-card">
            <div className="dash-card-header">
              <h2>{locale === "ar" ? "التوزيع حسب الأحياء" : "Parcels by District"}</h2>
            </div>
            <div className="dash-bar-list">
              {(data?.byDistrict ?? []).slice(0, 6).map(d => {
                const denom = Math.max(1, d.total);
                return (
                  <button
                    key={d.district}
                    type="button"
                    className="dash-bar-item dash-bar-button"
                    aria-pressed={district === d.district}
                    onClick={() => setDistrict(prev => (prev === d.district ? "" : d.district))}
                  >
                    <div className="dash-bar-top">
                      <span>{d.district}</span>
                      <span className="technical" dir="ltr">
                        {d.total} ({Math.round(d.areaSqM).toLocaleString(locale)} m²)
                      </span>
                    </div>
                    <div className="dash-bar-track">
                      <div className="dash-bar-fill-red" style={{ width: `${(d.transacted / denom) * 100}%` }} />
                      <div className="dash-bar-fill-ink" style={{ width: `${(d.untransacted / denom) * 100}%` }} />
                      <div className="dash-bar-fill-amber" style={{ width: `${(d.utility / denom) * 100}%` }} />
                    </div>
                  </button>
                );
              })}
            </div>
          </section>

          {/* Key Parcels Filtered List */}
          <section className="dash-card">
            <div className="dash-card-header">
              <h2>{locale === "ar" ? "القطع المطابقة للتصفية" : "Filtered Parcels"}</h2>
              <span className="record-state" dir="ltr">{data?.parcels.length ?? 0}</span>
            </div>
            <ul className="dash-parcel-list">
              {(data?.parcels ?? []).slice(0, 25).map(item => (
                <li
                  key={item.featureId}
                  className={"dash-parcel-row" + (selectedParcel === item.featureId ? " active" : "")}
                >
                  <button
                    type="button"
                    style={{ border: 0, background: "transparent", padding: 0, textAlign: "start", flex: 1 }}
                    onClick={() => setSelectedParcel(item.featureId)}
                  >
                    <strong dir="ltr">{item.label}</strong>
                    <div style={{ fontSize: "0.74rem", color: "var(--muted)" }}>
                      {item.district ?? "—"} · <span dir="ltr">{Math.round(item.areaSqM).toLocaleString(locale)} m²</span>
                    </div>
                    {item.developer && (
                      <div style={{ fontSize: "0.72rem", color: "var(--muted)" }}>{item.developer}</div>
                    )}
                  </button>
                  <Link
                    href={rolePath(inspectRole) + "?feature=" + item.featureId}
                    className="ui-button secondary"
                    style={{ minBlockSize: "30px", padding: "3px 9px", fontSize: "0.75rem" }}
                  >
                    {locale === "ar" ? "عرض" : "Open"}
                  </Link>
                </li>
              ))}
            </ul>
          </section>
        </aside>
      </div>
    </div>
  );
}
