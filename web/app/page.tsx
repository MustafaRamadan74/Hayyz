import { redirect } from "next/navigation";
import { readProfile } from "./lib/session";
import { permittedRoles } from "./lib/workspace";

export const dynamic = "force-dynamic";

export default async function Home() {
  const profile = await readProfile();
  if (profile && permittedRoles(profile).length > 0) {
    redirect("/workspace");
  }
  redirect("/sign-in");
}
