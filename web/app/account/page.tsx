import { requireWorkspace } from "../lib/session";
import { WorkspaceShell } from "../workspace-shell";
import { AccountPanel } from "../sign-in/session-panel";

export default async function Account() {
  const { profile, roles } = await requireWorkspace();
  return <WorkspaceShell profile={profile} roles={roles}><AccountPanel profile={profile} /></WorkspaceShell>;
}
