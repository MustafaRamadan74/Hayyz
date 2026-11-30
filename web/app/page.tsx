import { readReference } from "./lib/api";
import { PublicReference } from "./public-workspace";

export const dynamic = "force-dynamic";

export default async function Home() {
  const apiOrigin = process.env.HAYYIZ_PUBLIC_API_ORIGIN ?? "http://127.0.0.1:5080";
  return <PublicReference reference={await readReference()} apiOrigin={apiOrigin} />;
}
