"use client";

import { useEffect, useRef, useState } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import Feature from "ol/Feature";
import type Geometry from "ol/geom/Geometry";
import PointGeometry from "ol/geom/Point";
import LineString from "ol/geom/LineString";
import Polygon from "ol/geom/Polygon";
import MultiPolygon from "ol/geom/MultiPolygon";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import GeoJSON from "ol/format/GeoJSON";
import WKT from "ol/format/WKT";
import WKB from "ol/format/WKB";
import Interaction from "ol/interaction/Interaction";
import Draw from "ol/interaction/Draw";
import DragBox from "ol/interaction/DragBox";
import SnapInteraction from "ol/interaction/Snap";
import { ScaleLine } from "ol/control";
import { buffer, createEmpty, extend, isEmpty } from "ol/extent";
import { unByKey } from "ol/Observable";
import type { EventsKey } from "ol/events";
import { Circle, Fill, RegularShape, Stroke, Style, Text } from "ol/style";
import { Icon } from "../icons";
import {
  applyBasemapLayer,
  BasemapSwitcher,
  createBasemapLayer,
  createMapInteractions,
  ensureRedBeltProjection,
  middleMouseMapHandlers,
  useBasemapPreference,
} from "../lib/basemaps";
import { usePreferences } from "../preferences";
import { readOffice } from "../office/data";
import type { FeatureDetails, Bounds, MapResponse, WorkspaceMapCatalog } from "../office/types";
import type { ParcelGeometry } from "../lib/workspace";
import { editorCopy } from "./copy";
import type { Operation, Point, Preview, SnapRules } from "./model";
import { cadAnchor, isClosed, traceCad, type Anchor, type CadOverlay, type TraceMode } from "./cad";
import { cadCopy } from "./cad-copy";

const home: Bounds = [685950, 811150, 686700, 811580];
const geojson = new GeoJSON();
const wkt = new WKT();
const wkb = new WKB({ hex: true });
type Constraint = "parallel" | "perpendicular";
type PendingFeature = { layerId: string; geometryEwkbHex: string; label: string };

function projectOnLine(cursor: number[], origin: number[], unit: Point): Point {
  const t = (cursor[0] - origin[0]) * unit[0] + (cursor[1] - origin[1]) * unit[1];
  return [origin[0] + t * unit[0], origin[1] + t * unit[1]];
}
type Source = VectorSource<Feature<Geometry>>;
type Layer = VectorLayer<Source>;
type State = {
  map: OlMap;
  tileLayer: ReturnType<typeof createBasemapLayer>;
  layers: Map<string, Layer>;
  approved: Layer;
  pending: Layer;
  guide: Layer;
  proposed: Layer;
  sketch: Layer;
  markers: Layer;
  cad: Layer;
  anchors: Layer;
  snapIndicator: Layer;
};
export type SketchType = "LineString" | "Polygon" | "Point";

const vector = () => new VectorLayer({ source: new VectorSource<Feature<Geometry>>() });
function toFeature(geometry: ParcelGeometry | null, id?: string) {
  const shape = geometry && geojson.readGeometry(geometry);
  if (!shape) return [];
  const feature = new Feature(shape);
  if (id) feature.setId(id);
  return [feature];
}

function fit(state: State, bounds: number[]) {
  if (!isEmpty(bounds)) state.map.getView().fit(buffer(bounds, 8), { padding: [24, 24, 24, 24], maxZoom: 22 });
}

function parcelStrokeStyle(dark: boolean, strong: boolean) {
  return new Style({
    stroke: new Stroke({
      color: dark ? (strong ? "#ef4444" : "#94a3b8") : (strong ? "#dc2626" : "#475569"),
      width: strong ? 2.5 : 1.4,
      lineDash: strong ? [7, 4] : undefined,
    }),
    fill: new Fill({
      color: strong
        ? (dark ? "rgba(239, 68, 68, 0.14)" : "rgba(220, 38, 38, 0.10)")
        : (dark ? "rgba(148, 163, 184, 0.06)" : "rgba(71, 85, 105, 0.05)"),
    }),
    image: new Circle({ radius: 4, fill: new Fill({ color: dark ? "#ef4444" : "#dc2626" }) }),
  });
}

function extractSegments(geometry: Geometry | undefined): [Point, Point][] {
  if (!geometry) return [];
  const segs: [Point, Point][] = [];
  const pushRing = (pts: number[][]) => {
    for (let i = 0; i < pts.length - 1; i++) {
      const a = pts[i], b = pts[i + 1];
      if (a && b && (a[0] !== b[0] || a[1] !== b[1])) {
        segs.push([[a[0], a[1]], [b[0], b[1]]]);
      }
    }
  };
  if (geometry instanceof LineString) {
    pushRing(geometry.getCoordinates());
  } else if (geometry instanceof Polygon) {
    for (const ring of geometry.getCoordinates()) pushRing(ring);
  } else if (geometry instanceof MultiPolygon) {
    for (const poly of geometry.getCoordinates()) for (const ring of poly) pushRing(ring);
  }
  return segs;
}

function segmentIntersection(p1: Point, p2: Point, p3: Point, p4: Point): Point | null {
  const minAx = Math.min(p1[0], p2[0]) - 1e-6, maxAx = Math.max(p1[0], p2[0]) + 1e-6;
  const minAy = Math.min(p1[1], p2[1]) - 1e-6, maxAy = Math.max(p1[1], p2[1]) + 1e-6;
  if (Math.max(p3[0], p4[0]) < minAx || Math.min(p3[0], p4[0]) > maxAx) return null;
  if (Math.max(p3[1], p4[1]) < minAy || Math.min(p3[1], p4[1]) > maxAy) return null;

  const dx1 = p2[0] - p1[0], dy1 = p2[1] - p1[1];
  const dx2 = p4[0] - p3[0], dy2 = p4[1] - p3[1];
  const denom = dx1 * dy2 - dy1 * dx2;
  if (Math.abs(denom) < 1e-9) return null;
  const dx3 = p3[0] - p1[0], dy3 = p3[1] - p1[1];
  const t = (dx3 * dy2 - dy3 * dx2) / denom;
  const u = (dx3 * dy1 - dy3 * dx1) / denom;
  if (t >= -1e-6 && t <= 1 + 1e-6 && u >= -1e-6 && u <= 1 + 1e-6) {
    return [p1[0] + t * dx1, p1[1] + t * dy1];
  }
  return null;
}

