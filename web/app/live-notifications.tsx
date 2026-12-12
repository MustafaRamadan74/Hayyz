"use client";

import { HttpTransportType, HubConnectionBuilder, HubConnectionState, LogLevel } from "@microsoft/signalr";
import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from "react";
import { toast } from "sonner";
import { readOffice } from "./office/data";
import { sessionPost } from "./lib/session-client";
import { usePreferences } from "./preferences";

export type NotificationEntry = {
  eventId: number;
  kind: "ticket" | "activity";
  ticketId: string | null;
  action: string;
  actorName: string;
  titleEn: string;
  titleAr: string;
  targetPath: string | null;
  featureId: string | null;
  happenedAt: string;
  readAt: string | null;
};

type ThreadUnread = {
  conversationId: string;
  userId: string;
  userName: string;
  unread: number;
  latest: string | null;
};

type ActivityPush = {
  action: string;
  actorName: string;
  titleEn: string;
  titleAr: string;
  targetPath?: string | null;
  featureId?: string | null;
};

type ReviewCount = { count: number };

type NotificationsContextValue = {
  notifications: NotificationEntry[];
  unreadNotifications: number;
  unreadMessages: number;
  pendingReviewCount: number;
  markRead: (entry: NotificationEntry) => Promise<void>;
  markAllRead: () => Promise<void>;
  refreshAll: () => void;
};

const NotificationsContext = createContext<NotificationsContextValue | null>(null);

export function useLiveNotifications() {
  const ctx = useContext(NotificationsContext);
  if (!ctx) {
    return {
      notifications: [] as NotificationEntry[],
      unreadNotifications: 0,
      unreadMessages: 0,
      pendingReviewCount: 0,
      markRead: async () => {},
      markAllRead: async () => {},
      refreshAll: () => {},
    };
  }
  return ctx;
}

