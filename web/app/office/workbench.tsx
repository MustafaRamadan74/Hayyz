"use client";

import dynamic from "next/dynamic";
import { useCallback, useId, useState, type FormEvent } from "react";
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

export default function OfficeWorkbench({ role, catalog, profile, initialShare }: {
  role: "office" | "planning" | "board"; catalog: WorkspaceMapCatalog; profile: Profile; initialShare: number;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const id = useId();
  const [input, setInput] = useState("");
  const [search, setSearch] = useState({ query: "", page: 1 });
  const [selected, setSelected] = useState<string | null>(null);
  const [mapRevision, setMapRevision] = useState("");
  const [tab, setTab] = useState<FileTab>("attributes");
  const queryPath = search.query ? "features/search?" + new URLSearchParams({
    q: search.query, page: String(search.page), pageSize: "15",
  }) : null;
  const results = useOfficeRead<SearchPage>(queryPath);
  const parcel = useOfficeRead<FeatureDetails>(selected ? "features/" + selected : null, mapRevision);
  const can = (action: string) =>
    profile.grants.some(grant => grant.layerId === parcel.data?.layerId && grant.action === action);

  const select = useCallback((featureId: string) => {
    if (featureId !== selected) {
      setSelected(featureId);
      setTab("attributes");
    }
  }, [selected]);

  function find(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const query = input.trim();
    if (query === search.query && search.page === 1) results.retry();
    else setSearch({ query, page: 1 });
  }

  const panel = <div className="office-panel">
    <section className="office-search">
      <form onSubmit={find} className="office-search-form">
        <label htmlFor={id + "-search"}>{labels.search}</label>
        <div className="office-search-field">
          <input id={id + "-search"} type="search" autoComplete="off" spellCheck={false} maxLength={100}
            placeholder={labels.searchHint} dir={textDirection(input)} value={input} onChange={event => setInput(event.target.value)} />
          <button type="submit" className="ui-button primary" aria-label={labels.searchSubmit} title={labels.searchSubmit}><Icon name="search" /></button>
        </div>
      </form>
      {search.query && <h2 className="search-results-heading">{labels.results}
        {results.data && <span className="technical"><bdi dir="ltr">{results.data.total}</bdi></span>}</h2>}
      <ReadNotice {...results} labels={labels} />
      {!search.query && <p className="office-note">{labels.searchStart}</p>}
      {results.data && <div aria-live="polite">
        {!results.data.total && <p className="office-note">{labels.noResults}</p>}
        <ul className="office-results">
          {results.data.items.map(row => <li key={row.featureId}>
            <button type="button" onClick={() => select(row.featureId)} aria-pressed={selected === row.featureId}>
              <strong><bdi dir="ltr">{row.label}</bdi></strong>
              <span><OfficeValue value={row.district ?? row.project} /></span>
            </button>
          </li>)}
        </ul>
        <OfficePager page={search.page} canNext={search.page * 15 < results.data.total} labels={labels}
          change={page => setSearch(previous => ({ ...previous, page }))} />
      </div>}
    </section>
    <section className="office-detail">
      <h2>{labels.parcels}</h2>
      {!selected && <p className="office-note">{labels.selectParcel}</p>}
      <ReadNotice {...parcel} labels={labels} />
      {parcel.data && <ParcelFile key={parcel.data.featureId} parcel={parcel.data}
        canExport={can("Export")} canUpload={role === "office" && can("UploadDocument")}
        canOpenDocuments={role === "office" || can("ReadSource")} tab={tab} onTab={setTab} />}
    </section>
  </div>;

  return <WorkspaceLayout role={role} initialShare={initialShare} panel={panel}
    map={<OfficeMap catalog={catalog} selected={parcel.data} onSelect={select} onMapRevision={setMapRevision} />} />;
}
