import "server-only";

export type ReferenceGeometry = { wkt: string; srid: number; areaSquareMetres: number };

export async function readReference(): Promise<ReferenceGeometry | null> {
  const origin = process.env.HAYYIZ_API_ORIGIN ?? "http://127.0.0.1:5080";
  try {
    const response = await fetch(new URL("/api/v1/system/reference-geometry", origin), {
      cache: "no-store", signal: AbortSignal.timeout(5000)
    });
    return response.ok ? await response.json() as ReferenceGeometry : null;
  } catch {
    return null;
  }
}
