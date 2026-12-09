
import type { ParcelGeometry } from "../lib/workspace";

export type Status = "queued" | "parsing" | "preview_ready" | "submitted" | "published" | "rejected" | "failed";
export type SourceField = { name: string; type: string };
export type Row = { sourceRow: number; source: Record<string, unknown>; mapped: Record<string, unknown> | null;
  geometry: ParcelGeometry | null; status: "ready" | "rejected" | "duplicate"; errors: string[]; matchedFeatureId?: string | null };
export type Staging = {
  jobId: string; filename: string; requestedBy: string; scopeId: string; authorityLayerId: string;
  targetLayerId: string | null; layerKey: string | null; layerName: string | null; stroke: string | null;
  inheritReaders: boolean; replaceMatching?: boolean; status: Status; sourceCrs: string | null; encoding: string | null;
  geometryType: string | null; droppedDimensions: boolean; total: number | null; revision: number;
  configured: boolean; fields: SourceField[]; mapping: Record<string, string>; keyField: string | null; labelField: string | null;
  errors: string[] | null; reviewId: string | null; publishedLayerId: string | null; accepted: number; rejected: number; duplicate: number;
  replacing?: number;
};
export type ImportDecision = {
  jobId: string; name: string; layerId: string; authorityLayerId: string; createsLayer: boolean; geometryType: string;
  total: number; accepted: number; rejected: number; duplicate: number; mapping: Record<string, string>;
};
export const jobPath = (id: string) => "imports/" + id;
export const jobLink = (id: string) => "/workspace/imports?job=" + id;
