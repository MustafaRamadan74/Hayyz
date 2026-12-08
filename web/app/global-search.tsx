"use client";

import { useEffect, useRef, useState, type KeyboardEvent } from "react";
import { usePathname, useRouter } from "next/navigation";
import { Icon } from "./icons";
import { readOffice } from "./office/data";
import { primaryParcelRole, rolePath, textDirection, type WorkspaceRole } from "./lib/workspace";
import { usePreferences } from "./preferences";

type GlobalSearchItem = {
  featureId: string;
  layerId: string;
  label: string;
  district: string | null;
  project: string | null;
  scopeCode: string | null;
  businessId: string | null;
};

type GlobalSearchResponse = {
  total: number;
  items: GlobalSearchItem[];
};

export function GlobalSearch({ roles }: { roles: WorkspaceRole[] }) {
  const { copy, locale } = usePreferences();
  const pathname = usePathname();
  const router = useRouter();
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [results, setResults] = useState<GlobalSearchItem[]>([]);
  const [activeIndex, setActiveIndex] = useState(0);
  const [loading, setLoading] = useState(false);
  const inputRef = useRef<HTMLInputElement>(null);
  const containerRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    function onKeyDown(e: globalThis.KeyboardEvent) {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        inputRef.current?.focus();
        inputRef.current?.select();
        setOpen(true);
      } else if (e.key === "Escape") {
        setOpen(false);
      }
    }
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, []);

  useEffect(() => {
    function onPointerDown(e: MouseEvent) {
      if (containerRef.current && !containerRef.current.contains(e.target as Node)) {
        setOpen(false);
      }
    }
    document.addEventListener("mousedown", onPointerDown);
    return () => document.removeEventListener("mousedown", onPointerDown);
  }, []);

  useEffect(() => {
    const trimmed = query.trim();
    if (!trimmed) {
      setResults([]);
      setLoading(false);
      return;
    }
    const abort = new AbortController();
    setLoading(true);
    const timer = window.setTimeout(() => {
      void readOffice<GlobalSearchResponse>(
        "features/search?q=" + encodeURIComponent(trimmed) + "&limit=12",
        abort.signal,
      )
        .then(data => {
          if (abort.signal.aborted) return;
          setResults(data.items ?? []);
          setActiveIndex(0);
          setLoading(false);
        })
        .catch(() => {
          if (!abort.signal.aborted) {
            setResults([]);
            setLoading(false);
          }
        });
    }, 180);
    return () => {
      clearTimeout(timer);
      abort.abort();
    };
  }, [query]);

  function selectParcel(item: GlobalSearchItem) {
    setOpen(false);
    setQuery("");
    const parcelWorkbenches = ["/workspace/office", "/workspace/planning", "/workspace/board", "/workspace/editor"];
    if (parcelWorkbenches.some(path => pathname.startsWith(path))) {
      window.dispatchEvent(new CustomEvent("acud:select-parcel", { detail: { featureId: item.featureId, label: item.label } }));
      const url = new URL(location.href);
      url.searchParams.set("feature", item.featureId);
      history.replaceState(null, "", url);
      return;
    }
    const targetRole = primaryParcelRole(roles);
    router.push(rolePath(targetRole) + "?feature=" + item.featureId);
  }

  function handleKeyDown(e: KeyboardEvent<HTMLInputElement>) {
    if (!open || results.length === 0) return;
    if (e.key === "ArrowDown") {
      e.preventDefault();
      setActiveIndex(i => (i + 1) % results.length);
    } else if (e.key === "ArrowUp") {
      e.preventDefault();
      setActiveIndex(i => (i - 1 + results.length) % results.length);
    } else if (e.key === "Enter" && results[activeIndex]) {
      e.preventDefault();
      selectParcel(results[activeIndex]);
    }
  }

  return (
    <div className="global-search" ref={containerRef}>
      <div className="global-search-box">
        <Icon name="search" size={16} />
        <input
          ref={inputRef}
          type="search"
          aria-label={copy.globalSearch}
          placeholder={copy.globalSearch}
          value={query}
          dir={textDirection(query)}
          onFocus={() => setOpen(true)}
          onChange={e => {
            setQuery(e.target.value);
            setOpen(true);
          }}
          onKeyDown={handleKeyDown}
        />
        <kbd className="global-search-kbd" dir="ltr">Ctrl+K</kbd>
      </div>
      {open && query.trim().length > 0 && (
        <div className="global-search-results" role="listbox" aria-label={copy.globalSearch}>
          {loading && <div className="global-search-empty">{copy.loading}</div>}
          {!loading && results.length === 0 && (
            <div className="global-search-empty">{copy.noSearchResults}</div>
          )}
          {!loading && results.map((item, idx) => (
            <button
              key={item.featureId}
              type="button"
              role="option"
              aria-selected={idx === activeIndex}
              className="global-search-item"
              onMouseEnter={() => setActiveIndex(idx)}
              onClick={() => selectParcel(item)}
            >
              <div className="global-search-item-top">
                <bdi dir="ltr">{item.label}</bdi>
                {item.scopeCode && (
                  <span className="global-search-scope">
                    {locale === "ar" ? "نطاق " : "Scope "}{item.scopeCode}
                  </span>
                )}
              </div>
              <div className="global-search-item-sub">
                {item.businessId && <span className="technical">ID: {item.businessId}</span>}
                {item.district && <span>{item.district}</span>}
                {item.project && <span>{item.project}</span>}
                <span className="technical">{item.featureId.slice(0, 8)}</span>
              </div>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
