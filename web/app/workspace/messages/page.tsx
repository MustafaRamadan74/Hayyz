import { requireWorkspace } from "../../lib/session";
import { WorkspaceShell } from "../../workspace-shell";
import { MessagesPanel } from "../../workspace-view";

export default async function Messages() {
  const { profile, roles } = await requireWorkspace();
  return <WorkspaceShell profile={profile} roles={roles}><MessagesPanel /></WorkspaceShell>;
}
