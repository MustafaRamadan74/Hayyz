import type { Parcel, ParcelMapFeature } from "../lib/workspace";

export type Layer = { layerId: string; label: string; geometryType: string; srid: number; style?: { stroke?: string; imported?: boolean } };
export type Bounds = [number, number, number, number];
export type LayerExtent = { srid: number; bounds: Bounds | null };
export type FeatureResult = { featureId: string; layerId: string; label: string; district: string | null; project: string | null };
export type SearchPage = { total: number; items: FeatureResult[] };
export type MapResponse = { srid: number; items: ParcelMapFeature[] };
export type FeatureDetails = Parcel & { geometry: ParcelMapFeature["geometry"] | null };
export type ApprovedVersion = {
  version: number;
  operation: string;
  approvedAt: string;
  details?: string | null;
  actorName?: string | null;
};
export type SheetRow = { sheetId: string; sheetName: string; sourceRowKey: string; values: Record<string, unknown> };
export type Dictionary = { fields: { name: string; label: string; domain: string | null }[];
  domains: { domain: string; code: number; label: string }[] };
export type DocumentVersion = {
  documentId: string; versionNo: number; title: string; sizeBytes: number; uploadedAt: string;
  originalFilename: string; contentType: string; documentDate: string | null;
  ticketId: string | null; mirrorStatus: string | null;
};

export type WorkspaceMapCatalog = {
  layers: Layer[];
  primaryLayer: string | null;
  extent: Bounds | null;
  unavailable: boolean;
};
