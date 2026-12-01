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
import { UUID } from "../../review/model";
import type { Layer, LayerExtent, WorkspaceMapCatalog } from "../../office/types";

async function readCatalog(): Promise<WorkspaceMapCatalog> {
  const layers = await sessionRead<Layer[]>("layers");
  const primary = layers?.find(layer => layer.layerId === "cp_parcel") ?? layers?.[0];
  const extent = primary ? await sessionRead<LayerExtent>("layers/" + primary.layerId + "/extent") : null;
  return { layers: layers ?? [], primaryLayer: primary?.layerId ?? null, extent: extent?.bounds ?? null,
    unavailable: layers === null || Boolean(primary && !extent) };
}

function readId(value: string | string[] | undefined) {
  return typeof value === "string" && UUID.test(value) ? value : undefined;
}

export default async function RoleWorkspace({ params, searchParams }: {
  params: Promise<{ role: string }>; searchParams: Promise<{ draft?: string | string[]; request?: string | string[]; job?: string | string[] }>;
}) {
  const { role: requested } = await params;
  if (requested === "imports") {
    const { roles, profile } = await requireWorkspace();
    if (!roles.includes("editor") && !roles.includes("review")) redirect("/workspace");
    const [layers, query] = await Promise.all([sessionRead<Layer[]>("layers"), searchParams]);
    return <WorkspaceShell roles={roles} profile={profile}>
      <ImportWorkbench profile={profile} layers={layers ?? []} initialJob={readId(query.job)} />
    </WorkspaceShell>;
  }
  const { roles, profile } = await requireWorkspace(requested);
  const role = requested as WorkspaceRole;
  const [preferences, query] = await Promise.all([cookies(), searchParams]);
  const saved = Number(preferences.get(shareCookie(role))?.value);
  const initialShare = Number.isFinite(saved) ? clampShare(saved) : workspaceShare(role);
  const shell = (child: React.ReactNode) => <WorkspaceShell roles={roles} profile={profile}>{child}</WorkspaceShell>;

  if (role === "review") return shell(<ReviewWorkbench profile={profile} initialShare={initialShare} initialRequest={readId(query.request)} />);
  if (role === "editor") {
    const [catalog, samples] = await Promise.all([readCatalog(), sessionRead<{ items: ParcelMapFeature[] }>(
      "layers/cp_parcel/features?bbox=649850,749850,651200,751200&limit=150")]);
    return shell(<EditorWorkbench catalog={catalog} profile={profile} initialRequest={readId(query.draft)}
      sampleFeatures={samples?.items ?? []} initialShare={initialShare} />);
  }
  const catalog = await readCatalog();
  if (role === "office") return shell(<OfficeWorkbench catalog={catalog} profile={profile} initialShare={initialShare} />);
  return shell(<AdminWorkbench catalog={catalog} profile={profile} initialShare={initialShare} />);
}
