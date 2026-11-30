import { redirect } from "next/navigation";
import { requireWorkspace } from "../lib/session";
import { rolePath } from "../lib/workspace";

export default async function WorkspaceIndex() {
  const { roles } = await requireWorkspace();
  redirect(rolePath(roles[0]));
}
