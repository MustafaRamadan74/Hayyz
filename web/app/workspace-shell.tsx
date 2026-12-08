"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { Icon } from "./icons";
import { PreferenceControls, usePreferences } from "./preferences";
import {
  canOpenDashboard,
  canUseAssistant,
  primaryParcelRole,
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
  return (
    <Link href={href} className="ui-brand">
      <span className="ui-mark"><Icon name="logo" size={18} /></span>
      <span dir="ltr">ACUD</span>
    </Link>
  );
}

function NotificationBell({ roles }: { roles: WorkspaceRole[] }) {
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

  async function openEntry(entry: NotificationEntry) {
    setOpen(false);
    await markRead(entry);
    if (entry.featureId) {
      const targetRole = primaryParcelRole(roles);
      const targetUrl = rolePath(targetRole) + "?feature=" + entry.featureId;
      if (pathname.startsWith(rolePath(targetRole))) {
        window.dispatchEvent(new CustomEvent("acud:select-parcel", { detail: { featureId: entry.featureId } }));
      } else {
        router.push(targetUrl);
      }
      return;
    }
    if (entry.targetPath && !entry.targetPath.startsWith("/workspace/work")) {
      router.push(entry.targetPath);
    }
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
                      className={"bell-item-btn" + (entry.readAt ? "" : " unread")}
                      onClick={() => void openEntry(entry)}
                    >
                      <span className="bell-item-title">{title}</span>
                      {!entry.readAt && <span className="bell-unread-dot" aria-hidden="true" />}
                      <span className="bell-item-meta">
                        <bdi>{entry.actorName}</bdi> · <span dir="ltr">{time}</span>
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
        <span className="badge-dot">{unreadMessages > 99 ? "99+" : unreadMessages}</span>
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
  const [menuOpen, setMenuOpen] = useState(false);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState(false);

  const role = roles.find(item => pathname === rolePath(item));
  const imports = importCopy(locale).archiveScope;
  const removals = locale === "ar" ? "الأرشيف والتخزين" : "Archive and storage";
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
      {roles.map(item => (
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
      {(roles.includes("editor") || roles.includes("review")) && (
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
      {canUseAssistant(roles) && (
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

        <GlobalSearch roles={roles} />

        <div className="workbar-end">
          <NotificationBell roles={roles} />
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
      <main id="workspace-content" className="workspace-content" tabIndex={-1}>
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
      >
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
      </dialog>
    </div>
  );
}

export function WorkspaceShell({ profile, roles, children }: {
  profile: Profile; roles: WorkspaceRole[]; children: ReactNode;
}) {
  return (
    <LiveNotificationsProvider actorId={profile.id}>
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
