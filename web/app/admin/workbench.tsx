"use client";

import Link from "next/link";
import { useState, type FormEvent } from "react";
import { toast } from "sonner";
import { Icon } from "../icons";
import PasswordRequirements, { passwordProblem } from "../password-requirements";
import { usePreferences } from "../preferences";
import { RoleName } from "../workspace-shell";
import { sessionWrite } from "../lib/session-client";
import { textDirection, workspaceRoles, type AccountSummary, type Profile } from "../lib/workspace";
import { useOfficeRead } from "../office/data";
import { OfficeDialog } from "../office/dialog";
import { OfficeValue } from "../office/presentation";
import type { Layer, WorkspaceMapCatalog } from "../office/types";
import "../office/office.css";
import "../review/review.css";
import "../assistant/assistant.css";
import "./admin.css";
import { LayoutTemplatesStudio } from "../assistant/components/LayoutPreviewModal";

const roleOptions = Object.values(workspaceRoles);
const roleActions: Record<string, readonly string[]> = {
  [workspaceRoles.office]: ["View", "Export", "UploadDocument", "ReadSource", "UseAssistant"],
  [workspaceRoles.editor]: ["View", "Export", "UploadDocument", "ProposeEdit", "ReadSource", "ClaimTask", "UseAssistant", "ManageLayout"],
  [workspaceRoles.review]: ["View", "Review", "PublishLayer", "ReadSource", "UseAssistant", "ManageLayout", "PublishLayout"],
  [workspaceRoles.admin]: ["View", "ManageUsers", "DecideRemoval"],
  [workspaceRoles.planning]: ["View", "UploadPlanningSource", "ReadSource", "UseAssistant", "ManageLayout"],
  [workspaceRoles.board]: ["View", "Export", "ReadSource", "UseAssistant", "ManageLayout", "PublishLayout"],
};
const actions = ["View", "Export", "UploadDocument", "ProposeEdit", "Review", "PublishLayer", "ManageUsers",
  "UploadPlanningSource", "ReadSource", "ClaimTask", "DecideRemoval", "UseAssistant", "ManageLayout", "PublishLayout"] as const;
type Grant = Profile["grants"][number];

const en = {
  add: "Create account", open: "Manage account", role: "Role", roles: "Account roles", saveRoles: "Save roles",
  enable: "Enable account", disable: "Disable account", confirmDisable: "Disable this account and end its sessions?",
  temporary: "Initial password", passwordHint: "Use at least 12 characters, including a number and a symbol.",
  scopes: "Scope grants", layer: "Layer", scope: "Scope", apply: "Save scope grants", access: "Access actions",
  view: "View", export: "Export", upload: "Upload documents", propose: "Propose edits", review: "Review",
  publish: "Publish layers", manage: "Manage users", choose: "Click any user row to manage roles, password, and scope grants.",
  planningUpload: "Upload planning source", readSource: "Read work source", claimTask: "Claim work task",
  remove: "Decide removal", assistant: "Use assistant", editLayout: "Edit layouts", publishLayout: "Publish layouts",
  stored: "Stored action outside the current roles", self: "An administrator can manage other accounts here.",
  saved: "Changes saved.", created: "Account created. Add its scope grants.", previous: "Previous page", next: "Next page",
  accessHint: "View is required to open features and their files in this scope.", unavailable: "The operation could not be completed.",
  duplicate: "That username is already in use.", reset: "Reset password", savePassword: "Save new password",
};
const ar: typeof en = {
  add: "إنشاء حساب", open: "إدارة الحساب", role: "الدور", roles: "أدوار الحساب", saveRoles: "حفظ الأدوار",
  enable: "تفعيل الحساب", disable: "إيقاف الحساب", confirmDisable: "هل تريد إيقاف الحساب وإنهاء جلساته؟",
  temporary: "كلمة المرور الأولية", passwordHint: "استخدم 12 حرفًا على الأقل، منها رقم ورمز.",
  scopes: "صلاحيات النطاق", layer: "الطبقة", scope: "النطاق", apply: "حفظ صلاحيات النطاق", access: "الإجراءات المسموحة",
  view: "عرض", export: "تصدير", upload: "رفع مستندات", propose: "اقتراح تعديلات", review: "مراجعة",
  publish: "نشر الطبقات", manage: "إدارة المستخدمين", choose: "اضغط على أي مستخدم لفتح نافذة إدارة الأدوار وكلمة المرور والصلاحيات.",
  planningUpload: "رفع مصدر التخطيط", readSource: "قراءة مصدر العمل", claimTask: "استلام مهمة",
  remove: "البت في الإزالة", assistant: "استخدام المساعد", editLayout: "تعديل اللوحات", publishLayout: "نشر اللوحات",
  stored: "صلاحية محفوظة خارج الأدوار الحالية", self: "تُدار حسابات المستخدمين الآخرين من هنا.",
  saved: "تم حفظ التغييرات.", created: "تم إنشاء الحساب. أضف صلاحيات نطاقه.", previous: "الصفحة السابقة", next: "الصفحة التالية",
  accessHint: "صلاحية العرض مطلوبة لفتح العناصر ومستنداتها داخل النطاق.", unavailable: "تعذّر إتمام العملية.",
  duplicate: "اسم المستخدم مستخدم بالفعل.", reset: "إعادة تعيين كلمة المرور", savePassword: "حفظ كلمة المرور الجديدة",
};
const actionLabels = ["view", "export", "upload", "propose", "review", "publish", "manage",
  "planningUpload", "readSource", "claimTask", "remove", "assistant", "editLayout", "publishLayout"] as const;
