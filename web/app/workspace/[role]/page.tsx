import { cookies } from "next/headers";
import { redirect } from "next/navigation";
import { requireWorkspace, sessionRead } from "../../lib/session";
import { clampShare, shareCookie, workspaceShare, type ParcelMapFeature, type WorkspaceRole } from "../../lib/workspace";
import { WorkspaceShell } from "../../workspace-shell";
import OfficeWorkbench from "../../office/workbench";
import EditorWorkbench from "../../editor/workbench";
import ReviewWorkbench from "../../review/workbench";
import AdminWorkbench from "../../admin/workbench";
import ImportWorkbench from "../../imports/workbench";
import RemovalQueue from "../../removal-queue";
import StorageWorkbench from "../../storage-workbench";
import DocumentRemovals from "../../document-removals";
import PlanningSourcesWorkbench from "../../planning/sources-workbench";
import ConstructionLock from "../construction-lock";
import { UUID } from "../../review/model";
import type { Layer, LayerExtent, WorkspaceMapCatalog } from "../../office/types";

async function readCatalog(): Promise<WorkspaceMapCatalog> {
  const layers = await sessionRead<Layer[]>("layers");
  const primary = layers?.find(layer => layer.layerId === "cp_parcel") ?? layers?.[0];
  const extent = primary ? await sessionRead<LayerExtent>("layers/" + primary.layerId + "/extent") : null;
  return { layers: layers ?? [], primaryLayer: primary?.layerId ?? null, extent: extent?.bounds ?? null,
    unavailable: layers === null || Boolean(primary && !extent) };
}

const editImportFlag = "NEXT_PUBLIC_LOCK_EDIT_IMPORT";

function readId(value: string | string[] | undefined) {
  return typeof value === "string" && UUID.test(value) ? value : undefined;
}

export default async function RoleWorkspace({ params, searchParams }: {
  params: Promise<{ role: string }>;
  searchParams: Promise<{ draft?: string | string[]; request?: string | string[]; job?: string | string[]; ticket?: string | string[]; feature?: string | string[] }>;
}) {
  const { role: requested } = await params;
  const lockEditImport = process.env[editImportFlag] !== "false";
  if (requested === "work") {
    redirect("/workspace");
  }
  if (requested === "layouts" || requested === "tools") {
    redirect("/workspace/dashboard");
  }
  if (requested === "planning-files") {
    const { roles, profile } = await requireWorkspace();
    const allowed = roles.includes("planning")
      || profile.grants.some(g => g.action === "UploadPlanningSource" || g.action === "ReadSource");
    if (!allowed) redirect("/workspace/dashboard");
    return <WorkspaceShell roles={roles} profile={profile}>
      <PlanningSourcesWorkbench profile={profile} />
    </WorkspaceShell>;
  }
  if (requested === "removals") {
    const { roles, profile } = await requireWorkspace();
    const canRemove = profile.grants.some(grant => grant.action === "DecideRemoval") || roles.includes("admin");
    const canManageStorage = profile.grants.some(grant => grant.action === "ManageUsers") || roles.includes("admin");
    if (!canRemove && !canManageStorage)
      redirect("/workspace");
    return <WorkspaceShell roles={roles} profile={profile}>
      <>
        {canRemove && <><RemovalQueue /><DocumentRemovals /></>}
        {canManageStorage && <StorageWorkbench />}
      </>
    </WorkspaceShell>;
  }
  if (requested === "imports") {
    const { roles, profile } = await requireWorkspace();
    if (!roles.includes("editor")) redirect(roles.includes("review") ? "/workspace/review" : "/workspace");
    const [layers, query] = await Promise.all([sessionRead<Layer[]>("layers"), searchParams]);
    return <WorkspaceShell roles={roles} profile={profile}>
      <ConstructionLock enabled={lockEditImport}>
        <ImportWorkbench profile={profile} layers={layers ?? []} initialJob={readId(query.job)} />
      </ConstructionLock>
    </WorkspaceShell>;
  }
  const { roles, profile } = await requireWorkspace(requested === "editor" ? undefined : requested);
  if (requested === "editor" && !roles.some(role => role === "editor" || role === "review")) redirect("/workspace");
  const role = requested as WorkspaceRole;
  const [preferences, query] = await Promise.all([cookies(), searchParams]);
  const saved = Number(preferences.get(shareCookie(role))?.value);
  const initialShare = Number.isFinite(saved) ? clampShare(saved) : workspaceShare(role);
  const shell = (child: React.ReactNode) => <WorkspaceShell roles={roles} profile={profile}>{child}</WorkspaceShell>;

  if (role === "review") return shell(<ReviewWorkbench profile={profile} initialShare={initialShare} initialRequest={readId(query.request)} initialFeature={readId(query.feature)} initialTicket={readId(query.ticket)} />);
  if (role === "editor") {
    const catalog = await readCatalog();
    const samples = catalog.extent && catalog.primaryLayer
      ? await sessionRead<{ items: ParcelMapFeature[] }>(
          "layers/" + encodeURIComponent(catalog.primaryLayer) + "/features?bbox=" + catalog.extent.join(",") + "&limit=150")
      : null;
    return shell(<ConstructionLock enabled={lockEditImport}>
      <EditorWorkbench catalog={catalog} profile={profile} initialRequest={readId(query.draft)}
        ticketId={readId(query.ticket)} initialFeature={readId(query.feature)} sampleFeatures={samples?.items ?? []} initialShare={initialShare} />
    </ConstructionLock>);
  }
  if (role === "admin") {
    const emptyCatalog: WorkspaceMapCatalog = { layers: [], primaryLayer: null, extent: null, unavailable: false };
    return shell(<AdminWorkbench catalog={emptyCatalog} profile={profile} initialShare={initialShare} />);
  }
  const catalog = await readCatalog();
  return shell(<OfficeWorkbench role={role} catalog={catalog} profile={profile} initialShare={initialShare} initialFeature={readId(query.feature)} />);
}
