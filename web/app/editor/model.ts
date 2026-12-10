import GeoJSON from "ol/format/GeoJSON";
import WKB from "ol/format/WKB";
import WKT from "ol/format/WKT";
import type { FeatureDetails } from "../office/types";
import type { ParcelGeometry, Profile } from "../lib/workspace";
import type { ReviewRecord, ReviewSummary } from "../review/model";
import type { CadAlignment } from "./cad";
export { managedFields } from "../lib/workspace";
export { sessionWrite as write } from "../lib/session-client";

export const operations = ["attributes", "vertices", "reshape", "replace", "move", "rotate", "split",
  "merge", "shared", "draw", "archive", "multipart", "holes"] as const;
export type Operation = typeof operations[number];
export type Values = Record<string, unknown>;
type Source = { featureId: string; baseVersion: number };
export type Point = [number, number];
export type SnapMode = "vertex" | "edge" | "intersection";
export type SnapRules = Record<string, SnapMode | "off">;
export type Snap = { referenceFeatureId: string; referenceVersion: number; mode: SnapMode; target: { x: number; y: number } };

export type Command = {
  operation: Exclude<Operation, "shared">; layerId: string; scopeId: string; srid: number; sources: Source[];
  geometryWkt?: string; toolWkt?: string; basisWkt?: string; pathToReplace?: string; part?: number;
  toleranceMetres?: number; deltaX?: number; deltaY?: number; angleDegrees?: number; pivotX?: number;
  pivotY?: number; attributes?: Values; resultAttributes?: Values[];
  supersedesRequestId?: string;
  cadAlignment?: CadAlignment;
  vertex?: { part: number; ring: number; index: number; action: string; x?: number; y?: number;
    snapTo?: { referenceFeatureId: string; expectedVersion: number; mode: SnapMode; toleranceMetres: number } };
};

export type Boundary = { commands: [Command, Command]; confirmed: boolean; supersedesRequestId?: string; cadAlignment?: CadAlignment };
export type Edit = { command: Command } | { boundary: Boundary };
type Shape = {
  featureId: string | null; suggestedBusinessId?: string | null; geometryWkt: string | null;
  geometry: ParcelGeometry | null; attributes: Values; areaSquareMetres: number;
};
export type Preview = {
  beforeAreaSquareMetres: number; afterAreaSquareMetres: number; sourceAreas: number[];
  addedAreaSquareMetres?: number; removedAreaSquareMetres?: number;
  results: Shape[]; messages: { code: string; message: string; areaSquareMetres?: number }[]; attributeConflicts: string[];
  canCreateDraft: boolean;
};

export type DraftSummary = ReviewSummary;
export type Draft = Omit<ReviewRecord, "spatialDecision"> & {
  canUndo?: boolean;
  canRedo?: boolean;
  spatialDecision: { details: Partial<Preview> & { command?: Command; boundary?: Boundary;
    results?: Pick<Shape, "featureId" | "areaSquareMetres" | "suggestedBusinessId">[] } } | null;
};
export type Snapshot = { edit: Edit | null; preview: Preview; sources: FeatureDetails[] };

const wkb = new WKB({ hex: true });
const geojson = new GeoJSON();
const wkt = new WKT();

export function restore(draft: Draft, sources: FeatureDetails[]): Snapshot {
  const details = draft.spatialDecision?.details;
  const items = draft.items.filter(item => item.operation !== "archive");
  const base = editOrder(draft).flatMap(id => {
    const item = draft.items.find(candidate => candidate.featureId === id);
    const source = sources.find(candidate => candidate.featureId === id);
    if (!item?.base || !item.baseVersion) return source ? [source] : [];
    const attributes = item.base.attributes ?? {};
    const shape = item.base.geometryEwkbHex && wkb.readGeometry(item.base.geometryEwkbHex);
    const geometry = shape ? geojson.writeGeometryObject(shape) as ParcelGeometry : null;
    return [{ featureId: id, layerId: item.layerId, version: item.baseVersion, srid: source?.srid ?? 22992,
      attributes, label: String(attributes.parcel_number ?? attributes.name ?? source?.label ?? id),
      district: source?.district ?? null, project: source?.project ?? null, geometry }];
  });
  // Saved geometries come from the actual review items, including after a new browser session.
  const results = items.map(item => {
    const geometry = item.proposed.geometryEwkbHex ? wkb.readGeometry(item.proposed.geometryEwkbHex) : null;
    const metrics = details?.results?.find(result => item.featureId && result.featureId === item.featureId);
    const shape = geometry && geojson.writeGeometryObject(geometry) as ParcelGeometry;
    return { featureId: item.featureId, attributes: item.proposed.attributes ?? {}, geometry: shape,
      geometryWkt: geometry && wkt.writeGeometry(geometry), areaSquareMetres: metrics?.areaSquareMetres ?? area(geometry) };
  });
  results.sort((a, b) => base.findIndex(source => source.featureId === a.featureId)
    - base.findIndex(source => source.featureId === b.featureId));
  let edit: Edit | null = null;
  if (details?.boundary) edit = { boundary: { ...details.boundary, supersedesRequestId: undefined } };
  else if (details?.command) edit = { command: { ...details.command, supersedesRequestId: undefined } };
  else if (!details && items.length === 1 && items[0].operation === "update"
    && !items[0].geometryChanged && !items[0].sheetLinksChanged && sources[0]) {
    const item = items[0];
    edit = { command: { operation: "attributes", layerId: item.layerId, scopeId: draft.scopeId, srid: sources[0].srid,
      sources: [{ featureId: sources[0].featureId, baseVersion: item.baseVersion! }],
      attributes: Object.fromEntries(item.changedAttributes.map(key => [key, item.proposed.attributes?.[key]])) } };
  }
  const sourceAreas = details?.sourceAreas ?? base.map(source => area(source.geometry && geojson.readGeometry(source.geometry)));
  return { edit, sources: base, preview: {
    sourceAreas, beforeAreaSquareMetres: details?.beforeAreaSquareMetres ?? sourceAreas.reduce((sum, item) => sum + item, 0),
    afterAreaSquareMetres: details?.afterAreaSquareMetres ?? results.reduce((sum, shape) => sum + shape.areaSquareMetres, 0),
    addedAreaSquareMetres: details?.addedAreaSquareMetres, removedAreaSquareMetres: details?.removedAreaSquareMetres,
    results, messages: details?.messages ?? [], attributeConflicts: [], canCreateDraft: !draft.items.some(item => item.stale),
  } };
}

function area(shape: ReturnType<GeoJSON["readGeometry"]> | null): number {
  if (!shape || !("getArea" in shape) || typeof shape.getArea !== "function") return 0;
  return shape.getArea() as number;
}

export function scopesFor(profile: Profile, layer: string) {
  return profile.grants.filter(grant => grant.layerId === layer && grant.action === "ProposeEdit");
}

export function editOrder(draft: Draft) {
  const details = draft.spatialDecision?.details;
  const order = details?.boundary?.commands.flatMap(command => command.sources) ?? details?.command?.sources;
  return [...new Set(order?.map(source => source.featureId)
    ?? draft.items.flatMap(item => item.featureId ? [item.featureId] : []))];
}
