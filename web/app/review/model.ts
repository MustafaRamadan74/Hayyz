import type { ImportDecision } from "../imports/model";
export type Status = "draft" | "submitted" | "approved" | "rejected";
export type Values = Record<string, unknown>;
export type ReviewSummary = {
  requestId: string; proposerId: string; scopeId: string; status: Status; revision: number;
  createdAt: string; submittedAt: string | null; supersedesRequestId: string | null;
  submittedBy: string; parcelLabels: string[]; districts: string[]; requestType: string;
  changedFields: string[]; areaDeltaSqM: number | null; sourceFilename: string | null; sourceVersion: number | null;
};
type Snapshot = { attributes: Values | null; geometryEwkbHex: string | null; sheetRowIds: string[]; archived?: boolean };
export type ReviewItem = {
  itemId: string; layerId: string; featureId: string | null; publishedFeatureId: string | null; label?: string;
  operation: "update" | "archive" | "create"; baseVersion: number | null; currentVersion: number | null;
  base: Snapshot | null; proposed: Snapshot; current: Snapshot | null; stale: boolean;
  changedAttributes: string[]; geometryChanged: boolean; sheetLinksChanged: boolean;
};
export type ReviewRecord = Pick<ReviewSummary, "requestId" | "proposerId" | "scopeId" | "status" | "revision" | "createdAt" | "submittedAt" | "supersedesRequestId"> & {
  reviewerId: string | null; decidedAt: string | null; decisionReason: string | null; items: ReviewItem[];
  importDecision?: ImportDecision | null;
  ticketId?: string | null;
  spatialDecision: { operation: string; details: unknown; lineage: { parentFeatureId: string; childFeatureId: string }[] } | null;
};
export type ReviewEvidence = {
  documents: { featureId: string; documentId: string; title: string; versionNo: number; filename: string; contentType: string }[];
  sheetRows: { sheetRowId: string; sheetName: string; sourceRowKey: string; values: Values }[];
  officialSources?: { ticketId: string; documentId: string; versionNo: number; filename: string; contentType: string; sourceIsCurrent: boolean }[];
};
export const requestPath = (id: string) => "review/requests/" + id;
export const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
export function itemLabel(item: ReviewItem) {
  const attrs = item.proposed.attributes ?? item.base?.attributes;
  return String(item.label ?? attrs?.parcel_number ?? attrs?.name ?? item.featureId?.slice(0, 8) ?? item.itemId.slice(0, 8));
}
export function idLabel(id: string) { return id.slice(0, 8); }
