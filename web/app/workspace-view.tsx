"use client";

import dynamic from "next/dynamic";
import Link from "next/link";
import { useId, useRef, useState, type CSSProperties, type KeyboardEvent, type PointerEvent, type ReactNode } from "react";
import { useRouter } from "next/navigation";
import { usePreferences, savePreference } from "./preferences";
import { RoleName } from "./workspace-shell";
import { Icon } from "./icons";
import {
  clampShare, shareCookie, textDirection, type WorkspaceData, type WorkspaceRole,
} from "./lib/workspace";

const WorkspaceMap = dynamic(() => import("./workspace-map"), { ssr: false });
const titleKeys = { editor: "editorTitle", office: "officeTitle", review: "reviewTitle", admin: "adminTitle" } as const;

function Natural({ value }: { value: string }) {
  return <bdi dir={textDirection(value)}>{value}</bdi>;
}

function WorkspacePanel({ role, data }: { role: WorkspaceRole; data: WorkspaceData }) {
  const router = useRouter();
  const { copy, locale } = usePreferences();
  const { parcel, reviews, accounts, unavailable } = data;
  if (unavailable) return <div className="panel-empty" role="alert"><p>{copy.unavailable}</p>
    <button type="button" className="ui-button secondary" onClick={() => router.refresh()}>{copy.refresh}</button></div>;
  if (role === "admin") return <section className="pane-inner">
    <h2>{copy.registeredAccounts}</h2>
    {accounts.length ? <ul className="workspace-list">
      {accounts.map(account => <li key={account.id}>
        <div><strong><Natural value={account.userName} /></strong><span className="list-detail">
          {account.roles.map(name => <RoleName name={name} key={name} />)}
        </span></div>
        <span className={account.active ? "record-state active-state" : "record-state"}>{account.active ? copy.active : copy.inactive}</span>
      </li>)}
    </ul> : <p className="panel-empty" role="status">{copy.noAccounts}</p>}
  </section>;
  if (role === "review") return <section className="pane-inner">
    <h2>{copy.reviewQueue}</h2>
    {reviews.length ? <ul className="workspace-list">
      {reviews.map(row => <li key={row.requestId}>
        <div><strong className="technical"><bdi dir="ltr">{row.requestId.slice(0, 8)}</bdi></strong>
          <time className="list-detail" dateTime={row.createdAt}>{new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeZone: "Africa/Cairo" })
            .format(new Date(row.createdAt))}</time></div>
        <span className="record-state">{row.status === "approved" ? copy.approved
          : row.status === "rejected" ? copy.rejected : row.status === "submitted" ? copy.submitted : copy.draftStatus}</span>
      </li>)}
    </ul> : <p className="panel-empty" role="status">{copy.noReviews}</p>}
  </section>;

  return <section className="pane-inner">
    <h2>{copy.parcels}</h2>
    {parcel ? <>
      <div className="parcel-heading"><bdi dir="ltr">{parcel.label}</bdi><span className="technical"><bdi dir="ltr">EPSG:{parcel.srid}</bdi></span></div>
      <dl className="data-list">
        <div><dt>{copy.project}</dt><dd><Natural value={parcel.project ?? copy.emptyValue} /></dd></div>
        <div><dt>{copy.district}</dt><dd><Natural value={parcel.district ?? copy.emptyValue} /></dd></div>
        <div><dt>{copy.version}</dt><dd><bdi dir="ltr">{parcel.version}</bdi></dd></div>
      </dl>
    </> : <p className="panel-empty" role="status">{copy.noParcel}</p>}
  </section>;
}

export default function WorkspaceView({ role, data, initialShare }: {
  role: WorkspaceRole; data: WorkspaceData; initialShare: number;
}) {
  return <WorkspaceLayout role={role} initialShare={initialShare}
    map={<WorkspaceMap features={data.features} selected={data.parcel?.featureId} />}
    panel={<WorkspacePanel role={role} data={data} />} />;
}

