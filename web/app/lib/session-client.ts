export async function sessionPost(path: string, body?: object, method: "POST" | "PUT" = "POST", signal?: AbortSignal) {
  const token = await requestToken(signal);
  return fetch("/api/v1/" + path, {
    method,
    headers: { "Content-Type": "application/json", "X-CSRF-Token": token },
    body: body === undefined ? undefined : JSON.stringify(body),
    signal,
  });
}

export class ApiProblem extends Error {
  constructor(public readonly status: number, message: string, public readonly current?: unknown) { super(message); }
}

export async function sessionWrite<T>(path: string, body?: object, method: "POST" | "PUT" = "POST"): Promise<T> {
  const response = await sessionPost(path, body, method);
  if (response.status === 204) return null as T;
  if (response.ok) return response.json() as Promise<T>;
  const problem = await response.json().catch(() => null);
  const errors = Array.isArray(problem?.errors) ? problem.errors.join(", ") : undefined;
  throw new ApiProblem(response.status, problem?.detail || problem?.message || errors || problem?.title || "HTTP " + response.status,
    problem?.current);
}

async function requestToken(signal?: AbortSignal) {
  const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store", signal });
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
