"use client";

import { useEffect, type ReactNode } from "react";
import { toast } from "sonner";
import "./construction-lock.css";

const notice = "This section is currently under construction and being updated.";

function announceLock() {
  toast.info(notice, { id: "workspace-under-construction", position: "bottom-center" });
}

export default function ConstructionLock({ children, enabled }: { children: ReactNode; enabled: boolean }) {
  useEffect(() => {
    if (enabled) announceLock();
  }, [enabled]);

  if (!enabled) return children;

  return <div className="construction-lock">
    <div inert data-locked-workspace>{children}</div>
    <button type="button" className="construction-lock-overlay" aria-label={notice}
      onContextMenu={event => { event.preventDefault(); announceLock(); }}
      onClick={announceLock} />
    <span className="construction-lock-status" role="status" lang="en" dir="ltr">{notice}</span>
  </div>;
}
