import { readProfile } from "./lib/session";
import { permittedRoles } from "./lib/workspace";
import { NotFoundView } from "./public-workspace";

export const dynamic = "force-dynamic";

export default async function NotFoundPage() {
  const profile = await readProfile();
  const signedIn = Boolean(profile && permittedRoles(profile).length > 0);
  return <NotFoundView signedIn={signedIn} />;
}
