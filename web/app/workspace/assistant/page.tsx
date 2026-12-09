import { redirect } from "next/navigation";
import { requireWorkspace } from "../../lib/session";
import { canUseAssistant } from "../../lib/workspace";
import { WorkspaceShell } from "../../workspace-shell";
import AssistantWorkbench from "../../assistant/workbench";

export default async function AssistantPage() {
  const { profile, roles } = await requireWorkspace();
  if (!canUseAssistant(roles, profile)) {
    redirect("/workspace");
  }
  return (
    <WorkspaceShell profile={profile} roles={roles}>
      <AssistantWorkbench profile={profile} roles={roles} />
    </WorkspaceShell>
  );
}
