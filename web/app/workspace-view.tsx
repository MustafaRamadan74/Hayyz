"use client";

import { useEffect, useRef, useState, type CSSProperties, type KeyboardEvent, type PointerEvent, type ReactNode } from "react";
import { usePreferences, savePreference } from "./preferences";
import { Icon } from "./icons";
import {
  clampShare, shareCookie, type WorkspaceRole,
} from "./lib/workspace";

const titleKeys = {
  editor: "editorTitle", office: "officeTitle", review: "reviewTitle", admin: "adminTitle",
  planning: "planning", board: "board",
} as const;

export function WorkspaceLayout({ role, initialShare, map, panel, panelFocus }: {
  role: WorkspaceRole; initialShare: number; map: ReactNode; panel: ReactNode;
  panelFocus?: { target: "queue" | "request" | "parcel" | "ticket" };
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
  const view = useRef<HTMLDivElement>(null);
  const direction = (role === "editor" ? 1 : -1) * (locale === "ar" ? -1 : 1);

  useEffect(() => {
    if (!panelFocus) return;
    if (toggle.current?.offsetWidth && drawer.current && !drawer.current.open) {
      drawer.current.showModal();
      setDrawerOpen(true);
    }
  }, [panelFocus]);

  useEffect(() => {
    if (!panelFocus) return;
    const frame = requestAnimationFrame(() => {
      view.current?.querySelector(`[data-workspace-focus="${panelFocus.target}"]`)?.scrollIntoView({ block: "start" });
    });
    return () => cancelAnimationFrame(frame);
  }, [panelFocus, drawerOpen]);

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

  return <div className="role-view" ref={view}>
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
      onClose={() => { setDrawerOpen(false); toggle.current?.focus(); }}
      onClick={e => { if (e.target === e.currentTarget) drawer.current?.close(); }}>
      <div className="dialog-surface" onClick={e => e.stopPropagation()}>
        <div className="drawer-heading"><h2 id="drawer-details-title">{copy.details}</h2>
          <button className="icon-button" type="button" aria-label={copy.close} onClick={() => drawer.current?.close()} autoFocus>
            <Icon name="close" />
          </button>
        </div>
        {drawerOpen && panel}
      </div>
    </dialog>
  </div>;
}
