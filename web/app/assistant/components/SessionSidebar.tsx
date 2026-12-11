"use client";

import { useState } from "react";
import { toast } from "sonner";
import { Icon } from "../../icons";
import type { SessionSummaryDto } from "../types";
import { apiJson } from "./api";

type TimeBucket = "pinned" | "today" | "week" | "older";

function classifyBucket(s: SessionSummaryDto): TimeBucket {
  if (s.isPinned) return "pinned";
  const updated = new Date(s.updatedAt).getTime();
  const now = Date.now();
  const dayMs = 24 * 60 * 60 * 1000;
  if (now - updated < dayMs) return "today";
  if (now - updated < 7 * dayMs) return "week";
  return "older";
}

export default function SessionSidebar({
  locale,
  sessions,
  activeSessionId,
  searchQuery,
  loading,
  onSearchChange,
  onSelectSession,
  onNewSession,
  onRefresh,
  open,
  onCloseMobile,
}: {
  locale: "ar" | "en";
  sessions: SessionSummaryDto[];
  activeSessionId: string | null;
  searchQuery: string;
  loading: boolean;
  onSearchChange: (q: string) => void;
  onSelectSession: (sessionId: string) => void;
  onNewSession: () => void;
  onRefresh: () => void;
  open: boolean;
  onCloseMobile?: () => void;
}) {
  const ar = locale === "ar";
  const [editingId, setEditingId] = useState<string | null>(null);
  const [editTitle, setEditTitle] = useState("");
  const [busyId, setBusyId] = useState<string | null>(null);

  const filtered = sessions.filter(s => !s.isArchived);
  const buckets: { key: TimeBucket; label: string; items: SessionSummaryDto[] }[] = [
    { key: "pinned", label: ar ? "الجلسات المثبتة" : "Pinned", items: [] },
    { key: "today", label: ar ? "اليوم" : "Today", items: [] },
    { key: "week", label: ar ? "آخر 7 أيام" : "Last 7 Days", items: [] },
    { key: "older", label: ar ? "أقدم" : "Older", items: [] },
  ];
  for (const s of filtered) {
    const b = classifyBucket(s);
    buckets.find(x => x.key === b)?.items.push(s);
  }

  async function saveRename(sessionId: string) {
    const trimmed = editTitle.trim();
    setEditingId(null);
    if (!trimmed) return;
    setBusyId(sessionId);
    try {
      await apiJson(`assistant/sessions/${sessionId}`, {
        method: "PATCH",
        body: { title: trimmed },
      });
      onRefresh();
    } catch {
      toast.error(ar ? "تعذر إعادة تسمية الجلسة." : "Failed to rename session.");
    } finally {
      setBusyId(null);
    }
  }

  async function togglePin(s: SessionSummaryDto) {
    setBusyId(s.sessionId);
    try {
      await apiJson(`assistant/sessions/${s.sessionId}`, {
        method: "PATCH",
        body: { isPinned: !s.isPinned },
      });
      onRefresh();
    } catch {
      toast.error(ar ? "تعذر تحديث التثبيت." : "Could not update pin state.");
    } finally {
      setBusyId(null);
    }
  }

  async function archiveSession(s: SessionSummaryDto) {
    setBusyId(s.sessionId);
    try {
      await apiJson(`assistant/sessions/${s.sessionId}`, {
        method: "PATCH",
        body: { isArchived: true },
      });
      onRefresh();
      toast.success(ar ? `تم أرشفة «${s.title}»` : `Archived "${s.title}"`, {
        action: {
          label: ar ? "تراجع" : "Undo",
          onClick: () => {
            void apiJson(`assistant/sessions/${s.sessionId}`, {
              method: "PATCH",
              body: { isArchived: false },
            }).then(() => onRefresh());
          },
        },
      });
    } catch {
      toast.error(ar ? "تعذر أرشفة الجلسة." : "Failed to archive session.");
    } finally {
      setBusyId(null);
    }
  }

  return (
    <aside className={`ai-sessions ${open ? "is-open" : ""}`} inert={!open} aria-label={ar ? "سجل المحادثات" : "Chat sessions"}>
      <div className="ai-sessions-head">
        <button type="button" className="ui-button primary ai-new-btn" onClick={() => { onNewSession(); onCloseMobile?.(); }}>
          <Icon name="plus" size={16} />
          {ar ? "جلسة تحليل جديدة" : "New Session"}
        </button>
        {onCloseMobile && (
          <button type="button" className="icon-button ai-mobile-close" onClick={onCloseMobile} aria-label={ar ? "إغلاق" : "Close"}>
            <Icon name="close" size={16} />
          </button>
        )}
      </div>

      <div className="ai-sessions-search">
        <Icon name="search" size={14} />
        <input
          type="search"
          value={searchQuery}
          onChange={e => onSearchChange(e.target.value)}
          placeholder={ar ? "ابحث في الجلسات…" : "Search sessions…"}
          aria-label={ar ? "ابحث في الجلسات" : "Search sessions"}
        />
      </div>

      <div className="ai-session-list">
        {loading && filtered.length === 0 && (
          <p className="ai-sessions-empty">{ar ? "جارٍ تحميل الجلسات…" : "Loading sessions…"}</p>
        )}
        {!loading && filtered.length === 0 && (
          <p className="ai-sessions-empty">{ar ? "لا توجد جلسات محفوظة بعد." : "No saved sessions yet."}</p>
        )}
        {buckets.map(group =>
          group.items.length > 0 ? (
            <div key={group.key} className="ai-session-bucket">
              <div className="ai-bucket-label">{group.label}</div>
              {group.items.map(s => {
                const active = s.sessionId === activeSessionId;
                const isEditing = editingId === s.sessionId;
                return (
                  <div key={s.sessionId} className={`ai-session-row ${active ? "is-active" : ""}`}>
                    {isEditing ? (
                      <input
                        className="ai-session-rename-input"
                        autoFocus
                        value={editTitle}
                        onChange={e => setEditTitle(e.target.value)}
                        onKeyDown={e => {
                          if (e.key === "Enter") void saveRename(s.sessionId);
                          if (e.key === "Escape") setEditingId(null);
                        }}
                        onBlur={() => void saveRename(s.sessionId)}
                      />
                    ) : (
                      <button
                        type="button"
                        className="ai-session-item"
                        onClick={() => {
                          onSelectSession(s.sessionId);
                          onCloseMobile?.();
                        }}
                        onDoubleClick={() => {
                          setEditingId(s.sessionId);
                          setEditTitle(s.title);
                        }}
                      >
                        <Icon name={s.isPinned ? "pin" : "messages"} size={14} />
                        <span className="ai-session-item-meta">
                          <strong>{s.title}</strong>
                          <small>{s.messageCount} {ar ? "رسالة" : "msgs"}</small>
                        </span>
                      </button>
                    )}

                    {!isEditing && (
                      <div className="ai-session-row-actions">
                        <button
                          type="button"
                          title={ar ? "إعادة تسمية" : "Rename"}
                          disabled={busyId === s.sessionId}
                          onClick={e => {
                            e.stopPropagation();
                            setEditingId(s.sessionId);
                            setEditTitle(s.title);
                          }}
                        >
                          <Icon name="edit" size={12} />
                        </button>
                        <button
                          type="button"
                          title={s.isPinned ? (ar ? "إلغاء التثبيت" : "Unpin") : (ar ? "تثبيت" : "Pin")}
                          className={s.isPinned ? "is-pinned" : ""}
                          disabled={busyId === s.sessionId}
                          onClick={e => {
                            e.stopPropagation();
                            void togglePin(s);
                          }}
                        >
                          <Icon name="pin" size={12} />
                        </button>
                        <button
                          type="button"
                          title={ar ? "أرشفة" : "Archive"}
                          disabled={busyId === s.sessionId}
                          onClick={e => {
                            e.stopPropagation();
                            void archiveSession(s);
                          }}
                        >
                          <Icon name="trash" size={12} />
                        </button>
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          ) : null,
        )}
      </div>
    </aside>
  );
}
