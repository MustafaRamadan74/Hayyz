"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useRef, useState, type ReactNode } from "react";
import { Icon } from "./icons";
import { PreferenceControls, usePreferences } from "./preferences";
import { rolePath, workspaceRoles, type Profile, type WorkspaceRole, textDirection } from "./lib/workspace";
import { sessionPost } from "./lib/session-client";
import { importCopy } from "./imports/copy";

export function Brand({ href = "/" }: { href?: string }) {
  return <Link href={href} className="ui-brand">
    <span className="ui-mark"><Icon name="logo" /></span>
    <span dir="ltr">ACUD</span>
  </Link>;
}

export function WorkspaceShell({ profile, roles, children }: {
  profile: Profile; roles: WorkspaceRole[]; children: ReactNode;
}) {
  const pathname = usePathname();
  const router = useRouter();
  const { copy, locale } = usePreferences();
  const drawer = useRef<HTMLDialogElement>(null);
  const menu = useRef<HTMLButtonElement>(null);
  const [menuOpen, setMenuOpen] = useState(false);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState(false);
  const role = roles.find(item => pathname === rolePath(item));
  const imports = importCopy(locale).archiveScope;
  const work = locale === "ar" ? "مهام العمل" : "Work tickets";
  const layouts = locale === "ar" ? "اللوحات" : "Layouts";
  const removals = locale === "ar" ? "الأرشيف والتخزين" : "Archive and storage";
  const title = role ? copy[role] : pathname === "/account" ? copy.account
    : pathname === "/workspace/imports" ? imports : pathname === "/workspace/work" ? work
      : pathname === "/workspace/tools" ? layouts : pathname === "/workspace/removals" ? removals : copy.messages;

  async function signOut() {
    if (!window.dispatchEvent(new Event("acud:leave-workspace", { cancelable: true }))) return;
    setPending(true);
    setFailure(false);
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

  const navigation = (mobile: boolean) => <nav className="workspace-nav" aria-label={copy.workspace}>
    {roles.map(item => <Link key={item} href={rolePath(item)} aria-current={item === role ? "page" : undefined}
      aria-label={copy[item]} title={copy[item]} onClick={mobile ? () => drawer.current?.close() : undefined}>
      <Icon name={item === "planning" ? "upload" : item === "board" ? "office" : item} /><span>{copy[item]}</span>
    </Link>)}
    {(roles.includes("editor") || roles.includes("review")) && <Link href="/workspace/imports"
      aria-current={pathname === "/workspace/imports" ? "page" : undefined} aria-label={imports} title={imports}
      onClick={mobile ? () => drawer.current?.close() : undefined}><Icon name="upload" /><span>{imports}</span></Link>}
    {roles.some(item => item === "office" || item === "planning" || item === "editor" || item === "review")
      && <Link href="/workspace/work" aria-current={pathname === "/workspace/work" ? "page" : undefined}
        aria-label={work} title={work} onClick={mobile ? () => drawer.current?.close() : undefined}>
        <Icon name="file" /><span>{work}</span>
      </Link>}
    {profile.grants.some(grant => grant.action === "View") && <Link href="/workspace/tools"
      aria-current={pathname === "/workspace/tools" ? "page" : undefined} aria-label={layouts} title={layouts}
      onClick={mobile ? () => drawer.current?.close() : undefined}>
      <Icon name="office" /><span>{layouts}</span>
    </Link>}
    {profile.grants.some(grant => grant.action === "DecideRemoval" || grant.action === "ManageUsers") && <Link href="/workspace/removals"
      aria-current={pathname === "/workspace/removals" ? "page" : undefined} aria-label={removals} title={removals}
      onClick={mobile ? () => drawer.current?.close() : undefined}>
      <Icon name="review" /><span>{removals}</span>
    </Link>}
    <Link href="/workspace/messages" aria-current={pathname === "/workspace/messages" ? "page" : undefined}
      aria-label={copy.messages} title={copy.messages} onClick={mobile ? () => drawer.current?.close() : undefined}>
      <Icon name="messages" /><span>{copy.messages}</span>
    </Link>
    <Link href="/account" aria-current={pathname === "/account" ? "page" : undefined}
      aria-label={copy.account} title={copy.account} onClick={mobile ? () => drawer.current?.close() : undefined}>
      <Icon name="account" /><span>{copy.account}</span>
    </Link>
  </nav>;

  return <div className="workspace-shell">
    <a className="skip-link" href="#workspace-content">{copy.skip}</a>
    <header className="workbar">
      <div className="workbar-start">
        <button className="icon-button small-nav-toggle" type="button" aria-label={copy.menu}
          ref={menu} aria-expanded={menuOpen} aria-controls="workspace-menu" onClick={() => {
            drawer.current?.showModal();
            setMenuOpen(true);
          }}><Icon name="menu" /></button>
        <Brand href="/workspace" />
        <span className="workbar-location">{title}</span>
      </div>
      <div className="workbar-end">
        <PreferenceControls />
        <Link className="account-link" href="/account" title={copy.account} aria-label={copy.account}>
          <span className="account-avatar" aria-hidden="true"><Icon name="account" /></span>
          <bdi dir={textDirection(profile.userName)}>{profile.userName}</bdi>
        </Link>
        <button className="icon-button desktop-sign-out" type="button" aria-label={copy.signOut}
          title={copy.signOut} onClick={signOut} disabled={pending}><Icon name="logout" /></button>
      </div>
    </header>
    <aside className="workspace-rail">{navigation(false)}</aside>
    <main id="workspace-content" className="workspace-content" tabIndex={-1}>
      {failure && !menuOpen && <p className="inline-status" role="alert">{copy.signOutError}</p>}
      {children}
    </main>
    <dialog id="workspace-menu" ref={drawer} className="mobile-drawer navigation-drawer" aria-label={copy.workspace} onClose={() => {
      setMenuOpen(false);
      menu.current?.focus();
    }}>
      <div className="drawer-heading"><Brand href="/workspace" />
        <button className="icon-button" type="button" aria-label={copy.close} onClick={() => drawer.current?.close()} autoFocus>
          <Icon name="close" />
        </button>
      </div>
      {navigation(true)}
      <button className="ui-button secondary" type="button" onClick={signOut} disabled={pending}>
        <Icon name="logout" />{copy.signOut}
      </button>
      {failure && menuOpen && <p className="inline-status" role="alert">{copy.signOutError}</p>}
    </dialog>
  </div>;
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
