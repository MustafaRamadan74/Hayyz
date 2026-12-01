import type { NextRequest } from "next/server";

type ProxyContext = { params: Promise<{ endpoint: string[] }> };

async function proxy(request: NextRequest, { params }: ProxyContext) {
  const { endpoint } = await params;
  if (endpoint.some(part => part === "." || part === ".." || !/^[a-zA-Z0-9_.-]+$/.test(part))) {
    return new Response(null, { status: 404 });
  }
  const origin = process.env.HAYYIZ_API_ORIGIN ?? "http://127.0.0.1:5080";
  const target = new URL("/api/v1/" + endpoint.map(encodeURIComponent).join("/"), origin);
  target.search = request.nextUrl.search;
  const headers = new Headers();
  for (const name of ["cookie", "content-type", "accept", "x-csrf-token", "idempotency-key"]) {
    const value = request.headers.get(name);
    if (value) headers.set(name, value);
  }
  if (process.env.HAYYIZ_PUBLIC_HTTPS === "1") headers.set("x-forwarded-proto", "https");
  const options: RequestInit & { duplex?: "half" } = {
    method: request.method, headers, cache: "no-store", redirect: "manual",
    signal: request.signal,
  };
  if (request.body && request.method !== "GET" && request.method !== "HEAD") {
    options.body = request.body;
    options.duplex = "half";
  }
  try {
    const upstream = await fetch(target, options);
    const output = new Headers({ "cache-control": "no-store" });
    for (const name of ["content-type", "content-language", "content-disposition", "x-content-type-options", "retry-after", "server-timing"]) {
      const value = upstream.headers.get(name);
      if (value) output.set(name, value);
    }
    for (const cookie of upstream.headers.getSetCookie()) output.append("set-cookie", cookie);
    const location = upstream.headers.get("location");
    if (location) {
      const redirected = new URL(location, target);
      if (redirected.origin === target.origin && redirected.pathname.startsWith("/api/v1/"))
        output.set("location", redirected.pathname + redirected.search);
    }
    return new Response(upstream.body, { status: upstream.status, headers: output });
  } catch {
    return Response.json({ title: "The Hayyiz API is unavailable" }, { status: 502, headers: { "cache-control": "no-store" } });
  }
}

export { proxy as GET, proxy as HEAD, proxy as POST, proxy as PUT, proxy as PATCH, proxy as DELETE };