function buildIntersectionFeatures(sources: (Source | null | undefined)[]): Feature<Geometry>[] {
  const segGroups: [Point, Point][][] = [];
  for (const src of sources) {
    if (!src) continue;
    for (const feat of src.getFeatures().slice(0, 120)) {
      const segs = extractSegments(feat.getGeometry());
      if (segs.length > 0 && segs.length <= 200) segGroups.push(segs);
    }
  }
  const seen = new Set<string>();
  const pts: Feature<Geometry>[] = [];
  for (let i = 0; i < segGroups.length; i++) {
    for (let j = i + 1; j < segGroups.length; j++) {
      for (const s1 of segGroups[i]) {
        for (const s2 of segGroups[j]) {
          const hit = segmentIntersection(s1[0], s1[1], s2[0], s2[1]);
          if (!hit) continue;
          const key = `${Math.round(hit[0] * 100)}:${Math.round(hit[1] * 100)}`;
          if (seen.has(key)) continue;
          seen.add(key);
          pts.push(new Feature(new PointGeometry(hit)));
          if (pts.length >= 1200) return pts;
        }
      }
    }
  }
  return pts;
}

const splitColors = [
  { fill: "rgba(239, 68, 68, 0.25)", stroke: "#ef4444" },
  { fill: "rgba(59, 130, 246, 0.25)", stroke: "#3b82f6" },
  { fill: "rgba(16, 185, 129, 0.25)", stroke: "#10b981" },
  { fill: "rgba(245, 158, 11, 0.25)", stroke: "#f59e0b" },
];

