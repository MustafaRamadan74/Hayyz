
"use client";

import dynamic from "next/dynamic";
import Link from "next/link";
import { useMemo, useState, type FormEvent } from "react";
import { toast } from "sonner";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { WorkspaceLayout } from "../workspace-view";
import { RoleName } from "../workspace-shell";
import { sessionWrite } from "../lib/session-client";
import { textDirection, workspaceRoles, type AccountSummary, type Profile } from "../lib/workspace";
import { useOfficeRead } from "../office/data";
import { OfficeValue } from "../office/presentation";
import type { FeatureDetails, Layer, LayerExtent, WorkspaceMapCatalog } from "../office/types";
import "../review/review.css";
import "./admin.css";

const OfficeMap = dynamic(() => import("../office/office-map"), { ssr: false });
const roleOptions = Object.values(workspaceRoles);
const roleActions: Record<string, readonly string[]> = {
  [workspaceRoles.office]: ["View", "Export", "UploadDocument", "ReadSource", "UseAssistant"],
  [workspaceRoles.editor]: ["View", "Export", "ProposeEdit", "ReadSource", "ClaimTask", "UseAssistant", "ManageLayout"],
  [workspaceRoles.review]: ["View", "Review", "PublishLayer", "ReadSource", "UseAssistant", "ManageLayout", "PublishLayout"],
  [workspaceRoles.admin]: ["View", "ManageUsers", "DecideRemoval"],
  [workspaceRoles.planning]: ["View", "UploadPlanningSource", "ReadSource", "UseAssistant", "ManageLayout"],
  [workspaceRoles.board]: ["View", "Export", "UseAssistant"],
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
  publish: "Publish layers", manage: "Manage users", choose: "Choose an account to manage its roles and scope grants.",
  planningUpload: "Upload planning source", readSource: "Read work source", claimTask: "Claim work task",
  remove: "Decide removal", assistant: "Use assistant", editLayout: "Edit layouts", publishLayout: "Publish layouts",
  stored: "Stored action outside the current roles", self: "An administrator can manage other accounts here.",
  saved: "Changes saved.", created: "Account created. Add its scope grants.", previous: "Previous page", next: "Next page",
  accessHint: "View is required to open features and their files in this scope.", unavailable: "The operation could not be completed.",
  duplicate: "That username is already in use.", reset: "Reset password", savePassword: "Save new password", peek: "Show on map",
};
const ar: typeof en = {
  add: "إنشاء حساب", open: "إدارة الحساب", role: "الدور", roles: "أدوار الحساب", saveRoles: "حفظ الأدوار",
  enable: "تفعيل الحساب", disable: "إيقاف الحساب", confirmDisable: "هل تريد إيقاف الحساب وإنهاء جلساته؟",
  temporary: "كلمة المرور الأولية", passwordHint: "استخدم 12 حرفًا على الأقل، منها رقم ورمز.",
  scopes: "صلاحيات النطاق", layer: "الطبقة", scope: "النطاق", apply: "حفظ صلاحيات النطاق", access: "الإجراءات المسموحة",
  view: "عرض", export: "تصدير", upload: "رفع مستندات", propose: "اقتراح تعديلات", review: "مراجعة",
  publish: "نشر الطبقات", manage: "إدارة المستخدمين", choose: "اختر حسابًا لإدارة أدواره وصلاحيات نطاقه.",
  planningUpload: "رفع مصدر التخطيط", readSource: "قراءة مصدر العمل", claimTask: "استلام مهمة",
  remove: "البت في الإزالة", assistant: "استخدام المساعد", editLayout: "تعديل اللوحات", publishLayout: "نشر اللوحات",
  stored: "صلاحية محفوظة خارج الأدوار الحالية", self: "تُدار حسابات المستخدمين الآخرين من هنا.",
  saved: "تم حفظ التغييرات.", created: "تم إنشاء الحساب. أضف صلاحيات نطاقه.", previous: "الصفحة السابقة", next: "الصفحة التالية",
  accessHint: "صلاحية العرض مطلوبة لفتح العناصر ومستنداتها داخل النطاق.", unavailable: "تعذّر إتمام العملية.",
  duplicate: "اسم المستخدم مستخدم بالفعل.", reset: "إعادة تعيين كلمة المرور", savePassword: "حفظ كلمة المرور الجديدة", peek: "عرض على الخريطة",
};
const actionLabels = ["view", "export", "upload", "propose", "review", "publish", "manage",
  "planningUpload", "readSource", "claimTask", "remove", "assistant", "editLayout", "publishLayout"] as const;
