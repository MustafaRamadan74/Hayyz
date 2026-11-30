export const workspaceRoles = {
  editor: "GIS Editor",
  office: "Administrative Officer",
  review: "GIS Reviewer",
  admin: "System Administrator",
} as const;

export type WorkspaceRole = keyof typeof workspaceRoles;
export type Locale = "en" | "ar";
export type Theme = "dark" | "light";
export const workspaceOrder: WorkspaceRole[] = ["editor", "office", "review", "admin"];

export type Profile = {
  id: string;
  userName: string;
  roles: string[];
  grants: { layerId: string; scopeId: string; scopeCode: string; action: string }[];
};

export type Parcel = {
  featureId: string;
  layerId: string;
  label: string;
  district: string | null;
  project: string | null;
  srid: number;
  version: number;
  attributes: Record<string, unknown>;
};

export type ParcelGeometry = { type: string; coordinates: unknown };
export type ParcelMapFeature = { featureId: string; geometry: ParcelGeometry };
export type ReviewSummary = { requestId: string; status: string; createdAt: string };
export type ProjectDraft = { requestId: string; revision: number; scopeId: string; project: string | null; baseVersion: number };
export type AccountSummary = { id: string; userName: string; active: boolean; roles: string[] };
export type WorkspaceData = {
  parcel: Parcel | null;
  features: ParcelMapFeature[];
  reviews: ReviewSummary[];
  accounts: AccountSummary[];
  draft: ProjectDraft | null;
  unavailable: boolean;
};

export const workspaceShare = (role: WorkspaceRole) => role === "editor" ? 70 : 30;
export const shareCookie = (role: WorkspaceRole) => "hayyiz_map_" + role;
export const clampShare = (value: number) => Math.round(Math.max(25, Math.min(75, value)));
export const permittedRoles = (profile: Profile) =>
  workspaceOrder.filter(role => profile.roles.includes(workspaceRoles[role]));
export const rolePath = (role: WorkspaceRole) => "/workspace/" + role;

export function textDirection(value: string): "ltr" | "rtl" {
  for (const letter of value) {
    if (/\p{Letter}/u.test(letter) && /\p{Script_Extensions=Arabic}/u.test(letter)) return "rtl";
  }
  return "ltr";
}
