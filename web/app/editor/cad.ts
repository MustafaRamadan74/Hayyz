import type { Point, SnapRules } from "./model";

export const drawingUnits = { m: 1, mm: .001, cm: .01, ft: .3048, in: .0254 };
export type DrawingUnit = keyof typeof drawingUnits;
export type CadLayer = { name: string; paths: Point[][]; labels?: { text: string; position: Point }[] };
export type CadDrawing = {
  format: "ASCII DXF" | "DWG R2000"; declaredUnits: DrawingUnit | null; projected: boolean;
  ignored: number; layers: CadLayer[];
};
export type CadOverlay = {
  owner: string; layers: CadLayer[]; raw: boolean; visible: boolean; opacity: number;
  snap: SnapRules[string]; fit: number; pick: { point: (point: Point) => void } | null;
  source?: { documentId: string; versionNo: number };
  alignment?: CadAlignment;
  selection?: { keys: string[]; toggle: (key: string) => void };
};
export type CadAlignment = {
  documentId: string; versionNo: number; method: "local" | "epsg"; units: string; sourceSrid?: number;
  cadPoints?: number[]; gridPoints?: number[]; layers: string[];
};
export type TraceMode = "edge" | "long-edge" | "perimeter";
export type Anchor = { segment: number; point: Point; distance: number };

export function alignCad(layers: CadLayer[], units: DrawingUnit, cad: [Point, Point], grid: [Point, Point]) {
  const [[cx, cy], [cx2, cy2]] = cad;
  const [[gx, gy], [gx2, gy2]] = grid;
  const source = Math.hypot(cx2 - cx, cy2 - cy) * drawingUnits[units];
  const target = Math.hypot(gx2 - gx, gy2 - gy);
  if (!Number.isFinite(source) || !Number.isFinite(target) || source < .001 || target < .001) return "coincident";
  if (Math.abs(source - target) > Math.max(.02, target * .02)) return "units";
  const angle = Math.atan2(gy2 - gy, gx2 - gx) - Math.atan2(cy2 - cy, cx2 - cx);
  const scale = target / (source / drawingUnits[units]);
  const cos = Math.cos(angle) * scale, sin = Math.sin(angle) * scale;
  const transform = ([x, y]: Point): Point => [gx + (x - cx) * cos - (y - cy) * sin,
    gy + (x - cx) * sin + (y - cy) * cos];
  const aligned = layers.map(layer => ({ ...layer, paths: layer.paths.map(path => path.map(transform)), labels: layer.labels?.map(label => ({ ...label, position: transform(label.position) })) }));
  if (aligned.some(layer => layer.paths.some(path => path.some(point => point.some(value =>
    !Number.isFinite(value) || Math.abs(value) > 1e10))))) return "outside";
  return aligned;
}

const equal = (a: Point, b: Point) => Math.hypot(a[0] - b[0], a[1] - b[1]) < 1e-7;

export function isClosed(path: Point[]) {
  return path.length >= 4 && equal(path[0], path[path.length - 1]);
}

export function cadAnchor(path: Point[], [x, y]: Point, tolerance: number) {
  let anchor: Anchor | undefined;
  let vertex: Anchor | undefined;
  path.forEach((point, segment) => {
    const distance = Math.hypot(x - point[0], y - point[1]);
    if (distance <= tolerance && (!vertex || distance < vertex.distance)) vertex = { point, segment, distance };
  });
  if (vertex) return vertex;
  for (let i = 0; i < path.length - 1; i++) {
    const [ax, ay] = path[i], [bx, by] = path[i + 1];
    const dx = bx - ax, dy = by - ay;
    const length = dx * dx + dy * dy;
    if (!length) continue;
    const ratio = Math.min(1, Math.max(0, ((x - ax) * dx + (y - ay) * dy) / length));
    const point: Point = [ax + dx * ratio, ay + dy * ratio];
    const distance = Math.hypot(x - point[0], y - point[1]);
    if (distance <= tolerance && (!anchor || distance < anchor.distance)) anchor = { point, segment: i + ratio, distance };
  }
  return anchor;
}

export function traceCad(path: Point[], start: Anchor, end: Anchor, longEdge: boolean): Point[] {
  if (equal(start.point, end.point)) return [];
  const steps = path.length - 1;
  function forward(from: Anchor, to: Anchor, wrap: boolean) {
    const stop = to.segment + (wrap && to.segment < from.segment ? steps : 0);
    const result = [from.point];
    for (let i = Math.floor(from.segment) + 1; i < stop; i++) result.push(path[i % steps]);
    result.push(to.point);
    return result.filter((point, index) => index === 0 || !equal(point, result[index - 1]));
  }
  const closed = isClosed(path);
  if (!closed) return start.segment < end.segment ? forward(start, end, false) : forward(end, start, false).reverse();
  const a = forward(start, end, true), b = forward(end, start, true).reverse();
  const length = (points: Point[]) => points.reduce((m, point, i) => i ?
    m + Math.hypot(point[0] - points[i - 1][0], point[1] - points[i - 1][1]) : m, 0);
  return (length(a) > length(b)) === longEdge ? a : b;
}

function ringArea(ring: Point[]) {
  let sum = 0;
  for (let i = 0; i < ring.length - 1; i++) {
    sum += ring[i][0] * ring[i + 1][1] - ring[i + 1][0] * ring[i][1];
  }
  return Math.abs(sum) / 2;
}

export function extractCadPolygons(layers: CadLayer[]): { layerName: string; wkt: string }[] {
  const polygons: { layerName: string; wkt: string }[] = [];
  for (const layer of layers) {
    for (const rawPath of layer.paths) {
      if (rawPath.length < 3) continue;
      const cleaned: Point[] = [];
      for (const pt of rawPath) {
        if (!Number.isFinite(pt[0]) || !Number.isFinite(pt[1])) continue;
        const prev = cleaned[cleaned.length - 1];
        if (!prev || Math.hypot(pt[0] - prev[0], pt[1] - prev[1]) >= 1e-6) {
          cleaned.push([pt[0], pt[1]]);
        }
      }
      if (cleaned.length < 4 && !(cleaned.length === 3 && !equal(cleaned[0], cleaned[cleaned.length - 1]))) continue;
      const first = cleaned[0];
      const last = cleaned[cleaned.length - 1];
      const closeGap = Math.hypot(first[0] - last[0], first[1] - last[1]);
      if (closeGap > 0.05) continue;
      const ring = closeGap < 1e-7
        ? [...cleaned.slice(0, -1), first]
        : [...cleaned, first];
      if (ring.length < 4 || ringArea(ring) < 0.1) continue;
      const coords = ring.map(([x, y]) => `${x.toFixed(4)} ${y.toFixed(4)}`).join(", ");
      polygons.push({ layerName: layer.name, wkt: `POLYGON((${coords}))` });
    }
  }
  return polygons;
}
