import type { Parcel, ParcelMapFeature } from "../lib/workspace";

export type Layer = { layerId: string; label: string; geometryType: string; srid: number; style?: { stroke?: string; imported?: boolean } };
export type Bounds = [number, number, number, number];
export type LayerExtent = { srid: number; bounds: Bounds | null };
export type FeatureResult = {
  featureId: string;
  layerId: string;
  label: string;
  district: string | null;
  project: string | null;
  scopeCode?: string | null;
  businessId?: string | null;
  areaSqM?: number | null;
  developer?: string | null;
  statusId?: number | null;
};
export type SearchPage = { total: number; items: FeatureResult[] };
export type MapResponse = { srid: number; items: ParcelMapFeature[] };
export type PendingRemoval = { removalId: string; requestedBy: string; requestedAt: string; reason: string };
export type FeatureDetails = Parcel & {
  geometry: ParcelMapFeature["geometry"] | null;
  pendingRemoval?: PendingRemoval | null;
};
export type ApprovedVersion = {
  version: number;
  operation: string;
  approvedAt: string;
  details?: string | null;
  actorName?: string | null;
};
export type Dictionary = { fields: { name: string; label: string; domain: string | null }[];
  domains: { domain: string; code: number; label: string }[] };
export type DocumentVersion = {
  documentId: string; versionNo: number; title: string; sizeBytes: number; uploadedAt: string;
  originalFilename: string; contentType: string; documentDate: string | null;
  ticketId: string | null; mirrorStatus: string | null;
};

export type InspectDocumentPayload =
  | { kind: "embed"; filename: string; contentType?: string }
  | { kind: "spreadsheet"; filename: string; sheets: { name: string; columns: string[]; rows: (string | null)[][] }[] }
  | { kind: "document"; filename: string; paragraphs: string[] }
  | { kind: "text"; filename: string; text: string }
  | { kind: "card"; filename: string; contentType?: string; extension?: string; sizeBytes?: number };

export type WorkspaceMapCatalog = {
  layers: Layer[];
  primaryLayer: string | null;
  extent: Bounds | null;
  unavailable: boolean;
};