export function LiveNotificationsProvider({
  children,
  actorId,
  hasReviewRole = false,
}: {
  children: ReactNode;
  actorId: string;
  hasReviewRole?: boolean;
}) {
  const { locale } = usePreferences();
  const [notifications, setNotifications] = useState<NotificationEntry[]>([]);
  const [unreadThreads, setUnreadThreads] = useState<ThreadUnread[]>([]);
  const [dismissedThreads, setDismissedThreads] = useState<Set<string>>(() => new Set());
  const [unreadMessages, setUnreadMessages] = useState(0);
  const [pendingReviewCount, setPendingReviewCount] = useState(0);
  const [tick, setTick] = useState(0);
  const lastUnreadRef = useRef<number | null>(null);
  const localeRef = useRef(locale);
  localeRef.current = locale;

  const refreshAll = useCallback(() => setTick(n => n + 1), []);

  const syncChatInbox = useCallback(async (signal?: AbortSignal) => {
    try {
      const rows = await readOffice<ThreadUnread[]>("chat/inbox", signal);
      if (signal?.aborted) return;
      const activeUnread = rows.filter(r => Number(r.unread || 0) > 0);
      setUnreadThreads(activeUnread);
      const total = activeUnread.reduce((sum, item) => sum + Number(item.unread || 0), 0);
      if (lastUnreadRef.current !== null && total > lastUnreadRef.current && !location.pathname.startsWith("/workspace/messages")) {
        const sender = activeUnread[0]?.userName;
        toast.info(
          localeRef.current === "ar"
            ? `رسالة جديدة غير مقروءة${sender ? ` من ${sender}` : ""}`
            : `New unread message${sender ? ` from ${sender}` : ""}`,
        );
      }
      lastUnreadRef.current = total;
      setUnreadMessages(total);
    } catch { /* ignore transient polling failures */ }
  }, []);

  const syncNotifications = useCallback(async (signal?: AbortSignal) => {
    try {
      const rows = await readOffice<NotificationEntry[]>("work/notifications", signal);
      if (!signal?.aborted) setNotifications(rows);
    } catch { /* ignore */ }
  }, []);

  const syncPendingReviews = useCallback(async (signal?: AbortSignal) => {
    if (!hasReviewRole) return;
    try {
      const data = await readOffice<ReviewCount>("review/requests/pending-count", signal);
      if (!signal?.aborted && typeof data?.count === "number") {
        setPendingReviewCount(data.count);
      }
    } catch { /* ignore */ }
  }, [hasReviewRole]);

  useEffect(() => {
    const onChat = () => {
      void syncChatInbox();
      void syncNotifications();
      setTick(n => n + 1);
    };
    const onWork = () => {
      void syncNotifications();
      void syncPendingReviews();
      setTick(n => n + 1);
    };
    window.addEventListener("acud:chat-updated", onChat);
    window.addEventListener("acud:work-updated", onWork);
    return () => {
      window.removeEventListener("acud:chat-updated", onChat);
      window.removeEventListener("acud:work-updated", onWork);
    };
  }, [syncChatInbox, syncNotifications, syncPendingReviews]);

  useEffect(() => {
    const abort = new AbortController();
    void syncNotifications(abort.signal);
    void syncChatInbox(abort.signal);
    void syncPendingReviews(abort.signal);
    return () => abort.abort();
  }, [tick, actorId, syncNotifications, syncChatInbox, syncPendingReviews]);

  useEffect(() => {
    let closed = false;
    let workHub: ReturnType<HubConnectionBuilder["build"]> | undefined;
    let chatHub: ReturnType<HubConnectionBuilder["build"]> | undefined;
    let starting = false;

    async function connectHubs() {
      if (starting || closed || !navigator.onLine) return;
      starting = true;
      try {
        const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store" });
        if (!csrf.ok || closed) return;
        const { token } = await csrf.json();
        if (closed) return;

        if (!workHub || workHub.state === HubConnectionState.Disconnected) {
          workHub = new HubConnectionBuilder()
            .withUrl("/api/v1/work/live", {
              transport: HttpTransportType.LongPolling,
              headers: { "X-CSRF-Token": token },
            })
            .configureLogging(LogLevel.None)
            .withAutomaticReconnect()
            .build();
          workHub.on("Changed", () => {
            if (closed) return;
            setTick(n => n + 1);
            window.dispatchEvent(new CustomEvent("acud:map-updated"));
            toast.info(localeRef.current === "ar" ? "تحديث جديد في مهام العمل" : "New work queue update");
          });
          workHub.on("MapUpdated", (payload?: { scopeId?: string | null; layerId?: string | null; featureId?: string | null }) => {
            if (closed) return;
            setTick(n => n + 1);
            window.dispatchEvent(new CustomEvent("acud:map-updated", { detail: payload ?? {} }));
          });
          workHub.on("Activity", (payload: ActivityPush) => {
            if (closed) return;
            setTick(n => n + 1);
            if (payload.action === "review_approved" || payload.action === "removal_approved") {
              window.dispatchEvent(new CustomEvent("acud:map-updated", { detail: payload }));
            }
            const message = localeRef.current === "ar" ? payload.titleAr : payload.titleEn;
            const label = payload.actorName ? `${payload.actorName}: ${message}` : message;
            if (payload.action === "review_rejected") toast.error(label);
            else if (payload.action === "review_approved") toast.success(label);
            else toast.info(label);
          });
          await workHub.start().catch(() => {});
        }

        if (!chatHub || chatHub.state === HubConnectionState.Disconnected) {
          chatHub = new HubConnectionBuilder()
            .withUrl("/api/v1/chat/live", {
              transport: HttpTransportType.LongPolling,
              headers: { "X-CSRF-Token": token },
            })
            .configureLogging(LogLevel.None)
            .withAutomaticReconnect()
            .build();
          chatHub.on("Changed", () => {
            if (closed) return;
            void syncChatInbox();
            void syncNotifications();
            setTick(n => n + 1);
          });
          await chatHub.start().catch(() => {});
        }
      } finally {
        starting = false;
      }
    }

    void connectHubs();
    const stopOnSignOut = () => {
      closed = true;
      void workHub?.stop();
      void chatHub?.stop();
    };
    window.addEventListener("acud:signing-out", stopOnSignOut);
    const timer = window.setInterval(() => {
      if (navigator.onLine && !closed) {
        setTick(n => n + 1);
        void connectHubs();
      }
    }, 15000);

    return () => {
      closed = true;
      window.removeEventListener("acud:signing-out", stopOnSignOut);
      clearInterval(timer);
      void workHub?.stop();
      void chatHub?.stop();
    };
  }, [actorId, syncChatInbox, syncNotifications]);

  const markRead = useCallback(async (entry: NotificationEntry) => {
    if (entry.readAt) return;
    if (entry.eventId < 0) {
      setDismissedThreads(prev => new Set(prev).add(entry.targetPath ?? String(entry.eventId)));
      return;
    }
    setNotifications(prev =>
      prev.map(item =>
        item.eventId === entry.eventId && item.kind === entry.kind
          ? { ...item, readAt: new Date().toISOString() }
          : item,
      ),
    );
    await sessionPost(`work/notifications/${entry.eventId}/read?kind=${entry.kind}`);
  }, []);

  const markAllRead = useCallback(async () => {
    const now = new Date().toISOString();
    setNotifications(prev => prev.map(item => ({ ...item, readAt: item.readAt ?? now })));
    setDismissedThreads(prev => {
      const next = new Set(prev);
      unreadThreads.forEach(t => next.add(`/workspace/messages?user=${t.userId}`));
      return next;
    });
    await sessionPost("work/notifications/read-all");
  }, [unreadThreads]);

  const syntheticChatEntries: NotificationEntry[] = unreadThreads
    .filter(thread => !notifications.some(n =>
      !n.readAt && n.action === "direct_message" && (n.targetPath?.includes(thread.userId) || n.actorName === thread.userName)))
    .map((thread, idx) => {
      const targetPath = `/workspace/messages?user=${thread.userId}`;
      return {
        eventId: -(idx + 1),
        kind: "activity",
        ticketId: null,
        action: "direct_message",
        actorName: thread.userName,
        titleEn: `New message from ${thread.userName} (${thread.unread} unread)`,
        titleAr: `رسالة جديدة غير مقروءة من ${thread.userName} (${thread.unread})`,
        targetPath,
        featureId: null,
        happenedAt: thread.latest ?? new Date().toISOString(),
        readAt: dismissedThreads.has(targetPath) ? new Date().toISOString() : null,
      };
    });

  const mergedNotifications = [...syntheticChatEntries, ...notifications].sort(
    (first, second) => Date.parse(second.happenedAt) - Date.parse(first.happenedAt),
  );
  const unreadNotifications = mergedNotifications.filter(item => !item.readAt).length;

  return (
    <NotificationsContext.Provider
      value={{
        notifications: mergedNotifications,
        unreadNotifications,
        unreadMessages,
        pendingReviewCount,
        markRead,
        markAllRead,
        refreshAll,
      }}
    >
      {children}
    </NotificationsContext.Provider>
  );
}