const noGrants: Grant[] = [];
type Labels = typeof en;
type ScopeSelection = { layer: string; scope: string };

export default function AdminWorkbench({ profile, catalog }: {
  initialShare?: number; profile: Profile; catalog: WorkspaceMapCatalog;
}) {
  const { locale, copy } = usePreferences();
  const labels = locale === "ar" ? ar : en;
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<AccountSummary>();
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [pending, setPending] = useState(false);
  const [scopeSelection, setScopeSelection] = useState<ScopeSelection>({ layer: "", scope: "" });
  const accounts = useOfficeRead<AccountSummary[]>("admin/users?page=" + page);
  const grants = useOfficeRead<Grant[]>(selected ? "admin/grants/" + selected.id : null);
  const managed = profile.grants.filter(grant => grant.action === "ManageUsers");

  function choose(account: AccountSummary) {
    setSelected(account);
    setError("");
    setNotice("");
  }

  async function save(action: () => Promise<void>, message = labels.saved) {
    if (pending) return;
    setPending(true);
    setError("");
    setNotice("");
    try {
      await action();
      setNotice(message);
      toast.success(message);
    } catch (problem) {
      const text = problem instanceof Error ? problem.message : labels.unavailable;
      const errText = text === "HTTP 409" ? labels.duplicate : text;
      setError(errText);
      toast.error(errText);
    } finally { setPending(false); }
  }

  function amendAccount(fields: Partial<AccountSummary>) {
    setSelected(previous => previous ? { ...previous, ...fields } : previous);
    accounts.retry();
  }

  return (
    <div className="admin-console">
      <header className="admin-console-header">
        <div>
          <h1>{copy.adminTitle}</h1>
          <p className="review-subtle">{labels.choose}</p>
        </div>
        <div className="admin-actions">
          <Link href="/workspace/removals" className="ui-button secondary">
            <Icon name="archive" size={16} />
            {locale === "ar" ? "الأرشيف وطلبات الحذف والتخزين" : "Archive, Removals & Storage"}
          </Link>
          <button type="button" className="ui-button secondary" onClick={accounts.retry} disabled={pending}>
            <Icon name="refresh" size={15} />
            {copy.refresh}
          </button>
        </div>
      </header>

      {notice && <p className="review-notice" role="status">{notice}</p>}
      {error && <p className="inline-status" role="alert">{error}</p>}

      {accounts.pending && <p role="status">{copy.loading}</p>}
      {accounts.error && (
        <p role="alert">
          {copy.unavailable}{" "}
          <button className="ui-button secondary" onClick={accounts.retry}>{copy.refresh}</button>
        </p>
      )}

      {accounts.data && (
        <>
          <details className="admin-card admin-section">
            <summary>{labels.add}</summary>
            <AccountCreate
              labels={labels}
              pending={pending}
              create={(name, password, role, clear) => void save(async () => {
                const account = await sessionWrite<AccountSummary>("admin/users", { userName: name, password, role });
                choose(account);
                accounts.retry();
                clear();
              }, labels.created)}
            />
          </details>

          <section className="admin-card" aria-label={copy.registeredAccounts}>
            <div className="admin-card-head">
              <h2>{copy.registeredAccounts}</h2>
              <span className="record-state" dir="ltr">{accounts.data.length}</span>
            </div>
            <ul className="admin-accounts-grid">
              {accounts.data.map(account => (
                <li key={account.id}>
                  <button
                    type="button"
                    className="admin-account-card"
                    aria-pressed={selected?.id === account.id}
                    disabled={pending}
                    onClick={() => choose(account)}
                  >
                    <div className="admin-account-top">
                      <strong><bdi dir={textDirection(account.userName)}>{account.userName}</bdi></strong>
                      <span className={account.active ? "record-state active-state" : "record-state"}>
                        {account.active ? copy.active : copy.inactive}
                      </span>
                    </div>
                    <div className="admin-account-roles">
                      {account.roles.map(role => <RoleName key={role} name={role} />)}
                    </div>
                  </button>
                </li>
              ))}
            </ul>
            {(page > 1 || accounts.data.length === 50) && (
              <div className="admin-actions" style={{ marginTop: "12px" }}>
                <button className="ui-button secondary" disabled={page === 1 || pending} onClick={() => setPage(page - 1)}>
                  {labels.previous}
                </button>
                <bdi dir="ltr">{page}</bdi>
                <button className="ui-button secondary" disabled={accounts.data.length !== 50 || pending} onClick={() => setPage(page + 1)}>
                  {labels.next}
                </button>
              </div>
            )}
          </section>
        </>
      )}

      {selected && (
        <OfficeDialog title={selected.userName} locked={pending} onClose={() => setSelected(undefined)}>
          <div className="admin-modal-body">
            <div className="admin-modal-status">
              <span className={selected.active ? "record-state active-state" : "record-state"}>
                {selected.active ? copy.active : copy.inactive}
              </span>
              {selected.id !== profile.id && (
                <button
                  type="button"
                  className="ui-button secondary"
                  disabled={pending}
                  onClick={() => {
                    if (selected.active && !window.confirm(labels.confirmDisable)) return;
                    void save(async () => {
                      await sessionWrite("admin/users/" + selected.id + "/active", { active: !selected.active }, "PUT");
                      amendAccount({ active: !selected.active });
                    });
                  }}
                >
                  {selected.active ? labels.disable : labels.enable}
                </button>
              )}
            </div>

            {selected.id === profile.id ? (
              <p className="review-subtle">{labels.self}</p>
            ) : (
              <>
                <AccountRoles
                  key={selected.id + selected.roles.join(",")}
                  account={selected}
                  labels={labels}
                  pending={pending}
                  change={roles => void save(async () => {
                    await sessionWrite("admin/users/" + selected.id + "/roles", { roles }, "PUT");
                    amendAccount({ roles });
                  })}
                />
                <details className="admin-section" key={selected.id}>
                  <summary>{labels.reset}</summary>
                  <PasswordReset
                    labels={labels}
                    pending={pending}
                    change={(newPassword, clear) => void save(async () => {
                      await sessionWrite("admin/users/" + selected.id + "/reset-password", { newPassword });
                      clear();
                    })}
                  />
                </details>
                {grants.pending && <p role="status">{copy.loading}</p>}
                {grants.error && (
                  <p role="alert">
                    {copy.unavailable}{" "}
                    <button className="ui-button secondary" onClick={grants.retry}>{copy.refresh}</button>
                  </p>
                )}
                {grants.data && (
                  <ScopeEditor
                    key={selected.id}
                    grants={grants.data}
                    managed={managed}
                    catalog={catalog.layers}
                    account={selected}
                    labels={labels}
                    pending={pending}
                    selection={scopeSelection}
                    select={setScopeSelection}
                    update={(target, expected, desired) => void save(async () => {
                      const layerTargets = managed.filter(item => item.layerId === target.layerId);
                      for (const t of layerTargets) {
                        const existingActions = grants.data
                          ?.filter(g => g.scopeId === t.scopeId && g.layerId === t.layerId)
                          .map(g => g.action) ?? expected;
                        await sessionWrite("admin/grants/" + selected.id + "/" + t.layerId + "/" + t.scopeId,
                          { expected: existingActions, actions: desired }, "PUT");
                      }
                      grants.retry();
                    })}
                  />
                )}
              </>
            )}
          </div>
        </OfficeDialog>
      )}

      <details className="admin-card admin-section">
        <summary>{locale === "ar" ? "إدارة قوالب اللوحات الهندسية (Visual Slot Studio)" : "Architectural Layout Templates & Slot Studio"}</summary>
        <div style={{ marginTop: 12 }}>
          <LayoutTemplatesStudio locale={locale} canEdit={true} />
        </div>
      </details>
    </div>
  );
}