export function WorkspaceLayout({ role, initialShare, map, panel }: {
  role: WorkspaceRole; initialShare: number; map: ReactNode; panel: ReactNode;
}) {
  const { copy, locale } = usePreferences();
  const [share, setShare] = useState(initialShare);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const split = useRef<HTMLDivElement>(null);
  const position = useRef(initialShare);
  const drag = useRef<{ start: number; share: number; width: number } | null>(null);
  const previous = useRef<number | null>(null);
  const drawer = useRef<HTMLDialogElement>(null);
  const toggle = useRef<HTMLButtonElement>(null);
  const direction = (role === "editor" ? 1 : -1) * (locale === "ar" ? -1 : 1);

  function setWidth(value: number, persist: boolean) {
    const next = clampShare(value);
    position.current = next;
    setShare(next);
    if (persist) savePreference(shareCookie(role), String(next));
  }

  function keyboardResize(event: KeyboardEvent<HTMLDivElement>) {
    const value = event.key === "Home" ? 25 : event.key === "End" ? 75
      : event.key === "ArrowLeft" ? position.current - direction * 5
        : event.key === "ArrowRight" ? position.current + direction * 5 : null;
    if (value === null) return;
    previous.current = null;
    event.preventDefault();
    setWidth(value, true);
  }

  function pointerStart(event: PointerEvent<HTMLDivElement>) {
    if (event.button !== 0 || !split.current) return;
    previous.current = null;
    drag.current = { start: event.clientX, share: position.current, width: split.current.clientWidth };
    event.currentTarget.setPointerCapture(event.pointerId);
  }

  function pointerMove(event: PointerEvent<HTMLDivElement>) {
    const origin = drag.current;
    if (origin && origin.width) setWidth(origin.share + direction * (event.clientX - origin.start) * 100 / origin.width, false);
  }

  function pointerEnd() {
    if (!drag.current) return;
    drag.current = null;
    setWidth(position.current, true);
  }

  function expandMap() {
    if (previous.current !== null) {
      const original = previous.current;
      previous.current = null;
      setWidth(original, false);
    } else {
      previous.current = position.current;
      setWidth(75, false);
    }
  }

  return <div className="role-view">
    <header className="role-heading">
      <h1>{copy[titleKeys[role]]}</h1>
      <div className="ui-actions">
        {role === "review" && <button className="ui-button secondary expand-map" type="button"
          aria-pressed={previous.current !== null} onClick={expandMap}><Icon name="fit" />{copy.largerMap}</button>}
        <button className="ui-button secondary show-details" type="button" ref={toggle} aria-controls="workspace-details"
          aria-expanded={drawerOpen} onClick={() => { drawer.current?.showModal(); setDrawerOpen(true); }}>
          <Icon name="panel" />{copy.details}
        </button>
      </div>
    </header>
    <div className={"workspace-split" + (role === "editor" ? " map-first" : "")} ref={split}
      style={{ "--share": share + "%" } as CSSProperties}>
      <div id="map-pane" className="map-pane">
        {map}
      </div>
      <div className="pane-divider" role="separator" tabIndex={0} aria-orientation="vertical"
        aria-label={copy.resize} aria-controls="map-pane" aria-valuemin={25} aria-valuemax={75} aria-valuenow={share}
        onKeyDown={keyboardResize} onPointerDown={pointerStart} onPointerMove={pointerMove}
        onPointerUp={pointerEnd} onPointerCancel={pointerEnd} onLostPointerCapture={pointerEnd} />
      <div className="detail-pane">{!drawerOpen && panel}</div>
    </div>
    <dialog id="workspace-details" ref={drawer} className="mobile-drawer" aria-labelledby="drawer-details-title"
      onClose={() => { setDrawerOpen(false); toggle.current?.focus(); }}>
      <div className="drawer-heading"><h2 id="drawer-details-title">{copy.details}</h2>
        <button className="icon-button" type="button" aria-label={copy.close} onClick={() => drawer.current?.close()} autoFocus>
          <Icon name="close" />
        </button>
      </div>
      {drawerOpen && panel}
    </dialog>
  </div>;
}

export function MessagesPanel() {
  const { copy } = usePreferences();
  return <section className="panel-page">
    <h1>{copy.messages}</h1>
    <p className="panel-empty" role="status">{copy.noMessages}</p>
    <Link href="/workspace" className="ui-button secondary">{copy.returnWorkspace}</Link>
  </section>;
}