const noGrants: Grant[] = [];
const ignoredClick = () => {};
type Labels = typeof en;
type ScopeSelection = { layer: string; scope: string };

export default function AdminWorkbench({ initialShare, profile, catalog }: {
  initialShare: number; profile: Profile; catalog: WorkspaceMapCatalog;
}) {
  const { locale, copy } = usePreferences();
  const labels = locale === "ar" ? ar : en;
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<AccountSummary>();
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const [pending, setPending] = useState(false);
  const [viewPair, setViewPair] = useState<Grant>();
  const [scopeSelection, setScopeSelection] = useState<ScopeSelection>({ layer: "", scope: "" });
  const [featureId, setFeatureId] = useState<string>();
  const accounts = useOfficeRead<AccountSummary[]>("admin/users?page=" + page);
  const grants = useOfficeRead<Grant[]>(selected ? "admin/grants/" + selected.id : null);
  const feature = useOfficeRead<FeatureDetails>(featureId ? "features/" + featureId : null);
  const managed = profile.grants.filter(grant => grant.action === "ManageUsers");
  const selectedLayer = catalog.layers.find(layer => layer.layerId === viewPair?.layerId);
  const scopedExtent = useOfficeRead<LayerExtent>(selectedLayer && viewPair
    ? "layers/" + selectedLayer.layerId + "/extent?scope=" + viewPair.scopeId : null);
  const mapCatalog = useMemo(() => !viewPair || !selectedLayer ? catalog : {
    layers: [selectedLayer], primaryLayer: selectedLayer.layerId, extent: scopedExtent.data?.bounds ?? null,
    unavailable: Boolean(scopedExtent.error),
  }, [catalog, scopedExtent.data, scopedExtent.error, selectedLayer, viewPair]);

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

  const panel = <div className="pane-inner admin-panel">
    <div style={{ display: "flex", alignItems: "center", justifyContent: "space-between", flexWrap: "wrap", gap: "8px", marginBottom: "10px" }}>
      <h2>{copy.registeredAccounts}</h2>
      <Link href="/workspace/removals" className="ui-button secondary" style={{ minBlockSize: "34px", fontSize: "0.8rem" }}>
        <Icon name="archive" size={15} />
        {locale === "ar" ? "الأرشيف والتخزين والإزالات" : "Archive, Removals & Storage"}
      </Link>
    </div>
    {accounts.pending && <p role="status">{copy.loading}</p>}
    {accounts.error && <p role="alert">{copy.unavailable} <button className="ui-button secondary" onClick={accounts.retry}>{copy.refresh}</button></p>}
    {accounts.data && <>
      <details className="admin-section"><summary>{labels.add}</summary>
        <AccountCreate labels={labels} pending={pending} create={(name, password, role, clear) => void save(async () => {
          const account = await sessionWrite<AccountSummary>("admin/users", { userName: name, password, role });
          choose(account);
          accounts.retry();
          clear();
        }, labels.created)} />
      </details>
      <ul className="workspace-list admin-accounts">
        {(accounts.data ?? []).map(account => <li key={account.id}>
          <div><button type="button" className="admin-account" aria-pressed={selected?.id === account.id}
            disabled={pending} onClick={() => choose(account)}><bdi dir={textDirection(account.userName)}>{account.userName}</bdi></button>
            <span className="list-detail">{account.roles.map(role => <RoleName key={role} name={role} />)}</span></div>
          <span className={account.active ? "record-state active-state" : "record-state"}>{account.active ? copy.active : copy.inactive}</span>
        </li>)}
      </ul>
      {(page > 1 || accounts.data.length === 50) && <div className="admin-actions">
        <button className="ui-button secondary" disabled={page === 1 || pending} onClick={() => setPage(page - 1)}>{labels.previous}</button>
        <bdi dir="ltr">{page}</bdi>
        <button className="ui-button secondary" disabled={accounts.data.length !== 50 || pending} onClick={() => setPage(page + 1)}>{labels.next}</button>
      </div>}
    </>}
    {!selected ? <p className="review-subtle">{labels.choose}</p>
      : <section className="admin-section" aria-label={labels.open}>
        <div className="admin-actions"><h3><OfficeValue value={selected.userName} /></h3>
          <span className="record-state">{selected.active ? copy.active : copy.inactive}</span></div>
        {selected.id === profile.id ? <p className="review-subtle">{labels.self}</p> : <>
          <button type="button" className="ui-button secondary" disabled={pending} onClick={() => {
            if (selected.active && !window.confirm(labels.confirmDisable)) return;
            void save(async () => {
              await sessionWrite("admin/users/" + selected.id + "/active", { active: !selected.active }, "PUT");
              amendAccount({ active: !selected.active });
            });
          }}>{selected.active ? labels.disable : labels.enable}</button>
          <AccountRoles key={selected.id + selected.roles.join(",")} account={selected} labels={labels}
            pending={pending} change={roles => void save(async () => {
              await sessionWrite("admin/users/" + selected.id + "/roles", { roles }, "PUT");
              amendAccount({ roles });
            })} />
          <details className="admin-section" key={selected.id}>
            <summary>{labels.reset}</summary>
            <PasswordReset labels={labels} pending={pending} change={(newPassword, clear) => void save(async () => {
              await sessionWrite("admin/users/" + selected.id + "/reset-password", { newPassword });
              clear();
            })} />
          </details>
          {grants.pending && <p role="status">{copy.loading}</p>}
          {grants.error && <p role="alert">{copy.unavailable} <button className="ui-button secondary" onClick={grants.retry}>{copy.refresh}</button></p>}
          {grants.data && <ScopeEditor key={selected.id} grants={grants.data} managed={managed} catalog={catalog.layers}
            account={selected} labels={labels} pending={pending} selection={scopeSelection} select={setScopeSelection}
            show={grant => { setFeatureId(undefined); setViewPair(grant); }}
            update={(target, expected, actions) => void save(async () => {
              await sessionWrite("admin/grants/" + selected.id + "/" + target.layerId + "/" + target.scopeId,
                { expected, actions }, "PUT");
              grants.retry();
            })} />}
        </>}
      </section>}
    {notice && <p className="review-notice" role="status">{notice}</p>}
    {error && <p className="inline-status" role="alert">{error}</p>}
  </div>;

  return <WorkspaceLayout role="admin" initialShare={initialShare} panel={panel}
    map={scopedExtent.pending ? <div className="workspace-loading" role="status">{copy.loading}</div>
      : <OfficeMap key={viewPair?.layerId + "/" + viewPair?.scopeId} catalog={mapCatalog} selected={feature.data}
        scope={viewPair?.scopeId} onSelect={viewPair ? setFeatureId : ignoredClick} />} />;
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
  const { copy } = usePreferences();
  const [value, setValue] = useState("");
  return <form className="review-form admin-form" onSubmit={event => {
    event.preventDefault(); change(value, () => setValue(""));
  }}>
    <label>{copy.newPassword}<input type="password" required minLength={12} maxLength={128}
      autoComplete="new-password" value={value} onChange={event => setValue(event.target.value)} /></label>
    <p className="review-subtle">{labels.passwordHint}</p>
    <button className="ui-button secondary" disabled={pending}>{labels.savePassword}</button>
  </form>;
}

function ScopeEditor({ grants = noGrants, managed, catalog, account, labels, pending, selection, select, show, update }: {
  grants: Grant[]; managed: Grant[]; catalog: Layer[]; account: AccountSummary; labels: Labels; pending: boolean;
  selection: ScopeSelection; select: (value: ScopeSelection) => void;
  show: (grant: Grant) => void; update: (target: Grant, expected: string[], actions: string[]) => void;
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
      <label>{labels.scope}<select value={target?.scopeId ?? ""} disabled={pending} onChange={event => select({ ...selection, scope: event.target.value })}>
        {targets.map(item => <option key={item.scopeId} value={item.scopeId}>{item.scopeCode}</option>)}
      </select></label>
    </div>
    {target && <>
      <button type="button" className="ui-button secondary" onClick={() => show(target)}><Icon name="target" />{labels.peek}</button>
      <ScopeActions key={target.scopeId + target.layerId + current.join(",")} current={current} labels={labels} pending={pending}
        allowed={new Set(account.roles.flatMap(role => roleActions[role] ?? []))} save={desired => update(target, current, desired)} />
    </>}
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
