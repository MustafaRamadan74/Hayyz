export async function sessionPost(path: string, body?: object, method: "POST" | "PUT" = "POST") {
  const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store" });
  if (!csrf.ok) throw new Error("Request token unavailable.");
  const { token } = await csrf.json() as { token: string };
  return fetch("/api/v1/" + path, {
    method,
    headers: { "Content-Type": "application/json", "X-CSRF-Token": token },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
}
