import { cookies } from "next/headers";
import { requireWorkspace, sessionRead } from "../../lib/session";
import {
  clampShare, shareCookie, workspaceShare, type AccountSummary, type Parcel, type ParcelMapFeature,
  type Profile, type ProjectDraft, type ReviewSummary, type WorkspaceData, type WorkspaceRole,
} from "../../lib/workspace";
import { WorkspaceShell } from "../../workspace-shell";
import WorkspaceView from "../../workspace-view";
import OfficeWorkbench from "../../office/workbench";
import type { Layer, LayerExtent, WorkspaceMapCatalog } from "../../office/types";

type FeatureSearch = { items: { featureId: string }[] };
type FeatureMap = { items: ParcelMapFeature[] };

async function readOfficeCatalog(): Promise<WorkspaceMapCatalog> {
  const layers = await sessionRead<Layer[]>("layers");
  const primary = layers?.find(layer => layer.layerId === "cp_parcel") ?? layers?.[0];
  const extent = primary ? await sessionRead<LayerExtent>("layers/" + primary.layerId + "/extent") : null;
  return { layers: layers ?? [], primaryLayer: primary?.layerId ?? null, extent: extent?.bounds ?? null,
    unavailable: layers === null || Boolean(primary && !extent) };
}

type DraftComparison = {
  requestId: string; revision: number; scopeId: string; proposerId: string; spatialDecision: unknown;
  items: { featureId: string; operation: string; baseVersion: number; changedAttributes: string[];
    proposed: { attributes: { project_name: string | null } }; geometryChanged: boolean; sheetLinksChanged: boolean }[];
};

async function readWorkspace(role: WorkspaceRole, profile: Profile): Promise<WorkspaceData> {
  const [search, map, reviews, accounts] = await Promise.all([
    sessionRead<FeatureSearch>("features/search?q=MU%2020&pageSize=1"),
    sessionRead<FeatureMap>("layers/cp_parcel/features?bbox=649850,749850,651200,751200&limit=150"),
    role === "review" || role === "editor" ? sessionRead<ReviewSummary[]>("review/requests?pageSize=12") : [],
    role === "admin" ? sessionRead<AccountSummary[]>("admin/users") : [],
  ]);
  const first = search?.items[0];
  const parcel = first ? await sessionRead<Parcel>("features/" + first.featureId) : null;
  let draft: ProjectDraft | null = null;
  const candidate = role === "editor" && parcel && reviews?.find(row => row.status === "draft");
  if (candidate) {
    const detail = await sessionRead<DraftComparison>("review/requests/" + candidate.requestId);
    const item = detail?.items[0];
    if (detail?.proposerId === profile.id && !detail.spatialDecision && detail.items.length === 1
      && item?.featureId === parcel?.featureId && item.operation === "update" && !item.geometryChanged
      && !item.sheetLinksChanged && item.changedAttributes.length === 1 && item.changedAttributes[0] === "project_name") {
      draft = { requestId: detail.requestId, revision: detail.revision, scopeId: detail.scopeId,
        project: item.proposed.attributes.project_name, baseVersion: item.baseVersion };
    }
  }
  return {
    parcel, features: map?.items ?? [], reviews: reviews ?? [], accounts: accounts ?? [], draft,
    unavailable: !search || !map || !reviews || !accounts || Boolean(first && !parcel),
  };
}

export default async function RoleWorkspace({ params }: { params: Promise<{ role: string }> }) {
  const { role: requested } = await params;
  const { roles, profile } = await requireWorkspace(requested);
  const role = requested as WorkspaceRole;
  if (role === "office") {
    const [catalog, preferences] = await Promise.all([readOfficeCatalog(), cookies()]);
    const saved = Number(preferences.get(shareCookie(role))?.value);
    return <WorkspaceShell roles={roles} profile={profile}>
      <OfficeWorkbench catalog={catalog} profile={profile}
        initialShare={Number.isFinite(saved) ? clampShare(saved) : workspaceShare(role)} />
    </WorkspaceShell>;
  }
  const [data, preferences] = await Promise.all([readWorkspace(role, profile), cookies()]);
  const savedShare = Number(preferences.get(shareCookie(role))?.value);
  const initialShare = Number.isFinite(savedShare) ? clampShare(savedShare) : workspaceShare(role);
  return <WorkspaceShell roles={roles} profile={profile}>
    <WorkspaceView key={role} role={role} profile={profile} data={data} initialShare={initialShare} />
  </WorkspaceShell>;
}
