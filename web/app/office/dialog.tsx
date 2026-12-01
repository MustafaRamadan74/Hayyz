"use client";

import { useEffect, useId, useRef, type ReactNode } from "react";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { officeCopy } from "./copy";
import { textDirection } from "../lib/workspace";

export function OfficeDialog({ title, locked, onClose, children }: {
  title: string; locked?: boolean; onClose: () => void; children: ReactNode;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  const id = useId();
  const dialog = useRef<HTMLDialogElement>(null);
  useEffect(() => { if (dialog.current && !dialog.current.open) dialog.current.showModal(); }, []);
  return <dialog className="office-dialog" aria-labelledby={id} ref={dialog} onClose={onClose}
    onCancel={event => { if (locked) event.preventDefault(); }}>
    <header className="drawer-heading">
      <h2 id={id}><bdi dir={textDirection(title)}>{title}</bdi></h2>
      <button type="button" className="icon-button" aria-label={labels.close} disabled={locked}
        onClick={() => dialog.current?.close()}><Icon name="close" /></button>
    </header>
    {children}
  </dialog>;
}

export function FilePreview({ title, source, type, download, name, onClose }: {
  title: string; source: string; type: string; download: string; name?: string; onClose: () => void;
}) {
  const { locale } = usePreferences();
  const labels = officeCopy(locale);
  return <OfficeDialog title={title} onClose={onClose}>
    <div className="office-preview">
      {type.startsWith("image/") ? <img src={source} alt={title} /> : <iframe title={title} src={source} />}
    </div>
    <footer className="office-dialog-actions">
      <a className="ui-button secondary" href={source} target="_blank" rel="noopener">{labels.openTab}</a>
      <a className="ui-button primary" href={download} download={name ?? true}><Icon name="download" />{labels.download}</a>
    </footer>
  </OfficeDialog>;
}
