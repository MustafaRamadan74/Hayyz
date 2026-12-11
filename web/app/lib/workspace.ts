export const workspaceRoles = {
  editor: "GIS Editor",
  office: "Administrative Officer",
  review: "GIS Reviewer",
  admin: "System Administrator",
  planning: "Planning Sector Engineer",
  board: "Board Member",
} as const;

export type WorkspaceRole = keyof typeof workspaceRoles;
export type Locale = "en" | "ar";
export type Theme = "dark" | "light";
export const workspaceOrder: WorkspaceRole[] = ["editor", "office", "review", "admin", "planning", "board"];
export const managedFields = new Set(["OBJECTID", "Shape", "geom_Area", "geom_Length", "Shape_Area", "Shape_Length",
  "ID_sheets", "id", "feature_id", "layer_id"]);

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
export type AccountSummary = { id: string; userName: string; active: boolean; roles: string[] };

export const workspaceShare = (role: WorkspaceRole) => role === "editor" ? 70 : 30;
export const shareCookie = (role: WorkspaceRole) => "acud_map_" + role;
export const clampShare = (value: number) => Math.round(Math.max(25, Math.min(75, value)));
export const permittedRoles = (profile: Profile) =>
  workspaceOrder.filter(role => profile.roles.includes(workspaceRoles[role]));
export const rolePath = (role: WorkspaceRole) => "/workspace/" + role;
export const canOpenDashboard = (roles: WorkspaceRole[]) => roles.some(r => r !== "editor" && r !== "admin");
export const canUseAssistant = (profile: Profile) => profile.grants.some(allowed =>
  allowed.action === "UseAssistant" && profile.grants.some(visible =>
    visible.action === "View" && visible.layerId === allowed.layerId && visible.scopeId === allowed.scopeId));
export const primaryParcelRole = (roles: WorkspaceRole[]): WorkspaceRole =>
  roles.find(r => r === "office" || r === "planning" || r === "board" || r === "editor") ?? roles[0];

export function textDirection(value: string): "ltr" | "rtl" {
  for (const letter of value) {
    if (/\p{Letter}/u.test(letter) && /\p{Script_Extensions=Arabic}/u.test(letter)) return "rtl";
  }
  return "ltr";
}
