import { requireWorkspace } from "../../lib/session";
import { primaryParcelRole } from "../../lib/workspace";
import { WorkspaceShell } from "../../workspace-shell";
import Inbox, { type FeatureLink } from "./inbox";

const uuid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;

export default async function Messages({ searchParams }: {
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}) {
  const { profile, roles } = await requireWorkspace();
  const { featureId, documentId, versionNo, user, conversation } = await searchParams;
  let link: FeatureLink | undefined;
  if (typeof featureId === "string" && uuid.test(featureId) && typeof documentId === "string" && uuid.test(documentId)
    && typeof versionNo === "string" && /^[1-9]\d{0,9}$/.test(versionNo) && Number(versionNo) <= 2147483647) {
    link = { featureId, documentId, versionNo: Number(versionNo) };
  }
  const initialUser = typeof user === "string" && uuid.test(user) ? user : undefined;
  const initialConversation = typeof conversation === "string" && uuid.test(conversation) ? conversation : undefined;
  return <WorkspaceShell profile={profile} roles={roles}>
    <Inbox key={link ? documentId + ":" + versionNo : "inbox"} actor={profile.id} parcelRole={primaryParcelRole(roles)}
      initialLink={link} initialUser={initialUser} initialConversation={initialConversation} />
  </WorkspaceShell>;
}
