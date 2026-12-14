"use client";

import dynamic from "next/dynamic";
import { useCallback, useEffect, useId, useState, type FormEvent } from "react";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { textDirection, type Profile } from "../lib/workspace";
import { WorkspaceLayout } from "../workspace-view";
import { officeCopy } from "./copy";
import { useOfficeRead } from "./data";
import ParcelFile, { type FileTab } from "./parcel-file";
import { OfficePager, OfficeValue, ReadNotice } from "./presentation";
import type { FeatureDetails, SearchPage, WorkspaceMapCatalog } from "./types";
import PlanningSourcesWorkbench from "../planning/sources-workbench";
import WorkTickets from "../work-tickets";
import { UUID } from "../review/model";

const OfficeMap = dynamic(() => import("./office-map"), { ssr: false });

export default function OfficeWorkbench({ role, catalog, profile, initialShare, initialFeature, initialTab, initialTicket }: {
  role: "office" | "planning" | "board";
  catalog: WorkspaceMapCatalog;
  profile: Profile;
  initialShare: number;
  initialFeature?: string;
  initialTab?: FileTab;
  initialTicket?: string;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const id = useId();
  const [input, setInput] = useState("");
  const [search, setSearch] = useState({ query: "", page: 1 });
  const [viewMode, setViewMode] = useState<"parcels" | "planning">("parcels");
  const [ticket, setTicket] = useState(initialTicket);
  const [panelFocus, setPanelFocus] = useState<{ target: "parcel" | "ticket" }>();
  const [selected, setSelected] = useState<string | null>(initialFeature ?? null);
  const [mapRevision, setMapRevision] = useState("");
  const [liveRefresh, setLiveRefresh] = useState(0);
  const [tab, setTab] = useState<FileTab>(initialTab ?? "attributes");
  const consoleParams = new URLSearchParams({
    page: String(search.page),
    pageSize: "15",
  });
  if (search.query) consoleParams.set("q", search.query);

  const queryPath = "features?" + consoleParams.toString();
  const results = useOfficeRead<SearchPage>(queryPath, String(liveRefresh) + ":" + mapRevision);
  const parcel = useOfficeRead<FeatureDetails>(selected ? "features/" + selected : null, mapRevision + ":" + liveRefresh);
  const can = (action: string) =>
    profile.grants.some(grant => grant.layerId === parcel.data?.layerId && grant.action === action);

  useEffect(() => {
    const onUpdate = () => setLiveRefresh(n => n + 1);
    window.addEventListener("acud:map-updated", onUpdate);
    return () => window.removeEventListener("acud:map-updated", onUpdate);
  }, []);

  const select = useCallback((featureId: string, nextTab?: FileTab) => {
    setSelected(prev => {
      if (featureId !== prev) {
        setTab(nextTab ?? "attributes");
        const url = new URL(location.href);
        url.searchParams.set("feature", featureId);
        if (nextTab) url.searchParams.set("tab", nextTab);
        else url.searchParams.delete("tab");
        history.replaceState(null, "", url);
      } else if (nextTab) {
        setTab(nextTab);
      }
      return featureId;
    });
  }, []);

  useEffect(() => {
    if (initialFeature) {
      setSelected(initialFeature);
      setTab(initialTab ?? "attributes");
      setPanelFocus({ target: "parcel" });
    }
  }, [initialFeature, initialTab]);

  useEffect(() => {
    setTicket(initialTicket);
    if (initialTicket) setPanelFocus({ target: "ticket" });
  }, [initialTicket]);

  useEffect(() => {
    const handler = (event: Event) => {
      const detail = (event as CustomEvent<{ featureId?: string; tab?: string }>).detail;
      if (detail?.featureId && UUID.test(detail.featureId)) {
        const nextTab = detail.tab === "documents" || detail.tab === "history" || detail.tab === "attributes"
          ? detail.tab : undefined;
        select(detail.featureId, nextTab);
        setViewMode("parcels");
        setPanelFocus({ target: "parcel" });
      }
    };
    window.addEventListener("acud:select-parcel", handler);
    return () => window.removeEventListener("acud:select-parcel", handler);
  }, [select]);

  useEffect(() => {
    const openTicket = (event: Event) => {
      const id = (event as CustomEvent<{ ticketId: string }>).detail?.ticketId;
      if (id && UUID.test(id)) { setTicket(id); setPanelFocus({ target: "ticket" }); }
    };
    window.addEventListener("acud:open-planning-ticket", openTicket);
    return () => window.removeEventListener("acud:open-planning-ticket", openTicket);
  }, []);

  function find(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const query = input.trim();
    if (query === search.query && search.page === 1) results.retry();
    else setSearch({ query, page: 1 });
  }

  const panel = (
    <div style={{ display: "grid", gap: "8px" }}>
      {role === "planning" && (
        <div className="office-tabs" role="tablist" style={{ marginInline: "12px", marginBlockStart: "10px", marginBlockEnd: 0 }}>
          <button
            type="button"
            role="tab"
            aria-selected={viewMode === "parcels"}
            onClick={() => setViewMode("parcels")}
          >
            {locale === "ar" ? "القطع والخريطة" : "Parcels & Directory"}
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={viewMode === "planning"}
            onClick={() => setViewMode("planning")}
          >
            {locale === "ar" ? "ملفات التخطيط (رفع شامل)" : "Planning Files & Upload"}
          </button>
        </div>
      )}
      {role === "planning" && ticket ? (
        <section data-workspace-focus="ticket"><WorkTickets profile={profile} selected={ticket} catalog={catalog} /></section>
      ) : role === "planning" && viewMode === "planning" ? (
        <div style={{ padding: "10px 14px" }}>
          <PlanningSourcesWorkbench profile={profile} compact />
        </div>
      ) : (
    <div className="office-panel">
      <section className="office-search">
        <form onSubmit={find} className="office-search-form">
          <label htmlFor={id + "-search"}>{labels.search}</label>
          <div className="office-search-field">
            <input
              id={id + "-search"}
              type="search"
              autoComplete="off"
              spellCheck={false}
              maxLength={100}
              placeholder={labels.searchHint}
              dir={textDirection(input)}
              value={input}
              onChange={event => {
                const val = event.target.value;
                setInput(val);
                if (!val.trim() && search.query) setSearch({ query: "", page: 1 });
              }}
            />
            <button
              type="submit"
              className="ui-button primary"
              aria-label={labels.searchSubmit}
              title={labels.searchSubmit}
            >
              <Icon name="search" size={16} />
            </button>
          </div>
        </form>
        <h2 className="search-results-heading">
          {search.query ? labels.results : labels.parcels}
          {results.data && <span className="technical"><bdi dir="ltr">{results.data.total}</bdi></span>}
        </h2>
        <ReadNotice {...results} labels={labels} />
        {results.data && (
          <div aria-live="polite">
            {!results.data.total && <p className="office-note">{labels.noResults}</p>}
            <ul className="office-results">
              {results.data.items.map(row => (
                <li key={row.featureId}>
                  <button
                    type="button"
                    onClick={() => select(row.featureId)}
                    aria-pressed={selected === row.featureId}
                  >
                    <strong><bdi dir="ltr">{row.label}</bdi></strong>
                    <span><OfficeValue value={row.district ?? row.project} /></span>
                  </button>
                </li>
              ))}
            </ul>
            <OfficePager
              page={search.page}
              canNext={search.page * 15 < results.data.total}
              labels={labels}
              change={page => setSearch(previous => ({ ...previous, page }))}
            />
          </div>
        )}
      </section>
      <section className="office-detail" data-workspace-focus="parcel">
        <h2>{labels.parcels}</h2>
        {!selected && <p className="office-note">{labels.selectParcel}</p>}
        <ReadNotice {...parcel} labels={labels} />
        {parcel.data && (
          <ParcelFile
            key={parcel.data.featureId}
            parcel={parcel.data}
            canExport={can("Export")}
            canUpload={role === "office" && can("UploadDocument")}
            canOpenDocuments={can("ReadSource") || can("View")}
            canRequestRemoval={role !== "office"}
            onRemovalRequested={() => parcel.retry()}
            tab={tab}
            onTab={setTab}
          />
        )}
      </section>
    </div>
      )}
    </div>
  );

  return (
    <WorkspaceLayout
      role={role}
      initialShare={initialShare}
      panelFocus={panelFocus}
      panel={panel}
      map={<OfficeMap catalog={catalog} selected={parcel.data} onSelect={select} onMapRevision={setMapRevision} />}
    />
  );
}
