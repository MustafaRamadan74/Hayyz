import { redirect } from "next/navigation";
import { readProfile } from "../lib/session";
import { permittedRoles } from "../lib/workspace";
import { readReference } from "../lib/api";
import { SignInFrame } from "../public-workspace";

export default async function SignInPage({ searchParams }: { searchParams: Promise<{ reason?: string }> }) {
  const [{ reason }, profile] = await Promise.all([searchParams, readProfile()]);
  if (profile && permittedRoles(profile).length) redirect("/workspace");
  const notice = reason === "role" ? "noRole" : reason === "password" ? "passwordChanged" : undefined;
  return <SignInFrame reference={await readReference()} notice={notice} />;
}
