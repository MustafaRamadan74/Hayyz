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
import Draw from "ol/interaction/Draw";
import DragBox from "ol/interaction/DragBox";
import SnapInteraction from "ol/interaction/Snap";
import { ScaleLine } from "ol/control";
import { buffer, createEmpty, extend, isEmpty } from "ol/extent";
import { unByKey } from "ol/Observable";
import type { EventsKey } from "ol/events";
import { Circle, Fill, RegularShape, Stroke, Style } from "ol/style";
import { Icon } from "../icons";
import {
  applyBasemapLayer,
  BasemapSwitcher,
  createBasemapLayer,
  ensureRedBeltProjection,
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
type Source = VectorSource<Feature<Geometry>>;
type Layer = VectorLayer<Source>;
type State = {
  map: OlMap;
  tileLayer: ReturnType<typeof createBasemapLayer>;
  layers: Map<string, Layer>;
  approved: Layer;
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
  cad: CadOverlay | undefined;
  trace: TraceMode | null;
  onTrace: (wkt: string) => void;
}) {
  const { locale, theme, copy } = usePreferences();
  const [basemap, setBasemap] = useBasemapPreference(theme);
  const labels = editorCopy(locale);
  const cadLabels = cadCopy(locale);
  const [bounds, setBounds] = useState<Bounds | null>(null);
  const [coordinates, setCoordinates] = useState("");
  const [error, setError] = useState(false);
  const [traceStatus, setTraceStatus] = useState("");
  const [liveSnapEnabled, setLiveSnapEnabled] = useState(true);
  const [snapTolerancePx, setSnapTolerancePx] = useState(15);
  const [sketchStats, setSketchStats] = useState<{ vertices: number; measure: number } | null>(null);

  const target = useRef<HTMLDivElement>(null);
  const current = useRef<State | null>(null);
  const draw = useRef<Draw | null>(null);
  const cadView = useRef({ raw: false, fit: 0 });
  const raw = Boolean(cad?.raw);
  const cadVisible = Boolean(cad?.visible && cad.layers.length);
  const cadLayers = cad?.layers;
  const cadOpacity = cad?.opacity ?? 1;
  const cadSnap = cadVisible && !raw ? cad?.snap : undefined;
  const cadFit = cad?.fit ?? 0;
  const pick = cad?.pick;
  const viewLayers = catalog.layers.filter(layer =>
    layer.layerId === layerId || rules[layer.layerId] === "vertex" || rules[layer.layerId] === "edge",
  ).map(layer => layer.layerId).join(",");

  useEffect(() => {
    const element = target.current;
    if (!element) return;
    const projection = ensureRedBeltProjection();
    const tileLayer = createBasemapLayer(basemap);
    const layers = new Map(catalog.layers.map(layer => [layer.layerId, vector()]));
    const approved = vector(), proposed = vector(), sketch = vector(), markers = vector(), cad = vector(), anchors = vector(), snapIndicator = vector();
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
      layers: [tileLayer, ...layers.values(), cad, proposed, approved, sketch, markers, anchors, snapIndicator],
      controls: [new ScaleLine({ units: "metric" })],
    });
    const state = { map, tileLayer, layers, approved, proposed, sketch, markers, cad, anchors, snapIndicator };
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
  }, [catalog, bounds, viewLayers, scope, raw]);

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
    state.proposed.setStyle(new Style({
      fill: new Fill({ color: dark ? "rgba(239, 68, 68, 0.25)" : "rgba(220, 38, 38, 0.18)" }),
      stroke: new Stroke({ color: accent, width: 3 }),
      image: new Circle({ radius: 6, fill: new Fill({ color: accent }) }),
    }));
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
    state.cad.setStyle(new Style({
      stroke: new Stroke({ color: blue, width: 2.2 }),
      image: new Circle({ radius: 4, fill: new Fill({ color: blue }) }),
    }));
    state.anchors.setStyle(new Style({
      image: new Circle({
        radius: 6,
        stroke: new Stroke({ color: blue, width: 3 }),
        fill: new Fill({ color: "#ffffff" }),
      }),
    }));
    state.snapIndicator.setStyle(new Style({
      image: new RegularShape({
        points: 4,
        radius: 9,
        radius2: 0,
        stroke: new Stroke({ color: "#ef4444", width: 2.5 }),
      }),
    }));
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
    source.addFeatures(cadLayers?.flatMap(layer => layer.paths.map(path =>
      new Feature<Geometry>(path.length === 1 ? new PointGeometry(path[0]) : new LineString(path)),
    )) ?? []);
  }, [catalog, cadLayers]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    [state.approved, state.proposed, state.sketch, state.markers].forEach(layer => layer.setVisible(!raw));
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
    state.proposed.getSource()!.addFeatures(preview?.results.flatMap(item => toFeature(item.geometry)) ?? []);
  }, [catalog, preview]);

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
      if (box) return;
      const id = map.forEachFeatureAtPixel(event.pixel, feature => feature.getId(), {
        hitTolerance: 4,
        layerFilter: rendered => rendered === layer,
      });
      if (typeof id === "string") onSelect([id], true);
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
  }, [catalog, layerId, box, drawing, trace, raw, pick, onSelect]);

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

  // Interactive Draw + Real-time OpenLayers Snap AFTER Draw + Red Crosshair Snap Indicator
  useEffect(() => {
    const state = current.current;
    if (!state || !drawing || raw || pick) {
      setSketchStats(null);
      return;
    }
    const sketchSource = state.sketch.getSource()!;
    const indicatorSource = state.snapIndicator.getSource()!;
    const interaction = new Draw({ source: sketchSource, type: drawing, stopClick: true });

    let geomKey: EventsKey | undefined;
    interaction.on("drawstart", evt => {
      sketchSource.clear();
      const geom = evt.feature.getGeometry();
      if (!geom) return;
      geomKey = evt.feature.on("change", () => {
        const g = evt.feature.getGeometry();
        if (g instanceof Polygon) {
          const ring = g.getCoordinates()[0] ?? [];
          setSketchStats({ vertices: Math.max(0, ring.length - 1), measure: Math.round(g.getArea() * 100) / 100 });
        } else if (g instanceof LineString) {
          const coords = g.getCoordinates();
          setSketchStats({ vertices: coords.length, measure: Math.round(g.getLength() * 100) / 100 });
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
    draw.current = interaction;

    // Add Snap interactions AFTER Draw
    const snaps: SnapInteraction[] = [];
    if (liveSnapEnabled) {
      const pxTolerance = Math.max(snapTolerancePx, tolerance > 0 ? Math.min(30, snapTolerancePx) : snapTolerancePx);
      const snapSources: { source: Source | null | undefined; vertex: boolean; edge: boolean }[] = [];

      const activeLayerSrc = state.layers.get(layerId)?.getSource();
      if (activeLayerSrc) snapSources.push({ source: activeLayerSrc, vertex: true, edge: true });

      const approvedSrc = state.approved.getSource();
      if (approvedSrc) snapSources.push({ source: approvedSrc, vertex: true, edge: true });

      if (cadVisible && !raw) {
        snapSources.push({ source: state.cad.getSource(), vertex: true, edge: true });
      }

      Object.entries(rules).forEach(([id, mode]) => {
        if (id === layerId || mode === "off") return;
        const src = state.layers.get(id)?.getSource();
        if (src) snapSources.push({ source: src, vertex: mode === "vertex", edge: mode === "edge" });
      });

      snapSources.forEach(({ source, vertex, edge }) => {
        if (!source) return;
        const snap = new SnapInteraction({ source, vertex, edge, pixelTolerance: pxTolerance });
        state.map.addInteraction(snap);
        snaps.push(snap);
      });
    }

    const moveKey = state.map.on("pointermove", evt => {
      indicatorSource.clear();
      if (!liveSnapEnabled || evt.dragging) return;
      for (const s of snaps) {
        const result = s.snapTo(evt.pixel, evt.coordinate, state.map);
        if (result?.vertex) {
          indicatorSource.addFeature(new Feature(new PointGeometry(result.vertex)));
          break;
        }
      }
    });

    return () => {
      unByKey(moveKey);
      if (geomKey) unByKey(geomKey);
      snaps.forEach(item => state.map.removeInteraction(item));
      interaction.abortDrawing();
      state.map.removeInteraction(interaction);
      draw.current = null;
      indicatorSource.clear();
      setSketchStats(null);
    };
  }, [catalog, drawing, rules, tolerance, liveSnapEnabled, snapTolerancePx, layerId, cadVisible, onSketch, raw, pick]);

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
      active: !box && !drawing && !trace,
      disabled: !(!raw && !pick),
      action: () => { if (box) onBoxToggle(); onCancel(); },
    },
    {
      icon: "box",
      label: labels.box,
      active: box,
      disabled: lockedSelection || raw || Boolean(pick),
      action: () => { onCancel(); if (!box) onBoxToggle(); },
    },
    {
      icon: "close",
      label: labels.clearSelection,
      active: false,
      disabled: selectedCount === 0 || lockedSelection || raw,
      action: onClearSelection,
    },
    { op: "draw", icon: "polygon", label: labels.draw, active: operation === "draw", action: () => onToolSelect("draw") },
    { op: "split", icon: "split", label: labels.split, active: operation === "split", action: () => onToolSelect("split") },
    { op: "merge", icon: "merge", label: labels.merge, active: operation === "merge", action: () => onToolSelect("merge") },
    { op: "reshape", icon: "vertex", label: labels.reshape, active: operation === "reshape", action: () => onToolSelect("reshape") },
    { op: "move", icon: "move", label: labels.move, active: operation === "move", action: () => onToolSelect("move") },
    { op: "rotate", icon: "rotate", label: labels.rotate, active: operation === "rotate", action: () => onToolSelect("rotate") },
    { op: "attributes", icon: "edit", label: labels.attributes, active: operation === "attributes", action: () => onToolSelect("attributes") },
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
          if (event.key === "Escape" && (drawing || trace)) {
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
                <button
                  type="button"
                  className="ui-button secondary"
                  aria-pressed={liveSnapEnabled}
                  onClick={() => setLiveSnapEnabled(v => !v)}
                >
                  <Icon name="snap" size={15} />
                  {locale === "ar" ? "التقاط" : "Snap"}
                </button>
                {liveSnapEnabled && (
                  <label className="editor-sketch-tol">
                    <select
                      aria-label={locale === "ar" ? "مسافة الالتقاط" : "Snap px"}
                      value={snapTolerancePx}
                      onChange={e => setSnapTolerancePx(Number(e.target.value))}
                    >
                      <option value={10}>10px</option>
                      <option value={15}>15px</option>
                      <option value={20}>20px</option>
                    </select>
                  </label>
                )}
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