function AccountCreate({ labels, pending, create }: { labels: Labels; pending: boolean;
  create: (name: string, password: string, role: string, clear: () => void) => void;
}) {
  const { copy } = usePreferences();
  const [name, setName] = useState("");
  const [password, setPassword] = useState("");
  const [role, setRole] = useState<string>(workspaceRoles.office);
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (name.trim()) create(name.trim(), password, role, () => { setName(""); setPassword(""); });
  }
  return <form className="review-form admin-form" onSubmit={submit}>
    <label>{copy.username}<input required dir={textDirection(name)} maxLength={256} autoComplete="off" value={name}
      onChange={event => setName(event.target.value)} /></label>
    <label>{labels.temporary}<input type="password" required minLength={12} maxLength={128}
      autoComplete="new-password" value={password} onChange={event => setPassword(event.target.value)} /></label>
    <p className="review-subtle">{labels.passwordHint}</p>
    <label>{labels.role}<select value={role} onChange={event => setRole(event.target.value)}>
      {roleOptions.map(value => {
        const label = value === workspaceRoles.editor ? copy.editorRole
          : value === workspaceRoles.office ? copy.officeRole
            : value === workspaceRoles.review ? copy.reviewRole
              : value === workspaceRoles.admin ? copy.adminRole
                : value === workspaceRoles.planning ? copy.planningRole
                  : copy.boardRole;
        return <option value={value} key={value}>{label}</option>;
      })}
    </select></label>
    <button className="ui-button primary" disabled={pending || !name.trim()}>{labels.add}</button>
  </form>;
}