export default function EditMap({
  catalog,
  selected,
  layerId,
  scope,
  preview,
  rules,
  tolerance,
  drawing,
  sketchWkt,
  marker,
  box,
  selectMode = false,
  busy = false,
  operation,
  canEdit,
  lockedSelection,
  onSelect,
  onSketch,
  onCancel,
  onBoxToggle,
  onClearSelection,
  onToolSelect,
  onStylePreview,
  onSaveReview,
  selectedCount,
  cadTraceControl,
  cad,
  trace,
  onTrace,
}: {
  catalog: WorkspaceMapCatalog;
  selected: FeatureDetails[];
  layerId: string;
  scope: string;
  preview: Preview | undefined;
  rules: SnapRules;
  tolerance: number;
  drawing: SketchType | null;
  sketchWkt: string;
  marker: Point | null;
  box: boolean;
  selectMode?: boolean;
  busy?: boolean;
  operation: Operation;
  canEdit: boolean;
  lockedSelection: boolean;
  selectedCount: number;
  cadTraceControl?: {
    active: boolean;
    disabled: boolean;
    label: string;
    longEdge: boolean;
    showLongEdge: boolean;
    onToggle: () => void;
    onLongEdgeChange: (v: boolean) => void;
  } | null;
  onSelect: (ids: string[], toggle?: boolean) => void;
  onSketch: (value: string) => void;
  onCancel: () => void;
  onBoxToggle: () => void;
  onClearSelection: () => void;
  onToolSelect: (op: Operation) => void;
  onStylePreview: () => void;
  onSaveReview?: () => void;
  cad: CadOverlay | undefined;
  trace: TraceMode | null;
  onTrace: (wkt: string) => void;
}) {
  const { locale, theme, copy } = usePreferences();
  const [basemap, setBasemap] = useBasemapPreference();
  const labels = editorCopy(locale);
  const cadLabels = cadCopy(locale);
  const [bounds, setBounds] = useState<Bounds | null>(null);
  const [coordinates, setCoordinates] = useState("");
  const [error, setError] = useState(false);
  const [traceStatus, setTraceStatus] = useState("");
  const [reloadTick, setReloadTick] = useState(0);
  const [sketchStats, setSketchStats] = useState<{ vertices: number; measure: number } | null>(null);

  const [constraint, setConstraint] = useState<Constraint | null>(null);
  const [referencePicked, setReferencePicked] = useState(false);
  const alignment = useRef<{ mode: Constraint; unit?: Point } | null>(null);
  const selectedIds = useRef(new Set<string>());
  selectedIds.current = new Set(selected.map(row => row.featureId));
  const target = useRef<HTMLDivElement>(null);
  const current = useRef<State | null>(null);
  const draw = useRef<Draw | null>(null);
  const drawingActiveRef = useRef(false);
  drawingActiveRef.current = Boolean(drawing);
  const boxActiveRef = useRef(false);
  boxActiveRef.current = box;
  const cadView = useRef({ raw: false, fit: 0 });
  const raw = Boolean(cad?.raw);
  const cadVisible = Boolean(cad?.visible && cad.layers.length);
  const cadLayers = cad?.layers;
  const cadOpacity = cad?.opacity ?? 1;
  const cadSnap = cadVisible && !raw ? cad?.snap : undefined;
  const cadFit = cad?.fit ?? 0;
  const pick = cad?.pick;
  const viewLayers = catalog.layers.filter(layer =>
    layer.layerId === layerId || rules[layer.layerId] === "vertex" || rules[layer.layerId] === "edge" || rules[layer.layerId] === "intersection",
  ).map(layer => layer.layerId).join(",");

  useEffect(() => {
    const element = target.current;
    if (!element) return;
    const projection = ensureRedBeltProjection();
    const tileLayer = createBasemapLayer(basemap);
    const layers = new Map(catalog.layers.map(layer => [layer.layerId, vector()]));
    const approved = vector(), proposed = vector(), sketch = vector(), markers = vector(), cad = vector(), anchors = vector(), snapIndicator = vector();
    const pending = vector(), guide = vector();
    pending.setStyle(new Style({
      fill: new Fill({ color: "rgba(245, 158, 11, 0.22)" }),
      stroke: new Stroke({ color: "#b45309", width: 3, lineDash: [8, 5] }),
    }));
    guide.setStyle(new Style({ stroke: new Stroke({ color: "#06b6d4", width: 2, lineDash: [7, 5] }) }));
    const view = new View({
      projection,
      center: [686330, 811360],
      resolution: 2,
      minResolution: 0.025,
      maxResolution: 100000,
      enableRotation: false,
    });
    const map = new OlMap({
      target: element,
      view,
      layers: [tileLayer, ...layers.values(), cad, pending, approved, proposed, sketch, guide, markers, anchors, snapIndicator],
      interactions: createMapInteractions(() => drawingActiveRef.current, () => boxActiveRef.current),
      controls: [new ScaleLine({ units: "metric" })],
    });
    const state = { map, tileLayer, layers, approved, pending, guide, proposed, sketch, markers, cad, anchors, snapIndicator };
    current.current = state;

    function updateBounds() {
      const size = map.getSize();
      if (!size?.every(value => value > 0)) return;
      const next = view.calculateExtent(size).map(value => Math.round(value * 100) / 100) as Bounds;
      setBounds(old => (old?.every((value, index) => value === next[index]) ? old : next));
    }
    map.on("moveend", updateBounds);
    map.on("pointermove", event => {
      if (!event.dragging) setCoordinates(event.coordinate.map(value => value.toFixed(2)).join(" / "));
    });
    let frame = 0;
    const keys = view.on(["change:center", "change:resolution"], () => {
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(updateBounds);
    });
    let fitted = false;
    const observer = new ResizeObserver(() => {
      map.updateSize();
      if (!fitted && map.getSize()?.every(value => value > 0)) {
        fitted = true;
        fit(state, catalog.extent ?? home);
      }
      updateBounds();
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
      cancelAnimationFrame(frame);
      unByKey(keys);
      map.dispose();
      current.current = null;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [catalog]);

  useEffect(() => {
    if (current.current?.tileLayer) applyBasemapLayer(current.current.tileLayer, basemap);
  }, [basemap]);

  useEffect(() => {
    const refresh = () => setReloadTick(n => n + 1);
    window.addEventListener("acud:map-updated", refresh);
    return () => window.removeEventListener("acud:map-updated", refresh);
  }, []);

  useEffect(() => {
    const state = current.current;
    if (!state || !bounds) return;
    const visible = viewLayers ? viewLayers.split(",") : [];
    state.layers.forEach((layer, id) => layer.setVisible(!raw && visible.includes(id)));
    if (raw) return;
    const abort = new AbortController();
    const scopeQuery = scope ? "&scope=" + encodeURIComponent(scope) : "";
    const timer = setTimeout(async () => {
      const responses = await Promise.allSettled(visible.map(id => readOffice<MapResponse>(
        "layers/" + id + "/features?limit=500&bbox=" + bounds.join(",") + scopeQuery, abort.signal,
      )));
      if (abort.signal.aborted) return;
      setError(responses.some(response => response.status === "rejected"));
      responses.forEach((response, index) => {
        const source = state.layers.get(visible[index])?.getSource();
        source?.clear();
        if (response.status === "fulfilled") {
          source?.addFeatures(response.value.items.flatMap(item => toFeature(item.geometry, item.featureId)));
        }
      });
    }, 100);
    return () => {
      clearTimeout(timer);
      abort.abort();
    };
  }, [catalog, bounds, viewLayers, scope, raw, reloadTick]);

  useEffect(() => {
    if (current.current) current.current.layers.forEach(layer => layer.getSource()!.clear());
  }, [catalog, scope]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    const dark = theme === "dark";
    state.layers.forEach((layer, id) => {
      layer.setStyle(id === layerId
        ? parcelStrokeStyle(dark, false)
        : new Style({ stroke: new Stroke({ color: dark ? "#a78bfa" : "#6d28d9", width: 2, lineDash: [3, 3] }) }));
    });
    state.approved.setStyle(parcelStrokeStyle(dark, true));
    const accent = dark ? "#ef4444" : "#dc2626";
    state.proposed.setStyle(feature => {
      const partColor = feature.get("partColor") as string | undefined;
      const partStroke = feature.get("partStroke") as string | undefined;
      const partLabel = feature.get("partLabel") as string | undefined;
      return new Style({
        fill: new Fill({ color: partColor ?? (dark ? "rgba(239, 68, 68, 0.25)" : "rgba(220, 38, 38, 0.18)") }),
        stroke: new Stroke({ color: partStroke ?? accent, width: 3 }),
        image: new Circle({ radius: 6, fill: new Fill({ color: partStroke ?? accent }) }),
        text: partLabel
          ? new Text({
              text: partLabel,
              font: "700 12px Cairo, 'DM Sans Variable', sans-serif",
              fill: new Fill({ color: dark ? "#f8fafc" : "#111215" }),
              stroke: new Stroke({ color: dark ? "#0b0c10" : "#ffffff", width: 3 }),
              overflow: true,
            })
          : undefined,
      });
    });
    state.sketch.setStyle(new Style({
      stroke: new Stroke({ color: accent, width: 2.5, lineDash: [5, 4] }),
      fill: new Fill({ color: "rgba(239, 68, 68, 0.12)" }),
    }));
    state.markers.setStyle(new Style({
      image: new Circle({
        radius: 6,
        stroke: new Stroke({ color: "#ffffff", width: 2 }),
        fill: new Fill({ color: accent }),
      }),
    }));
    const blue = dark ? "#60a5fa" : "#1d4ed8";
    state.cad.setStyle(feature => {
      const label = feature.get("cadText") as string | undefined;
      const selected = Boolean(feature.get("cadSelected"));
      return label ? new Style({ text: new Text({
        text: label, font: "600 13px Cairo, sans-serif", overflow: true,
        fill: new Fill({ color: blue }), stroke: new Stroke({ color: "#ffffff", width: 3 }),
      }) }) : new Style({
        stroke: new Stroke({ color: selected ? "#ff9500" : blue, width: selected ? 4 : 2.2 }),
        image: new Circle({ radius: 4, fill: new Fill({ color: blue }) }),
      });
    });
    state.anchors.setStyle(new Style({
      image: new Circle({
        radius: 6,
        stroke: new Stroke({ color: blue, width: 3 }),
        fill: new Fill({ color: "#ffffff" }),
      }),
    }));
    state.snapIndicator.setStyle(feature => {
      const isIntersection = feature.get("snapKind") === "intersection";
      return new Style({
        image: new RegularShape({
          points: 4,
          radius: isIntersection ? 10 : 9,
          radius2: isIntersection ? 3 : 0,
          stroke: new Stroke({ color: isIntersection ? "#10b981" : "#ef4444", width: 2.5 }),
          fill: isIntersection ? new Fill({ color: "rgba(16, 185, 129, 0.25)" }) : undefined,
        }),
      });
    });
  }, [catalog, theme, layerId]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    const features = selected.flatMap(item => toFeature(item.geometry, item.featureId));
    state.approved.getSource()!.clear();
    state.approved.getSource()!.addFeatures(features);
    const extent = state.approved.getSource()?.getExtent();
    if (!raw && features.length && extent) fit(state, extent);
  }, [catalog, selected, raw]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    const source = state.cad.getSource()!;
    source.clear();
    source.addFeatures(cadLayers?.flatMap(layer => [
      ...layer.paths.map((path, index) => {
        const key = JSON.stringify([layer.name, index]);
        return new Feature<Geometry>({
          geometry: path.length === 1 ? new PointGeometry(path[0]) : new LineString(path),
          cadPathKey: key,
          cadSelected: cad?.selection?.keys.includes(key),
        });
      }),
      ...(layer.labels ?? []).map(label => new Feature<Geometry>({ geometry: new PointGeometry(label.position), cadText: label.text })),
    ]) ?? []);
  }, [catalog, cadLayers, cad?.selection?.keys]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    [state.pending, state.approved, state.proposed, state.sketch, state.markers].forEach(layer => layer.setVisible(!raw));
    state.cad.setVisible(cadVisible);
    state.cad.setOpacity(cadOpacity);
  }, [catalog, raw, cadVisible, cadOpacity]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    const previous = cadView.current;
    cadView.current = { raw, fit: cadFit };
    if ((!previous.raw && raw) || (cadFit > 0 && previous.fit !== cadFit)) {
      const extent = state.cad.getSource()!.getExtent();
      if (extent && cadVisible) fit(state, extent);
    } else if (previous.raw && !raw && !state.approved.getSource()!.getFeatures().length) {
      fit(state, catalog.extent ?? home);
    }
  }, [catalog, raw, cadFit, cadVisible]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    state.proposed.getSource()!.clear();
    const results = preview?.results ?? [];
    state.proposed.getSource()!.addFeatures(
      results.flatMap((item, idx) => {
        const feats = toFeature(item.geometry);
        const paletteItem = splitColors[idx % splitColors.length];
        const partName = String(
          item.attributes?.parcel_number
            ?? item.attributes?.name
            ?? item.suggestedBusinessId
            ?? (results.length > 1 ? `Part ${idx + 1}` : ""),
        );
        const areaText = Number.isFinite(item.areaSquareMetres) && item.areaSquareMetres > 0
          ? `${Math.round(item.areaSquareMetres).toLocaleString(locale)} m²`
          : "";
        const combinedLabel = (partName || areaText)
          ? [partName, areaText].filter(Boolean).join("\n")
          : "";
        for (const f of feats) {
          if (results.length > 1) {
            f.set("partColor", paletteItem.fill);
            f.set("partStroke", paletteItem.stroke);
          }
          if (combinedLabel) f.set("partLabel", combinedLabel);
        }
        return feats;
      }),
    );
  }, [catalog, preview, locale]);

  useEffect(() => {
    const source = current.current?.sketch.getSource();
    source?.clear();
    if (sketchWkt) {
      try {
        const feature = wkt.readFeature(sketchWkt);
        if (feature) source?.addFeature(feature);
      } catch { /* Partial sketch input */ }
    }
  }, [catalog, sketchWkt]);

  useEffect(() => {
    const source = current.current?.markers.getSource();
    source?.clear();
    if (marker) source?.addFeature(new Feature(new PointGeometry(marker)));
  }, [catalog, marker]);

  useEffect(() => {
    const state = current.current;
    const layer = state?.layers.get(layerId);
    if (!state || !layer || drawing || trace || raw || pick) return;
    const map = state.map;
    const click = map.on("singleclick", event => {
      if (box || busy) return;
      if (cad?.selection && cadVisible) {
        const cadKey = map.forEachFeatureAtPixel(event.pixel, feature => feature.get("cadPathKey") as string | undefined, {
          hitTolerance: 7, layerFilter: rendered => rendered === state.cad,
        });
        if (cadKey) cad.selection.toggle(cadKey);
        return;
      }
      const id = map.forEachFeatureAtPixel(event.pixel, feature => feature.getId(), {
        hitTolerance: 4,
        layerFilter: rendered => rendered === layer,
      });
      if (typeof id === "string") onSelect([id], true);
      else if (selectMode && (selectedCount || lockedSelection)) onClearSelection();
    });
    const drag = new DragBox();
    drag.on("boxend", () => {
      const hits = layer.getSource()!.getFeaturesInExtent(drag.getGeometry().getExtent())
        .filter(feature => feature.getGeometry()?.intersectsExtent(drag.getGeometry().getExtent()))
        .flatMap(feature => (typeof feature.getId() === "string" ? [feature.getId() as string] : []));
      if (hits.length) onSelect(hits);
    });
    if (box) map.addInteraction(drag);
    return () => {
      unByKey(click);
      map.removeInteraction(drag);
    };
  }, [catalog, layerId, box, drawing, trace, raw, pick, onSelect, cad?.selection, cadVisible,
    busy, selectMode, selectedCount, lockedSelection, onClearSelection]);

  useEffect(() => {
    const state = current.current;
    if (!state || !pick) return;
    const key = state.map.on("singleclick", event => {
      const [x, y] = event.coordinate;
      const limit = (state.map.getView().getResolution() ?? 1) * 10;
      const sources = raw ? [state.cad.getSource()] : [state.approved.getSource(), state.layers.get(layerId)?.getSource()];
      const candidates = sources.flatMap(source => {
        const geometry = source?.getClosestFeatureToCoordinate(event.coordinate)?.getGeometry();
        const paths = geometry instanceof LineString ? [geometry.getCoordinates()]
          : geometry instanceof Polygon ? geometry.getCoordinates()
            : geometry instanceof MultiPolygon ? geometry.getCoordinates().flat() : [];
        if (paths.length) return paths.flatMap(path => {
          const anchor = cadAnchor(path as Point[], [x, y], limit);
          return anchor ? [anchor] : [];
        });
        if (geometry instanceof PointGeometry) {
          const [px, py] = geometry.getCoordinates();
          const distance = Math.hypot(px - x, py - y);
          if (distance <= limit) return [{ point: [px, py] as Point, distance }];
        }
        return [];
      }).sort((a, b) => a.distance - b.distance);
      pick.point(candidates[0]?.point ?? [x, y]);
    });
    return () => unByKey(key);
  }, [catalog, pick, raw, layerId]);

  useEffect(() => {
    const state = current.current;
    if (!state || !trace || raw || pick || !cadVisible || tolerance <= 0) return;
    const source = state.cad.getSource()!;
    const marks = state.anchors.getSource()!;
    let start: { path: Point[]; anchor: Anchor } | undefined;
    const key = state.map.on("singleclick", event => {
      const [x, y] = event.coordinate;
      if (start) {
        const end = cadAnchor(start.path, [x, y], tolerance);
        const line = end ? traceCad(start.path, start.anchor, end, trace === "long-edge") : [];
        if (line.length < 2) { setTraceStatus(end ? cadLabels.same : cadLabels.missed); return; }
        onTrace(wkt.writeGeometry(new LineString(line)));
        return;
      }
      const nearby = source.getFeaturesInExtent([x - tolerance, y - tolerance, x + tolerance, y + tolerance]);
      const candidates = nearby.flatMap(feature => {
        const geometry = feature.getGeometry();
        if (!(geometry instanceof LineString)) return [];
        const path = geometry.getCoordinates() as Point[];
        if (trace === "perimeter" && !isClosed(path)) return [];
        const anchor = cadAnchor(path, [x, y], tolerance);
        return anchor ? [{ path, anchor }] : [];
      }).sort((a, b) => a.anchor.distance - b.anchor.distance);
      const nearest = candidates[0];
      if (!nearest) { setTraceStatus(cadLabels.missed); return; }
      if (trace === "perimeter") {
        onTrace(wkt.writeGeometry(new Polygon([[...nearest.path.slice(0, -1), nearest.path[0]]])));
        return;
      }
      start = nearest;
      marks.addFeature(new Feature(new PointGeometry(nearest.anchor.point)));
      setTraceStatus(cadLabels.second);
    });
    return () => {
      unByKey(key);
      marks.clear();
      setTraceStatus("");
    };
  }, [catalog, trace, raw, pick, cadVisible, cadLayers, tolerance, onTrace, cadLabels]);

  useEffect(() => {
    const source = current.current?.pending.getSource();
    if (!source) return;
    let request: AbortController | undefined;
    const refresh = () => {
      request?.abort();
      const next = new AbortController();
      request = next;
      void readOffice<PendingFeature[]>("review/requests/pending-features", next.signal).then(rows => {
        if (next.signal.aborted) return;
        source.clear();
        source.addFeatures(rows.filter(row => row.layerId === layerId)
          .flatMap(row => {
            const geometry = wkb.readGeometry(row.geometryEwkbHex);
            return geometry ? [new Feature(geometry)] : [];
          }));
      }).catch(() => {});
    };
    source.clear();
    refresh();
    window.addEventListener("acud:work-updated", refresh);
    window.addEventListener("acud:map-updated", refresh);
    return () => {
      request?.abort();
      window.removeEventListener("acud:work-updated", refresh);
      window.removeEventListener("acud:map-updated", refresh);
    };
  }, [catalog, layerId]);

  // Map interactions run in reverse insertion order, so projection runs after snapping and before Draw.
  useEffect(() => {
    const state = current.current;
    if (!state || !drawing || raw || pick) {
      setSketchStats(null);
      return;
    }
    const sketchSource = state.sketch.getSource()!;
    const indicatorSource = state.snapIndicator.getSource()!;
    const guideSource = state.guide.getSource()!;
    let anchor: number[] | undefined;
    let referenceClick = false;
    function release() {
      alignment.current = null;
      setConstraint(null);
      setReferencePicked(false);
      guideSource.clear();
    }
    const constrain = new Interaction({
      handleEvent(event) {
        const active = alignment.current;
        if (referenceClick && ["pointerdrag", "pointerup"].includes(event.type)) {
          if (event.type === "pointerup") referenceClick = false;
          return false;
        }
        if (!active || !anchor) return true;
        if (!active.unit && event.type === "pointerdown" && (event.originalEvent as PointerEvent).button === 0) {
          referenceClick = true;
          const radius = (state.map.getView().getResolution() ?? 1) * 9;
          const [x, y] = event.coordinate;
          let best = radius;
          const source = state.layers.get(layerId)?.getSource();
          for (const feature of source?.getFeaturesInExtent([x - radius, y - radius, x + radius, y + radius]) ?? []) {
            if (selectedIds.current.has(String(feature.getId()))) continue;
            const geometry = feature.getGeometry();
            if (!(geometry instanceof Polygon || geometry instanceof MultiPolygon)) continue;
            for (const [a, b] of extractSegments(geometry)) {
              const dx = b[0] - a[0], dy = b[1] - a[1];
              const length = Math.hypot(dx, dy);
              if (!length) continue;
              const ux = dx / length, uy = dy / length;
              const t = Math.max(0, Math.min(length, (x - a[0]) * ux + (y - a[1]) * uy));
              const distance = Math.hypot(x - a[0] - t * ux, y - a[1] - t * uy);
              if (distance >= best) continue;
              best = distance;
              active.unit = active.mode === "parallel" ? [ux, uy] : [-uy, ux];
            }
          }
          if (active.unit) setReferencePicked(true);
          return false;
        }
        if (active.unit && ["pointermove", "pointerdown", "pointerup"].includes(event.type)) {
          const point = projectOnLine(event.coordinate, anchor, active.unit);
          event.coordinate = point;
          // Keep the original pixel for Draw's click tolerance and finish detection.
          guideSource.clear();
          guideSource.addFeature(new Feature(new LineString([anchor, point])));
          if (event.type === "pointerup" && (event.originalEvent as PointerEvent).button === 0) queueMicrotask(release);
        }
        return true;
      },
    });
    const interaction = new Draw({
      type: drawing,
      stopClick: true,
      finishCondition: () => !alignment.current,
      condition: event => {
        const oe = event.originalEvent as PointerEvent | MouseEvent | undefined;
        return !oe || (oe.button === 0 && (oe.buttons & 4) === 0);
      },
    });

    let geomKey: EventsKey | undefined;
    interaction.on("drawstart", evt => {
      sketchSource.clear();
      const geom = evt.feature.getGeometry();
      if (!geom) return;
      const initial = geom instanceof Polygon ? geom.getCoordinates()[0]?.[0]
        : geom instanceof LineString ? geom.getCoordinates()[0] : undefined;
      anchor = initial;
      setSketchStats(initial ? { vertices: 1, measure: 0 } : null);
      geomKey = evt.feature.on("change", () => {
        const g = evt.feature.getGeometry();
        if (g instanceof Polygon) {
          const ring = g.getCoordinates()[0] ?? [];
          anchor = ring.at(-3) ?? ring[0];
          setSketchStats({ vertices: Math.max(1, ring.length - 2), measure: Math.round(g.getArea() * 100) / 100 });
        } else if (g instanceof LineString) {
          const coords = g.getCoordinates();
          anchor = coords.at(-2);
          setSketchStats({ vertices: Math.max(1, coords.length - 1), measure: Math.round(g.getLength() * 100) / 100 });
        }
      });
    });

    interaction.on("drawend", ({ feature }) => {
      if (geomKey) unByKey(geomKey);
      setSketchStats(null);
      indicatorSource.clear();
      onSketch(wkt.writeFeature(feature));
    });

    interaction.on("drawabort", () => {
      if (geomKey) unByKey(geomKey);
      setSketchStats(null);
      indicatorSource.clear();
    });

    // Add Draw FIRST
    state.map.addInteraction(interaction);
    state.map.addInteraction(constrain);
    draw.current = interaction;

    // Attach Snap interactions AFTER Draw (vertex, edge, and computed segment intersections)
    const snaps: { snap: SnapInteraction; kind: "standard" | "intersection" }[] = [];
    const pxTolerance = 16;
    const snapSources: { source: Source | null | undefined; vertex: boolean; edge: boolean }[] = [];

    const activeLayerSrc = state.layers.get(layerId)?.getSource();
    const activeRule = rules[layerId] ?? "intersection";
    if (activeLayerSrc && activeRule !== "off") {
      snapSources.push({
        source: activeLayerSrc,
        vertex: true,
        edge: activeRule === "edge" || activeRule === "intersection",
      });
    }

    const approvedSrc = state.approved.getSource();
    if (approvedSrc) snapSources.push({ source: approvedSrc, vertex: true, edge: true });

    if (cadVisible && !raw) {
      snapSources.push({ source: state.cad.getSource(), vertex: true, edge: true });
    }

    const extraSnapSources: (Source | null | undefined)[] = [activeLayerSrc, approvedSrc, cadVisible && !raw ? state.cad.getSource() : null];
    Object.entries(rules).forEach(([id, mode]) => {
      if (id === layerId || mode === "off") return;
      const src = state.layers.get(id)?.getSource();
      if (src) {
        snapSources.push({ source: src, vertex: mode === "vertex" || mode === "intersection", edge: mode === "edge" || mode === "intersection" });
        extraSnapSources.push(src);
      }
    });

    const useIntersections = activeRule === "intersection" || cadSnap === "intersection" || Object.values(rules).includes("intersection");
    const intersectionSrc = new VectorSource<Feature<Geometry>>();
    if (useIntersections) {
      intersectionSrc.addFeatures(buildIntersectionFeatures(extraSnapSources));
      const interSnap = new SnapInteraction({ source: intersectionSrc, vertex: true, edge: false, pixelTolerance: pxTolerance + 2 });
      state.map.addInteraction(interSnap);
      snaps.push({ snap: interSnap, kind: "intersection" });
    }

    snapSources.forEach(({ source, vertex, edge }) => {
      if (!source) return;
      const snap = new SnapInteraction({ source, vertex, edge, pixelTolerance: pxTolerance });
      state.map.addInteraction(snap);
      snaps.push({ snap, kind: "standard" });
    });

    const moveKey = state.map.on("pointermove", evt => {
      indicatorSource.clear();
      if (evt.dragging || alignment.current) return;
      for (const entry of snaps) {
        const result = entry.snap.snapTo(evt.pixel, evt.coordinate, state.map);
        if (result?.vertex) {
          const ind = new Feature(new PointGeometry(result.vertex));
          ind.set("snapKind", entry.kind);
          indicatorSource.addFeature(ind);
          break;
        }
      }
    });

    return () => {
      unByKey(moveKey);
      if (geomKey) unByKey(geomKey);
      snaps.forEach(entry => state.map.removeInteraction(entry.snap));
      interaction.abortDrawing();
      state.map.removeInteraction(interaction);
      state.map.removeInteraction(constrain);
      release();
      draw.current = null;
      indicatorSource.clear();
      setSketchStats(null);
    };
  }, [catalog, drawing, rules, layerId, cadVisible, cadSnap, onSketch, raw, pick]);

  function zoom(delta: number) {
    const view = current.current?.map.getView();
    if (view) view.setZoom((view.getZoom() ?? 0) + delta);
  }

  function zoomSelection() {
    const state = current.current;
    if (!state) return;
    const extent = createEmpty();
    for (const layer of [state.approved, state.proposed]) {
      const layerExtent = layer.getSource()?.getExtent();
      if (layerExtent) extend(extent, layerExtent);
    }
    fit(state, extent);
  }

  const railTools: { op?: Operation; icon: Parameters<typeof Icon>[0]["name"]; label: string; active: boolean; disabled?: boolean; action: () => void }[] = [
    {
      icon: "select",
      label: labels.select,
      active: !box && !trace && selectMode,
      disabled: raw || Boolean(pick) || busy,
      action: () => { if (box) onBoxToggle(); onCancel(); },
    },
    {
      icon: "box",
      label: labels.box,
      active: box && !drawing && !trace,
      disabled: lockedSelection || raw || Boolean(pick) || busy,
      action: () => { onCancel(); if (!box) onBoxToggle(); },
    },
    {
      icon: "close",
      label: labels.clearSelection,
      active: false,
      disabled: (!selectedCount && !lockedSelection && !drawing && !trace) || raw || busy,
      action: onClearSelection,
    },
    { op: "draw", icon: "polygon", label: labels.draw, active: !box && !trace && !selectMode && operation === "draw", action: () => onToolSelect("draw") },
    { op: "split", icon: "split", label: labels.split, active: !box && !trace && !selectMode && operation === "split", action: () => onToolSelect("split") },
    { op: "merge", icon: "merge", label: labels.merge, active: !box && !trace && !selectMode && operation === "merge", action: () => onToolSelect("merge") },
    { op: "reshape", icon: "vertex", label: labels.reshape, active: !box && !trace && !selectMode && operation === "reshape", action: () => onToolSelect("reshape") },
    { op: "move", icon: "move", label: labels.move, active: !box && !trace && !selectMode && operation === "move", action: () => onToolSelect("move") },
    { op: "rotate", icon: "rotate", label: labels.rotate, active: !box && !trace && !selectMode && operation === "rotate", action: () => onToolSelect("rotate") },
  ];

  return (
    <section className="workspace-map editor-map" aria-label={copy.mapRegion}>
      <div className="map-strip">
        <h2><Icon name="layers" size={17} />{raw ? cadLabels.cad : copy.map}</h2>
        <bdi className="technical" dir={raw ? "auto" : "ltr"}>{raw ? cadLabels.raw : "EPSG:22992"}</bdi>
      </div>

      <div
        className="map-surface"
        dir="ltr"
        data-extent={bounds?.join(",")}
        onKeyDown={event => {
          if (event.key === "Escape" && !(event.target instanceof HTMLInputElement || event.target instanceof HTMLTextAreaElement)) {
            if (!drawing && !trace) { onClearSelection(); return; }
            onCancel();
          } else if (drawing && (event.key === "Backspace" || ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "z"))) {
            event.preventDefault();
            draw.current?.removeLastPoint();
          } else if (drawing && event.key === "Enter") {
            event.preventDefault();
            draw.current?.finishDrawing();
          }
        }}
      >
        <div
          className="map-target"
          ref={target}
          tabIndex={0}
          aria-label={copy.mapRegion}
          {...middleMouseMapHandlers}
          onPointerDownCapture={event => event.currentTarget.focus({ preventScroll: true })}
        />

        {/* Vertical Floating Editing Tool Rail */}
        <div className="editor-tool-rail" role="toolbar" aria-label={labels.editTools}>
          {railTools.map(item => (
            <button
              key={item.label}
              type="button"
              className="editor-rail-btn"
              title={item.label}
              aria-label={item.label}
              aria-pressed={item.active}
              disabled={item.disabled || (!item.op ? false : !canEdit)}
              onClick={item.action}
            >
              <Icon name={item.icon} size={17} />
            </button>
          ))}
          <button type="button" className="editor-rail-btn" disabled={!onSaveReview}
            title={locale === "ar" ? "حفظ وإرسال للمراجعة" : "Save and submit for review"} onClick={onSaveReview}>
            {locale === "ar" ? "حفظ" : "Save"}
          </button>
          {cadTraceControl && (
            <button
              type="button"
              className="editor-rail-btn"
              title={cadTraceControl.label}
              aria-label={cadTraceControl.label}
              aria-pressed={cadTraceControl.active}
              disabled={cadTraceControl.disabled}
              onClick={cadTraceControl.onToggle}
            >
              <Icon name="link" size={17} />
            </button>
          )}
          <button
            type="button"
            className="editor-rail-btn"
            title={labels.stylePreview}
            aria-label={labels.stylePreview}
            onClick={() => { onCancel(); onStylePreview(); }}
          >
            <Icon name="basemap" size={17} />
          </button>
        </div>

        {/* Floating Top-Center Sketch Toolbar when drawing or tracing */}
        {(drawing || trace) && (
          <div className="editor-sketch-bar" dir={locale === "ar" ? "rtl" : "ltr"}>
            {drawing && (
              <>
                <button
                  type="button"
                  className="ui-button primary"
                  onClick={() => draw.current?.finishDrawing()}
                >
                  <Icon name="check" size={16} />
                  {labels.finish}
                </button>
                <button
                  type="button"
                  className="ui-button secondary"
                  onClick={() => draw.current?.removeLastPoint()}
                >
                  <Icon name="undo" size={16} />
                  {locale === "ar" ? "تراجع عن نقطة" : "Undo Vertex"}
                </button>
                {drawing !== "Point" && (["parallel", "perpendicular"] as const).map(mode =>
                  <button type="button" className="ui-button secondary" key={mode} disabled={!sketchStats}
                    aria-pressed={constraint === mode} onClick={() => {
                      const next = constraint === mode ? null : mode;
                      alignment.current = next ? { mode: next } : null;
                      setConstraint(next);
                      setReferencePicked(false);
                      current.current?.guide.getSource()?.clear();
                    }}>
                    {mode === "parallel" ? (locale === "ar" ? "موازي" : "Parallel")
                      : (locale === "ar" ? "عمودي" : "Perpendicular")}
                  </button>)}
                {constraint && <small role="status">{referencePicked
                  ? (locale === "ar" ? "اضغط لتثبيت النقطة التالية" : "Click to place the constrained vertex")
                  : (locale === "ar" ? "اضغط على الضلع المرجعي في القطعة الأخرى" : "Click a reference edge on another polygon")}</small>}
              </>
            )}
            {cadTraceControl?.active && cadTraceControl.showLongEdge && (
              <label className="cad-trace-check">
                <input
                  type="checkbox"
                  checked={cadTraceControl.longEdge}
                  onChange={e => cadTraceControl.onLongEdgeChange(e.target.checked)}
                />
                {cadLabels.traceLong}
              </label>
            )}
            <button type="button" className="ui-button secondary" onClick={onCancel}>
              <Icon name="close" size={15} />
              {labels.cancel}
            </button>
            {sketchStats && (
              <span className="editor-sketch-metrics" dir="ltr">
                {sketchStats.vertices} v · {sketchStats.measure.toLocaleString(locale)} {drawing === "Polygon" ? "m²" : "m"}
              </span>
            )}
          </div>
        )}

        <div className="map-controls">
          <button type="button" className="icon-button" aria-label={copy.zoomIn} title={copy.zoomIn} onClick={() => zoom(1)}>
            <Icon name="plus" size={16} />
          </button>
          <button type="button" className="icon-button" aria-label={copy.zoomOut} title={copy.zoomOut} onClick={() => zoom(-1)}>
            <Icon name="minus" size={16} />
          </button>
          <button
            type="button"
            className="icon-button"
            aria-label={copy.resetView}
            title={copy.resetView}
            onClick={() => {
              const state = current.current;
              const extent = raw ? state?.cad.getSource()?.getExtent() : catalog.extent ?? home;
              if (state && extent) fit(state, extent);
            }}
          >
            <Icon name="fit" size={16} />
          </button>
          <button
            type="button"
            className="icon-button"
            aria-label={labels.fit}
            title={labels.fit}
            disabled={raw || (!selected.length && !preview?.results.length)}
            onClick={zoomSelection}
          >
            <Icon name="target" size={16} />
          </button>
        </div>

        <BasemapSwitcher value={basemap} onChange={setBasemap} locale={locale} />

        {(error || catalog.unavailable) && <p className="map-empty" role="status">{copy.unavailable}</p>}
      </div>

      <div className="map-bottom">
        <div className="map-legend" aria-label={copy.layerLegend}>
          {!raw && <span><span className="swatch approved" aria-hidden="true" />{labels.before}</span>}
          {!raw && preview && <span><span className="swatch proposed" aria-hidden="true" />{labels.after}</span>}
          {!raw && marker && <span><span className="swatch snap" aria-hidden="true" />{labels.vertex}</span>}
          {cadVisible && <span><span className="swatch cad-swatch" aria-hidden="true" />{cadLabels.cad}</span>}
        </div>
        <bdi className="technical map-coordinates" dir="ltr" aria-label={copy.coordinates}>{coordinates || "X / Y"}</bdi>
      </div>
      {drawing && <p className="tool-note" role="status">{labels.sketchHint}</p>}
      {pick && <p className="tool-note" role="status">{cadLabels.pickHint}</p>}
      {trace && <p className="tool-note" role="status">{traceStatus || (trace === "perimeter" ? cadLabels.ring : cadLabels.first)}</p>}
    </section>
  );
}
