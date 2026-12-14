"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { Icon } from "./icons";
import { PreferenceControls, usePreferences } from "./preferences";
import {
  canOpenDashboard,
  canUseAssistant,
  rolePath,
  workspaceRoles,
  type Profile,
  type WorkspaceRole,
  textDirection,
} from "./lib/workspace";
import { sessionPost } from "./lib/session-client";
import { importCopy } from "./imports/copy";
import { GlobalSearch } from "./global-search";
import { LiveNotificationsProvider, useLiveNotifications, type NotificationEntry } from "./live-notifications";

export function Brand({ href = "/" }: { href?: string }) {
  const { theme } = usePreferences();
  return (
    <Link href={href} className="ui-brand" aria-label="ACUD">
      <img
        className="ui-brand-logo"
        src={theme === "dark" ? "/acud-mark-dark.png" : "/acud-mark-light.png"}
        alt=""
        width={28}
        height={26}
      />

    </Link>
  );
}

function NotificationBell() {
  const { copy, locale } = usePreferences();
  const router = useRouter();
  const pathname = usePathname();
  const { notifications, unreadNotifications, markRead, markAllRead } = useLiveNotifications();
  const [open, setOpen] = useState(false);
  const anchorRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    function onPointerDown(e: MouseEvent) {
      if (anchorRef.current && !anchorRef.current.contains(e.target as Node)) setOpen(false);
    }
    document.addEventListener("mousedown", onPointerDown);
    return () => document.removeEventListener("mousedown", onPointerDown);
  }, []);

  function openEntry(entry: NotificationEntry) {
    setOpen(false);
    void markRead(entry).catch(() => {});
    const path = entry.targetPath ?? (entry.ticketId ? `/workspace/planning?ticket=${entry.ticketId}`
      : entry.featureId ? `/workspace/office?feature=${entry.featureId}&tab=documents` : null);
    if (!path || !/^\/workspace(?:\/|\?|$)/.test(path)) return;
    const target = new URL(path, location.origin);
    if (target.origin !== location.origin) return;
    if (target.pathname === pathname) {
      const requestId = target.searchParams.get("request");
      const featureId = target.searchParams.get("feature");
      const ticketId = target.searchParams.get("ticket");
      const userId = target.searchParams.get("user");
      const conversationId = target.searchParams.get("conversation");
      if (pathname === "/workspace/review" && requestId)
        window.dispatchEvent(new CustomEvent("acud:open-review-request", { detail: { requestId } }));
      if (pathname === "/workspace/office" && featureId)
        window.dispatchEvent(new CustomEvent("acud:select-parcel", { detail: { featureId, tab: target.searchParams.get("tab") } }));
      if (pathname === "/workspace/planning" && ticketId)
        window.dispatchEvent(new CustomEvent("acud:open-planning-ticket", { detail: { ticketId } }));
      if (pathname === "/workspace/messages" && (userId || conversationId))
        window.dispatchEvent(new CustomEvent("acud:open-chat-thread", { detail: { userId, conversationId } }));
    }
    router.push(target.pathname + target.search);
  }

  return (
    <div className="bell-anchor" ref={anchorRef}>
      <button
        type="button"
        className="icon-button"
        aria-label={copy.notifications}
        title={copy.notifications}
        aria-expanded={open}
        onClick={() => setOpen(v => !v)}
      >
        <Icon name="bell" size={18} />
        {unreadNotifications > 0 && (
          <span className="badge-dot" aria-label={`${unreadNotifications} unread`}>
            {unreadNotifications > 99 ? "99+" : unreadNotifications}
          </span>
        )}
      </button>
      {open && (
        <div className="bell-dropdown" role="dialog" aria-label={copy.notifications}>
          <div className="bell-header">
            <span>{copy.notifications} ({unreadNotifications})</span>
            {unreadNotifications > 0 && (
              <button type="button" className="bell-mark-all" onClick={() => void markAllRead()}>
                {copy.markAllRead}
              </button>
            )}
          </div>
          {notifications.length === 0 ? (
            <div className="bell-empty">{copy.noNotifications}</div>
          ) : (
            <ul className="bell-list">
              {notifications.map(entry => {
                const title = locale === "ar" ? entry.titleAr : entry.titleEn;
                const time = new Date(entry.happenedAt).toLocaleTimeString(locale === "ar" ? "ar-EG" : "en-US", {
                  hour: "2-digit",
                  minute: "2-digit",
                });
                return (
                  <li key={`${entry.kind}-${entry.eventId}`} className="bell-item">
                    <button
                      type="button"
                      className={"bell-item-btn" + (entry.readAt ? "" : " unread") + (entry.action === "review_rejected" ? " rejected" : "")}
                      onClick={() => void openEntry(entry)}
                    >
                      <span className="bell-item-title" dir={textDirection(title)}>{title}</span>
                      {!entry.readAt && <span className="bell-unread-dot" aria-hidden="true" />}
                      <span className="bell-item-meta">
                        <bdi dir={textDirection(entry.actorName)}>{entry.actorName}</bdi> · <span dir="ltr">{time}</span>
                      </span>
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
        </div>
      )}
    </div>
  );
}

function MessagesQuickButton() {
  const { copy } = usePreferences();
  const { unreadMessages } = useLiveNotifications();
  return (
    <Link href="/workspace/messages" className="icon-button" aria-label={copy.messages} title={copy.messages}>
      <Icon name="messages" size={18} />
      {unreadMessages > 0 && (
        <span className="badge-dot" aria-label={`${unreadMessages} unread`}>
          {unreadMessages > 99 ? "99+" : unreadMessages}
        </span>
      )}
    </Link>
  );
}

function PendingReviewsQuickButton() {
  const { copy } = usePreferences();
  const pathname = usePathname();
  const { pendingReviewCount } = useLiveNotifications();
  const label = `${copy.reviewQueue} (${pendingReviewCount})`;
  return (
    <Link
      href="/workspace/review?panel=queue"
      onClick={event => {
        if (pathname === "/workspace/review" && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey) {
          event.preventDefault();
          window.dispatchEvent(new Event("acud:open-review-queue"));
        }
      }}
      className="icon-button review-pending-badge"
      aria-label={label}
      title={label}
    >
      <Icon name="review" size={18} />
      {pendingReviewCount > 0 && (
        <span className="badge-dot badge-amber" aria-label={`${pendingReviewCount} pending`}>
          {pendingReviewCount > 99 ? "99+" : pendingReviewCount}
        </span>
      )}
    </Link>
  );
}

function ShellInner({ profile, roles, children }: {
  profile: Profile; roles: WorkspaceRole[]; children: ReactNode;
}) {
  const pathname = usePathname();
  const router = useRouter();
  const { copy, locale } = usePreferences();
  const { unreadMessages } = useLiveNotifications();
  const drawer = useRef<HTMLDialogElement>(null);
  const menu = useRef<HTMLButtonElement>(null);
  const mainRef = useRef<HTMLElement>(null);
  const [menuOpen, setMenuOpen] = useState(false);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState(false);

  useEffect(() => {
    window.scrollTo({ top: 0, behavior: "instant" as ScrollBehavior });
    if (mainRef.current) mainRef.current.scrollTop = 0;
  }, [pathname]);

  const navigationRoles: WorkspaceRole[] = roles.includes("review") && !roles.includes("editor")
    ? [...roles, "editor"] : roles;
  const role = navigationRoles.find(item => pathname === rolePath(item));
  const imports = importCopy(locale).archiveScope;
  const removals = locale === "ar" ? "الأرشيف وطلبات الحذف" : "Archive & removals";
  const planningFilesLabel = locale === "ar" ? "ملفات التخطيط" : "Planning Files";
  const canPlanningFiles = roles.includes("planning")
    || profile.grants.some(g => g.action === "UploadPlanningSource");
  const title = role
    ? copy[role]
    : pathname === "/workspace/dashboard"
      ? copy.dashboard
      : pathname === "/workspace/assistant"
        ? copy.assistant
        : pathname === "/account"
          ? copy.account
          : pathname === "/workspace/imports"
            ? imports
            : pathname === "/workspace/planning-files"
              ? planningFilesLabel
              : pathname === "/workspace/removals"
                ? removals
                : copy.messages;

  async function signOut() {
    if (!window.dispatchEvent(new Event("acud:leave-workspace", { cancelable: true }))) return;
    window.dispatchEvent(new Event("acud:signing-out"));
    setPending(true);
    setFailure(false);
    await new Promise(resolve => setTimeout(resolve, 120));
    try {
      const result = await sessionPost("auth/logout");
      if (result.ok || result.status === 401) {
        drawer.current?.close();
        router.replace("/sign-in");
        router.refresh();
      } else {
        setFailure(true);
      }
    } catch {
      setFailure(true);
    } finally {
      setPending(false);
    }
  }

  const closeMobile = (mobile: boolean) => (mobile ? () => drawer.current?.close() : undefined);

  const navigation = (mobile: boolean) => (
    <nav className="workspace-nav" aria-label={copy.workspace}>
      {canOpenDashboard(roles) && (
        <Link
          href="/workspace/dashboard"
          aria-current={pathname === "/workspace/dashboard" ? "page" : undefined}
          aria-label={copy.dashboard}
          title={copy.dashboard}
          onClick={closeMobile(mobile)}
        >
          <Icon name="dashboard" size={19} />
          <span className="nav-label">{copy.dashboard}</span>
        </Link>
      )}
      {navigationRoles.map(item => (
        <Link
          key={item}
          href={rolePath(item)}
          aria-current={item === role ? "page" : undefined}
          aria-label={copy[item]}
          title={copy[item]}
          onClick={closeMobile(mobile)}
        >
          <Icon name={item} size={19} />
          <span className="nav-label">{copy[item]}</span>
        </Link>
      ))}
      {roles.includes("editor") && (
        <Link
          href="/workspace/imports"
          aria-current={pathname === "/workspace/imports" ? "page" : undefined}
          aria-label={imports}
          title={imports}
          onClick={closeMobile(mobile)}
        >
          <Icon name="upload" size={19} />
          <span className="nav-label">{imports}</span>
        </Link>
      )}
      {canPlanningFiles && (
        <Link
          href="/workspace/planning-files"
          aria-current={pathname === "/workspace/planning-files" ? "page" : undefined}
          aria-label={planningFilesLabel}
          title={planningFilesLabel}
          onClick={closeMobile(mobile)}
        >
          <Icon name="upload" size={19} />
          <span className="nav-label">{planningFilesLabel}</span>
        </Link>
      )}
      {roles.includes("admin") && (
        <Link
          href="/workspace/removals"
          aria-current={pathname === "/workspace/removals" ? "page" : undefined}
          aria-label={removals}
          title={removals}
          onClick={closeMobile(mobile)}
        >
          <Icon name="archive" size={19} />
          <span className="nav-label">{removals}</span>
        </Link>
      )}
      {canUseAssistant(profile) && (
        <Link
          href="/workspace/assistant"
          aria-current={pathname === "/workspace/assistant" ? "page" : undefined}
          aria-label={copy.assistant}
          title={copy.assistant}
          onClick={closeMobile(mobile)}
        >
          <Icon name="assistant" size={19} />
          <span className="nav-label">{copy.assistant}</span>
        </Link>
      )}
      <Link
        href="/workspace/messages"
        aria-current={pathname === "/workspace/messages" ? "page" : undefined}
        aria-label={copy.messages}
        title={copy.messages}
        onClick={closeMobile(mobile)}
      >
        <Icon name="messages" size={19} />
        <span className="nav-label">{copy.messages}</span>
        {unreadMessages > 0 && (
          <span className="nav-badge">{unreadMessages > 99 ? "99+" : unreadMessages}</span>
        )}
      </Link>
      {mobile && (
        <Link
          href="/account"
          aria-current={pathname === "/account" ? "page" : undefined}
          aria-label={copy.account}
          title={copy.account}
          onClick={closeMobile(true)}
        >
          <Icon name="account" size={19} />
          <span className="nav-label">{copy.account}</span>
        </Link>
      )}
    </nav>
  );

  return (
    <div className="workspace-shell">
      <a className="skip-link" href="#workspace-content">{copy.skip}</a>
      <header className="workbar">
        <div className="workbar-start">
          <button
            className="icon-button small-nav-toggle"
            type="button"
            aria-label={copy.menu}
            ref={menu}
            aria-expanded={menuOpen}
            aria-controls="workspace-menu"
            onClick={() => {
              drawer.current?.showModal();
              setMenuOpen(true);
            }}
          >
            <Icon name="menu" size={19} />
          </button>
          <Brand href="/workspace" />
          <span className="workbar-location">{title}</span>
        </div>

        {roles.some(r => r !== "admin") && pathname !== "/workspace/assistant" ? <GlobalSearch roles={roles} /> : <div aria-hidden="true" />}

        <div className="workbar-end">
          <NotificationBell />
          {roles.includes("review") && <PendingReviewsQuickButton />}
          <MessagesQuickButton />
          <PreferenceControls />
          <Link className="account-link" href="/account" title={copy.account} aria-label={copy.account}>
            <span className="account-avatar" aria-hidden="true"><Icon name="account" size={16} /></span>
            <span className="account-link-meta">
              <bdi dir={textDirection(profile.userName)}>{profile.userName}</bdi>
              {profile.roles[0] && (
                <span className="account-link-role"><RoleName name={profile.roles[0]} /></span>
              )}
            </span>
          </Link>
          <button
            className="icon-button desktop-sign-out"
            type="button"
            aria-label={copy.signOut}
            title={copy.signOut}
            onClick={signOut}
            disabled={pending}
          >
            <Icon name="logout" size={18} />
          </button>
        </div>
      </header>
      <aside className="workspace-rail">{navigation(false)}</aside>
      <main ref={mainRef} id="workspace-content" className="workspace-content" tabIndex={-1}>
        {failure && !menuOpen && <p className="inline-status" role="alert">{copy.signOutError}</p>}
        {children}
      </main>
      <dialog
        id="workspace-menu"
        ref={drawer}
        className="mobile-drawer navigation-drawer"
        aria-label={copy.workspace}
        onClose={() => {
          setMenuOpen(false);
          menu.current?.focus();
        }}
        onClick={e => {
          if (e.target === e.currentTarget) drawer.current?.close();
        }}
      >
        <div className="dialog-surface" onClick={e => e.stopPropagation()}>
          <div className="drawer-heading">
            <Brand href="/workspace" />
            <button
              className="icon-button"
              type="button"
              aria-label={copy.close}
              onClick={() => drawer.current?.close()}
              autoFocus
            >
              <Icon name="close" size={18} />
            </button>
          </div>
          {navigation(true)}
          <button className="ui-button secondary" type="button" onClick={signOut} disabled={pending}>
            <Icon name="logout" size={18} />{copy.signOut}
          </button>
          {failure && menuOpen && <p className="inline-status" role="alert">{copy.signOutError}</p>}
        </div>
      </dialog>
    </div>
  );
}

export function WorkspaceShell({ profile, roles, children }: {
  profile: Profile; roles: WorkspaceRole[]; children: ReactNode;
}) {
  return (
    <LiveNotificationsProvider actorId={profile.id} hasReviewRole={roles.includes("review")}>
      <ShellInner profile={profile} roles={roles}>{children}</ShellInner>
    </LiveNotificationsProvider>
  );
}

export function RoleName({ name }: { name: string }) {
  const { copy } = usePreferences();
  const label = name === workspaceRoles.editor ? copy.editorRole
    : name === workspaceRoles.office ? copy.officeRole
      : name === workspaceRoles.review ? copy.reviewRole
        : name === workspaceRoles.admin ? copy.adminRole
          : name === workspaceRoles.planning ? copy.planningRole
            : name === workspaceRoles.board ? copy.boardRole : name;
  return <bdi dir={textDirection(label)}>{label}</bdi>;
}
