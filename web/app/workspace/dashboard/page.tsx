import { redirect } from "next/navigation";
import { requireWorkspace } from "../../lib/session";
import { canOpenDashboard } from "../../lib/workspace";
import { WorkspaceShell } from "../../workspace-shell";
import DashboardWorkbench from "../../dashboard/workbench";

export default async function DashboardPage() {
  const { profile, roles } = await requireWorkspace();
  if (!canOpenDashboard(roles)) {
    redirect("/workspace");
  }
  return (
    <WorkspaceShell profile={profile} roles={roles}>
      <DashboardWorkbench profile={profile} roles={roles} />
    </WorkspaceShell>
  );
}
