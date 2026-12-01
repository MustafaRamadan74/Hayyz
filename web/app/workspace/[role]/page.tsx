import { cookies } from "next/headers";
import { requireWorkspace, sessionRead } from "../../lib/session";
import {
  clampShare, shareCookie, workspaceShare, type AccountSummary, type Parcel, type ParcelMapFeature,
  type ReviewSummary, type WorkspaceData, type WorkspaceRole,
} from "../../lib/workspace";
import { WorkspaceShell } from "../../workspace-shell";
import WorkspaceView from "../../workspace-view";
import OfficeWorkbench from "../../office/workbench";
import EditorWorkbench from "../../editor/workbench";
import type { Layer, LayerExtent, WorkspaceMapCatalog } from "../../office/types";

type FeatureSearch = { items: { featureId: string }[] };
type FeatureMap = { items: ParcelMapFeature[] };

async function readCatalog(): Promise<WorkspaceMapCatalog> {
  const layers = await sessionRead<Layer[]>("layers");
  const primary = layers?.find(layer => layer.layerId === "cp_parcel") ?? layers?.[0];
  const extent = primary ? await sessionRead<LayerExtent>("layers/" + primary.layerId + "/extent") : null;
  return { layers: layers ?? [], primaryLayer: primary?.layerId ?? null, extent: extent?.bounds ?? null,
    unavailable: layers === null || Boolean(primary && !extent) };
}

async function readWorkspace(role: WorkspaceRole): Promise<WorkspaceData> {
  const [search, map, reviews, accounts] = await Promise.all([
    sessionRead<FeatureSearch>("features/search?q=MU%2020&pageSize=1"),
    sessionRead<FeatureMap>("layers/cp_parcel/features?bbox=649850,749850,651200,751200&limit=150"),
    role === "review" ? sessionRead<ReviewSummary[]>("review/requests?pageSize=12") : [],
    role === "admin" ? sessionRead<AccountSummary[]>("admin/users") : [],
  ]);
  const first = search?.items[0];
  const parcel = first ? await sessionRead<Parcel>("features/" + first.featureId) : null;
  return {
    parcel, features: map?.items ?? [], reviews: reviews ?? [], accounts: accounts ?? [],
    unavailable: !search || !map || !reviews || !accounts || Boolean(first && !parcel),
  };
}

export default async function RoleWorkspace({ params, searchParams }: {
  params: Promise<{ role: string }>; searchParams: Promise<{ draft?: string | string[] }>;
}) {
  const { role: requested } = await params;
  const { roles, profile } = await requireWorkspace(requested);
  const role = requested as WorkspaceRole;
  if (role === "office") {
    const [catalog, preferences] = await Promise.all([readCatalog(), cookies()]);
    const saved = Number(preferences.get(shareCookie(role))?.value);
    return <WorkspaceShell roles={roles} profile={profile}>
      <OfficeWorkbench catalog={catalog} profile={profile}
        initialShare={Number.isFinite(saved) ? clampShare(saved) : workspaceShare(role)} />
    </WorkspaceShell>;
  }
  if (role === "editor") {
    const [catalog, preferences, { draft }, samples] = await Promise.all([readCatalog(), cookies(), searchParams,
      sessionRead<FeatureMap>("layers/cp_parcel/features?bbox=649850,749850,651200,751200&limit=150")]);
    const saved = Number(preferences.get(shareCookie(role))?.value);
    const requestId = typeof draft === "string" && /^[0-9a-f-]{36}$/i.test(draft) ? draft : undefined;
    return <WorkspaceShell roles={roles} profile={profile}>
      <EditorWorkbench catalog={catalog} profile={profile} initialRequest={requestId} sampleFeatures={samples?.items ?? []}
        initialShare={Number.isFinite(saved) ? clampShare(saved) : workspaceShare(role)} />
    </WorkspaceShell>;
  }
  const [data, preferences] = await Promise.all([readWorkspace(role), cookies()]);
  const savedShare = Number(preferences.get(shareCookie(role))?.value);
  const initialShare = Number.isFinite(savedShare) ? clampShare(savedShare) : workspaceShare(role);
  return <WorkspaceShell roles={roles} profile={profile}>
    <WorkspaceView key={role} role={role} data={data} initialShare={initialShare} />
  </WorkspaceShell>;
}
