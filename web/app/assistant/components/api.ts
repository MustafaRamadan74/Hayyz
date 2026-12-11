import { toast } from "sonner";

export async function fetchCsrfToken(signal?: AbortSignal): Promise<string> {
  const csrf = await fetch("/api/v1/auth/csrf", { cache: "no-store", signal });
  if (!csrf.ok) throw new Error("CSRF token unavailable.");
  const { token } = (await csrf.json()) as { token: string };
  return token;
}

export async function apiJson<T>(
  path: string,
  options: {
    method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE";
    body?: unknown;
    signal?: AbortSignal;
  } = {},
): Promise<T> {
  const method = options.method ?? "GET";
  const headers: Record<string, string> = {};
  if (method !== "GET") {
    headers["X-CSRF-Token"] = await fetchCsrfToken(options.signal);
    if (options.body !== undefined) {
      headers["Content-Type"] = "application/json";
    }
  }
  const response = await fetch(`/api/v1/${path}`, {
    method,
    headers,
    cache: "no-store",
    body: options.body !== undefined ? JSON.stringify(options.body) : undefined,
    signal: options.signal,
  });
  if (!response.ok) {
    const err = await response.json().catch(() => null);
    throw new Error(err?.detail || err?.message || `HTTP ${response.status}`);
  }
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}

export async function apiUploadForm<T>(path: string, form: FormData, method: "POST" | "PUT" = "POST"): Promise<T> {
  const token = await fetchCsrfToken();
  const response = await fetch(`/api/v1/${path}`, {
    method,
    headers: { "X-CSRF-Token": token },
    body: form,
  });
  if (!response.ok) {
    const err = await response.json().catch(() => null);
    throw new Error(err?.detail || err?.message || `HTTP ${response.status}`);
  }
  return (await response.json()) as T;
}

export async function downloadBlobWithProgress(
  url: string,
  filename: string,
  loadingMessage: string,
  successMessage: string,
  errorMessage: string,
): Promise<void> {
  const toastId = toast.loading(loadingMessage);
  try {
    const response = await fetch(url, { cache: "no-store" });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    const blob = await response.blob();
    if (blob.size === 0) throw new Error("Empty file");
    const objectUrl = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = objectUrl;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(objectUrl), 2500);
    toast.success(successMessage, { id: toastId });
  } catch {
    toast.error(errorMessage, { id: toastId });
  }
}
