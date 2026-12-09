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

const OfficeMap = dynamic(() => import("./office-map"), { ssr: false });

export default function OfficeWorkbench({ role, catalog, profile, initialShare, initialFeature }: {
  role: "office" | "planning" | "board";
  catalog: WorkspaceMapCatalog;
  profile: Profile;
  initialShare: number;
  initialFeature?: string;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const id = useId();
  const [input, setInput] = useState("");
  const [search, setSearch] = useState({ query: "", page: 1 });
  const [scopeFilter, setScopeFilter] = useState("");
  const [selected, setSelected] = useState<string | null>(initialFeature ?? null);
  const [mapRevision, setMapRevision] = useState("");
  const [liveRefresh, setLiveRefresh] = useState(0);
  const [tab, setTab] = useState<FileTab>(() => {
    if (typeof window === "undefined") return "attributes";
    const t = new URLSearchParams(window.location.search).get("tab");
    return t === "documents" || t === "history" ? t : "attributes";
  });
  const isConsole = role === "office";
  const consoleParams = new URLSearchParams({
    page: String(search.page),
    pageSize: "15",
  });
  if (search.query) consoleParams.set("q", search.query);
  if (scopeFilter) consoleParams.set("scopeId", scopeFilter);

  const queryPath = isConsole
    ? "features?" + consoleParams.toString()
    : search.query
      ? "features/search?" + new URLSearchParams({ q: search.query, page: String(search.page), pageSize: "15" })
      : null;
  const results = useOfficeRead<SearchPage>(queryPath, String(liveRefresh) + ":" + mapRevision);
  const parcel = useOfficeRead<FeatureDetails>(selected ? "features/" + selected : null, mapRevision + ":" + liveRefresh);
  const can = (action: string) =>
    profile.grants.some(grant => grant.layerId === parcel.data?.layerId && grant.action === action);

  const scopes = Array.from(
    new Map(profile.grants.map(g => [g.scopeId, g.scopeCode])).entries(),
  ).map(([scopeId, code]) => ({ scopeId, code }));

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
    if (initialFeature) setSelected(initialFeature);
  }, [initialFeature]);

  useEffect(() => {
    const handler = (event: Event) => {
      const detail = (event as CustomEvent<{ featureId?: string; tab?: string }>).detail;
      if (detail?.featureId) {
        const nextTab = detail.tab === "documents" || detail.tab === "history" || detail.tab === "attributes"
          ? detail.tab : undefined;
        select(detail.featureId, nextTab);
      }
    };
    window.addEventListener("acud:select-parcel", handler);
    return () => window.removeEventListener("acud:select-parcel", handler);
  }, [select]);

  function find(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const query = input.trim();
    if (query === search.query && search.page === 1) results.retry();
    else setSearch({ query, page: 1 });
  }

  const panel = (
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
              onChange={event => setInput(event.target.value)}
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
        {search.query && (
          <h2 className="search-results-heading">
            {labels.results}
            {results.data && <span className="technical"><bdi dir="ltr">{results.data.total}</bdi></span>}
          </h2>
        )}
        <ReadNotice {...results} labels={labels} />
        {!search.query && <p className="office-note">{labels.searchStart}</p>}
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
      <section className="office-detail">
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
            canRequestRemoval={true}
            onRemovalRequested={() => parcel.retry()}
            tab={tab}
            onTab={setTab}
          />
        )}
      </section>
    </div>
  );

  if (isConsole) {
    return (
      <div className="office-console">
        <header className="office-console-header">
          <h1>{labels.consoleTitle}</h1>
          <div className="office-console-meta">
            {results.data && (
              <span className="record-state">
                <bdi dir="ltr">{results.data.total}</bdi> {labels.cp_parcel}
              </span>
            )}
            <button
              type="button"
              className="ui-button secondary"
              onClick={() => { results.retry(); parcel.retry(); }}
            >
              <Icon name="refresh" size={16} />{labels.refreshDirectory}
            </button>
          </div>
        </header>

        <div className="office-console-grid">
          <aside className="office-console-dir" aria-label={labels.consoleDirectory}>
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

            {scopes.length > 1 && (
              <div className="office-filter-row">
                <select
                  aria-label={labels.consoleDirectory}
                  value={scopeFilter}
                  onChange={e => {
                    setScopeFilter(e.target.value);
                    setSearch(prev => ({ ...prev, page: 1 }));
                  }}
                >
                  <option value="">{labels.allScopes}</option>
                  {scopes.map(s => (
                    <option key={s.scopeId} value={s.scopeId}>{s.code}</option>
                  ))}
                </select>
              </div>
            )}

            <ReadNotice {...results} labels={labels} />
            {results.data && (
              <div aria-live="polite">
                {!results.data.total && <p className="office-note">{labels.noResults}</p>}
                <ul className="office-directory-list">
                  {results.data.items.map(row => (
                    <li key={row.featureId}>
                      <button
                        type="button"
                        className="office-directory-btn"
                        onClick={() => select(row.featureId)}
                        aria-pressed={selected === row.featureId}
                      >
                        <div className="office-dir-top">
                          <strong><bdi dir="ltr">{row.label}</bdi></strong>
                          <span className="record-state active-state">
                            {row.scopeCode ? <bdi dir="ltr">{row.scopeCode}</bdi> : labels.activeStatus}
                          </span>
                        </div>
                        <div className="office-dir-sub">
                          <span><OfficeValue value={row.district ?? row.project} /></span>
                          {row.areaSqM != null && (
                            <bdi dir="ltr">{row.areaSqM.toLocaleString(locale)} m²</bdi>
                          )}
                        </div>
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
          </aside>

          <section className="office-console-detail" aria-label={labels.parcels}>
            {!selected && <p className="office-note">{labels.selectParcel}</p>}
            <ReadNotice {...parcel} labels={labels} />
            {parcel.data && (
              <ParcelFile
                key={parcel.data.featureId}
                parcel={parcel.data}
                canExport={can("Export")}
                canUpload={can("UploadDocument")}
                canOpenDocuments={can("ReadSource") || can("View")}
                canRequestRemoval={true}
                onRemovalRequested={() => parcel.retry()}
                tab={tab}
                onTab={setTab}
              />
            )}
          </section>
        </div>
      </div>
    );
  }

  return (
    <WorkspaceLayout
      role={role}
      initialShare={initialShare}
      panel={panel}
      map={<OfficeMap catalog={catalog} selected={parcel.data} onSelect={select} onMapRevision={setMapRevision} />}
    />
  );
}