function AccountRoles({ account, labels, pending, change }: {
  account: AccountSummary; labels: Labels; pending: boolean; change: (roles: string[]) => void;
}) {
  const [roles, setRoles] = useState(account.roles);
  return <fieldset className="admin-section admin-options" disabled={pending}>
    <legend>{labels.roles}</legend>
    {roleOptions.map(role => <label key={role}><input type="checkbox" checked={roles.includes(role)}
      onChange={event => setRoles(old => event.target.checked ? [...old, role] : old.filter(value => value !== role))} />
      <RoleName name={role} /></label>)}
    <button type="button" className="ui-button secondary" disabled={!roles.length ||
      (roles.length === account.roles.length && roles.every(role => account.roles.includes(role)))}
      onClick={() => change(roles)}>{labels.saveRoles}</button>
  </fieldset>;
}

function PasswordReset({ labels, pending, change }: {
  labels: Labels; pending: boolean; change: (password: string, clear: () => void) => void;
}) {
  const { copy, locale } = usePreferences();
  const [value, setValue] = useState("");
  const [error, setError] = useState<string | null>(null);
  return <form className="review-form admin-form" noValidate onSubmit={event => {
    event.preventDefault();
    const issue = passwordProblem(value, locale);
    setError(issue);
    if (!issue) change(value, () => setValue(""));
  }}>
    <label>{copy.newPassword}<input type="password" required minLength={12} maxLength={128}
      autoComplete="new-password" value={value} onChange={event => setValue(event.target.value)} /></label>
    <PasswordRequirements value={value} locale={locale} />
    {error && <p role="alert">{error}</p>}
    <button className="ui-button secondary" disabled={pending}>{labels.savePassword}</button>
  </form>;
}

function ScopeEditor({ grants = noGrants, managed, catalog, account, labels, pending, selection, select, update }: {
  grants: Grant[]; managed: Grant[]; catalog: Layer[]; account: AccountSummary; labels: Labels; pending: boolean;
  selection: ScopeSelection; select: (value: ScopeSelection) => void;
  update: (target: Grant, expected: string[], actions: string[]) => void;
}) {
  const layerId = selection.layer || managed.find(item => item.layerId === "cp_parcel")?.layerId || managed[0]?.layerId || "";
  const targets = managed.filter(item => item.layerId === layerId);
  const target = targets.find(item => item.scopeId === selection.scope) ?? targets[0];
  const current = grants.filter(item => target && item.scopeId === target.scopeId && item.layerId === target.layerId).map(item => item.action);
  return <section className="admin-section">
    <h3>{labels.scopes}</h3>
    <div className="admin-fields">
      <label>{labels.layer}<select value={layerId} disabled={pending} onChange={event => select({ ...selection, layer: event.target.value })}>
        {[...new Set(managed.map(item => item.layerId))].map(id =>
          <option key={id} value={id}>{catalog.find(item => item.layerId === id)?.label ?? id}</option>)}
      </select></label>
    </div>
    {target && (
      <ScopeActions key={target.scopeId + target.layerId + current.join(",")} current={current} labels={labels} pending={pending}
        allowed={new Set(account.roles.flatMap(role => roleActions[role] ?? []))} save={desired => update(target, current, desired)} />
    )}
  </section>;
}

function ScopeActions({ current, labels, pending, allowed, save }: {
  current: string[]; labels: Labels; pending: boolean; allowed: Set<string>; save: (value: string[]) => void;
}) {
  const [desired, setDesired] = useState(current);
  return <fieldset className="admin-options" disabled={pending}>
    <legend>{labels.access}</legend><p className="review-subtle">{labels.accessHint}</p>
    {actions.map((action, index) => <label key={action}>
      <input type="checkbox" checked={desired.includes(action)} disabled={!allowed.has(action) && !desired.includes(action)}
        onChange={event => setDesired(old => event.target.checked ? [...old, action] : old.filter(value => value !== action))} />
      {labels[actionLabels[index]]}
      {!allowed.has(action) && current.includes(action) && <small>{labels.stored}</small>}
    </label>)}
    <button type="button" className="ui-button primary" disabled={desired.length === current.length && desired.every(action => current.includes(action))}
      onClick={() => save(desired)}>{labels.apply}</button>
  </fieldset>;
}
