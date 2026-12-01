export async function sessionPost(path: string, body?: object, method: "POST" | "PUT" = "POST") {
  const token = await requestToken();
  return fetch("/api/v1/" + path, {
    method,
    headers: { "Content-Type": "application/json", "X-CSRF-Token": token },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
}

async function requestToken() {
  const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store" });
  if (!csrf.ok) throw new Error("Request token unavailable.");
  const { token } = await csrf.json() as { token: string };
  return token;
}

export async function sessionUpload(path: string, body: FormData, key: string) {
  const token = await requestToken();
  return fetch("/api/v1/" + path, {
    method: "POST",
    headers: { "X-CSRF-Token": token, "Idempotency-Key": key },
    body,
  });
}
