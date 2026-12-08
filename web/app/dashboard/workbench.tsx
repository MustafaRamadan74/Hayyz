"use client";

import dynamic from "next/dynamic";
import Link from "next/link";
import { useState } from "react";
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

type DashboardSummary = {
  totalParcels: number;
  totalAreaSqM: number;
  categories: DashboardCategory[];
  byDistrict: DashboardDistrict[];
  byLandUse: DashboardLandUse[];
  parcels: DashboardParcelItem[];
};

const categoryMeta = {
  transacted: {
    en: "Transacted Lands",
    ar: "أراضي تم التصرف بها",
    subEn: "Active allocations, leases & contracts",
    subAr: "تخصيصات وعقود وحالات جارية",
    color: "#ef4444",
    icon: "layers" as const,
  },
  untransacted: {
    en: "Untransacted Lands",
    ar: "أراضي لم يتم التصرف بها",
    subEn: "Available / reserve inventory",
    subAr: "مخزون متاح وغير مخصص",
    color: "#64748b",
    icon: "box" as const,
  },
  utility: {
    en: "Service Utility Lands",
    ar: "أراضي الخدمات والمرافق",
    subEn: "Electrical kiosks, substations & public utilities",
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
  const [scopeId, setScopeId] = useState("");
  const [selectedParcel, setSelectedParcel] = useState<string | null>(null);

  const scopes = Array.from(
    new Map(profile.grants.map(g => [g.scopeId, g.scopeCode])).entries(),
  ).map(([id, code]) => ({ id, code }));

  const queryParams = new URLSearchParams();
  if (category) queryParams.set("category", category);
  if (scopeId) queryParams.set("scopeId", scopeId);
  const queryString = queryParams.toString();
  const { data, error, pending, retry } = useOfficeRead<DashboardSummary>(
    "dashboard/summary" + (queryString ? "?" + queryString : ""),
  );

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

  return (
    <div className="dash-page">
      <header className="dash-toolbar">
        <div className="dash-toolbar-title">
          <h1>{copy.dashboardTitle}</h1>
          <p>
            {locale === "ar"
              ? "تحليل محفظة الأراضي المصرح بها حسب التصرف والخدمات على الخريطة التفاعلية"
              : "Real-time portfolio breakdown across transacted, available reserve, and utility parcels"}
          </p>
        </div>
        <div className="dash-filters">
          <select
            aria-label={copy.scope}
            value={scopeId}
            onChange={e => {
              setScopeId(e.target.value);
              setSelectedParcel(null);
            }}
          >
            <option value="">{locale === "ar" ? "كل النطاقات المصرح بها" : "All authorized scopes"}</option>
            {scopes.map(s => (
              <option key={s.id} value={s.id}>
                {locale === "ar" ? "نطاق " : "Scope "}{s.code}
              </option>
            ))}
          </select>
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

      {/* 3 Clickable KPI Cards */}
      <section className="dash-kpis" aria-label={locale === "ar" ? "مؤشرات الأراضي" : "Land portfolio KPIs"}>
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
                  <small style={{ fontSize: "0.75rem", fontWeight: 550, color: "var(--muted)" }}>
                    {locale === "ar" ? "قطعة" : "parcels"}
                  </small>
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
      </section>

      {/* Main Split: Spatial Map + Charts & Parcels */}
      <div className="dash-main">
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
              {(data?.byDistrict ?? []).slice(0, 5).map(d => {
                const denom = Math.max(1, d.total);
                return (
                  <div key={d.district} className="dash-bar-item">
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
                  </div>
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
              {(data?.parcels ?? []).slice(0, 20).map(item => (
                <li key={item.featureId} className="dash-parcel-row">
                  <button
                    type="button"
                    style={{ border: 0, background: "transparent", padding: 0, textAlign: "start", flex: 1 }}
                    onClick={() => setSelectedParcel(item.featureId)}
                  >
                    <strong dir="ltr">{item.label}</strong>
                    <div style={{ fontSize: "0.74rem", color: "var(--muted)" }}>
                      {item.district ?? "—"} · <span dir="ltr">{item.areaSqM.toLocaleString(locale)} m²</span>
                    </div>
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
