import "server-only";
import { cache } from "react";
import { cookies } from "next/headers";
import { redirect } from "next/navigation";
import { permittedRoles, rolePath, type Profile, type WorkspaceRole } from "./workspace";

const path = (route: string) => new URL("/api/v1/" + route,
  process.env.HAYYIZ_API_ORIGIN ?? "http://127.0.0.1:5080");

export async function sessionRead<T>(route: string): Promise<T | null> {
  const value = (await cookies()).get("hayyiz_session")?.value;
  if (!value || !/^[a-zA-Z0-9_-]+$/.test(value)) return null;
  try {
    const response = await fetch(path(route), {
      headers: { Cookie: "hayyiz_session=" + value },
      cache: "no-store", signal: AbortSignal.timeout(5000),
    });
    return response.ok ? await response.json() as T : null;
  } catch {
    return null;
  }
}

export const readProfile = cache(() => sessionRead<Profile>("me"));

export async function requireWorkspace(requested?: string) {
  const profile = await readProfile();
  if (!profile) redirect("/sign-in");
  const roles = permittedRoles(profile);
  if (roles.length === 0) redirect("/sign-in?reason=role");
  if (requested && !roles.includes(requested as WorkspaceRole)) redirect(rolePath(roles[0]));
  return { profile, roles };
}
