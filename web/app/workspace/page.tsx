import { redirect } from "next/navigation";
import { requireWorkspace } from "../lib/session";
import { primaryParcelRole, rolePath } from "../lib/workspace";

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export default async function WorkspaceIndex({ searchParams }: {
  searchParams: Promise<{ feature?: string | string[] }>;
}) {
  const [{ roles }, query] = await Promise.all([requireWorkspace(), searchParams]);
  const feature = typeof query.feature === "string" && UUID.test(query.feature) ? query.feature : undefined;
  if (feature) {
    redirect(rolePath(primaryParcelRole(roles)) + "?feature=" + feature);
  }
  const landing = roles[0];
  redirect(landing === "board" ? "/workspace/dashboard" : rolePath(landing));
}
