"use client";

import { useEffect, useRef, useState, type ReactNode } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import Projection from "ol/proj/Projection";
import Feature from "ol/Feature";
import type Geometry from "ol/geom/Geometry";
import PointGeometry from "ol/geom/Point";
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
import { Circle, Fill, Stroke, Style } from "ol/style";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { readOffice } from "../office/data";
import type { FeatureDetails, Bounds, MapResponse, WorkspaceMapCatalog } from "../office/types";
import type { ParcelGeometry } from "../lib/workspace";
import { editorCopy } from "./copy";
import type { Point, Preview, SnapRules } from "./model";

const projection = new Projection({ code: "EPSG:22992", units: "m" });
const home: Bounds = [649945, 749945, 650165, 750095];
const geojson = new GeoJSON();
const wkt = new WKT();
type Source = VectorSource<Feature<Geometry>>;
type Layer = VectorLayer<Source>;
type State = { map: OlMap; layers: Map<string, Layer>; approved: Layer; proposed: Layer; sketch: Layer; markers: Layer };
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

function green(dark: boolean, strong: boolean) {
  return new Style({
    stroke: new Stroke({ color: dark ? "#70c0a5" : "#216b54", width: strong ? 3 : 1.5, lineDash: strong ? [7, 4] : undefined }),
    fill: new Fill({ color: dark ? "rgba(82,159,131,.12)" : "rgba(36,122,89,.12)" }),
    image: new Circle({ radius: 4, fill: new Fill({ color: dark ? "#70c0a5" : "#216b54" }) }),
  });
}

export default function EditMap({ catalog, selected, layerId, scope, preview, rules, tolerance, drawing, sketchWkt, marker,
  box, onSelect, onSketch, onCancel, controls }: {
  catalog: WorkspaceMapCatalog; selected: FeatureDetails[]; layerId: string; scope: string; preview: Preview | undefined;
  rules: SnapRules; tolerance: number; drawing: SketchType | null; sketchWkt: string; marker: Point | null;
  box: boolean; onSelect: (ids: string[], toggle?: boolean) => void; onSketch: (value: string) => void;
  onCancel: () => void; controls: ReactNode;
}) {
  const { locale, theme, copy } = usePreferences();
  const labels = editorCopy(locale);
  const [bounds, setBounds] = useState<Bounds | null>(null);
  const [coordinates, setCoordinates] = useState("");
  const [error, setError] = useState(false);
  const target = useRef<HTMLDivElement>(null);
  const current = useRef<State | null>(null);
  const draw = useRef<Draw | null>(null);
  const viewLayers = catalog.layers.filter(layer => layer.layerId === layerId || rules[layer.layerId] === "vertex"
    || rules[layer.layerId] === "edge").map(layer => layer.layerId).join(",");

  useEffect(() => {
    const element = target.current;
    if (!element) return;
    const layers = new Map(catalog.layers.map(layer => [layer.layerId, vector()]));
    const approved = vector(), proposed = vector(), sketch = vector(), markers = vector();
    const view = new View({ projection, center: [650030, 750020], resolution: 2, minResolution: .025,
      maxResolution: 100000, enableRotation: false });
    const map = new OlMap({ target: element, view, layers: [...layers.values(), proposed, approved, sketch, markers],
      controls: [new ScaleLine({ units: "metric" })] });
    const state = { map, layers, approved, proposed, sketch, markers };
    current.current = state;
    function updateBounds() {
      const size = map.getSize();
      if (!size?.every(value => value > 0)) return;
      const next = view.calculateExtent(size).map(value => Math.round(value * 100) / 100) as Bounds;
      setBounds(old => old?.every((value, index) => value === next[index]) ? old : next);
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
  }, [catalog]);

  useEffect(() => {
    const state = current.current;
    if (!state || !bounds) return;
    const visible = viewLayers ? viewLayers.split(",") : [];
    state.layers.forEach((layer, id) => layer.setVisible(visible.includes(id)));
    const abort = new AbortController();
    const scopeQuery = scope ? "&scope=" + encodeURIComponent(scope) : "";
    const timer = setTimeout(async () => {
      const responses = await Promise.allSettled(visible.map(id => readOffice<MapResponse>(
        "layers/" + id + "/features?limit=500&bbox=" + bounds.join(",") + scopeQuery, abort.signal)));
      if (abort.signal.aborted) return;
      setError(responses.some(response => response.status === "rejected"));
      responses.forEach((response, index) => {
        const source = state.layers.get(visible[index])?.getSource();
        source?.clear();
        if (response.status === "fulfilled")
          source?.addFeatures(response.value.items.flatMap(item => toFeature(item.geometry, item.featureId)));
      });
    }, 100);
    return () => { clearTimeout(timer); abort.abort(); };
  }, [catalog, bounds, viewLayers, scope]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    const dark = theme === "dark";
    state.layers.forEach((layer, id) => {
      layer.setStyle(id === layerId ? green(dark, false)
        : new Style({ stroke: new Stroke({ color: dark ? "#b4aeff" : "#5c41a9", width: 2, lineDash: [3, 3] }) }));
    });
    state.approved.setStyle(green(dark, true));
    const orange = dark ? "#f5c379" : "#963e0e";
    state.proposed.setStyle(new Style({ fill: new Fill({ color: dark ? "rgba(245,195,121,.24)" : "rgba(180,89,30,.19)" }),
      stroke: new Stroke({ color: orange, width: 3 }),
      image: new Circle({ radius: 6, fill: new Fill({ color: orange }) }) }));
    state.sketch.setStyle(new Style({ stroke: new Stroke({ color: dark ? "#b4aeff" : "#5c41a9", width: 2, lineDash: [3, 3] }) }));
    state.markers.setStyle(new Style({ image: new Circle({ radius: 6, stroke: new Stroke({ color: dark ? "#f5f3e2" : "#232f2b",
      width: 2 }), fill: new Fill({ color: dark ? "#202d28" : "#fafffa" }) }) }));
  }, [catalog, theme, layerId]);

  useEffect(() => {
    const state = current.current;
    if (!state) return;
    const features = selected.flatMap(item => toFeature(item.geometry, item.featureId));
    state.approved.getSource()!.clear();
    state.approved.getSource()!.addFeatures(features);
    const extent = state.approved.getSource()?.getExtent();
    if (features.length && extent) fit(state, extent);
  }, [catalog, selected]);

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
      } catch { /* Partial sketch input. */ }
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
    if (!state || !layer || drawing) return;
    const map = state.map;
    const click = map.on("singleclick", event => {
      if (box) return;
      const id = map.forEachFeatureAtPixel(event.pixel, feature => feature.getId(), { hitTolerance: 4,
        layerFilter: rendered => rendered === layer });
      if (typeof id === "string") onSelect([id], true);
    });
    const drag = new DragBox();
    drag.on("boxend", () => {
      const hits = layer.getSource()!.getFeaturesInExtent(drag.getGeometry().getExtent())
        .filter(feature => feature.getGeometry()?.intersectsExtent(drag.getGeometry().getExtent()))
        .flatMap(feature => typeof feature.getId() === "string" ? [feature.getId() as string] : []);
      if (hits.length) onSelect(hits);
    });
    if (box) map.addInteraction(drag);
    return () => { unByKey(click); map.removeInteraction(drag); };
  }, [catalog, layerId, box, drawing, onSelect]);

  useEffect(() => {
    const state = current.current;
    if (!state || !drawing) return;
    const interaction = new Draw({ type: drawing, stopClick: true });
    interaction.on("drawend", ({ feature }) => onSketch(wkt.writeFeature(feature)));
    state.map.addInteraction(interaction);
    draw.current = interaction;
    // Snap runs before Draw. Its native tolerance is in screen pixels, so convert the map units.
    let snaps: SnapInteraction[] = [];
    function updateSnaps() {
      snaps.forEach(item => state!.map.removeInteraction(item));
      const resolution = state!.map.getView().getResolution() ?? 1;
      snaps = Object.entries(rules).flatMap(([layer, mode]) => {
        const source = state!.layers.get(layer)?.getSource();
        return source && mode !== "off" && tolerance > 0 ? [new SnapInteraction({ source,
          vertex: mode === "vertex", edge: mode === "edge", pixelTolerance: tolerance / resolution })] : [];
      });
      snaps.forEach(item => state!.map.addInteraction(item));
    }
    updateSnaps();
    const key = state.map.getView().on("change:resolution", updateSnaps);
    return () => {
      unByKey(key);
      snaps.forEach(item => state.map.removeInteraction(item));
      interaction.abortDrawing();
      state.map.removeInteraction(interaction);
      draw.current = null;
    };
  }, [catalog, drawing, rules, tolerance, onSketch]);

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

  return <section className="workspace-map editor-map" aria-label={copy.mapRegion}>
    <div className="map-strip"><h2><Icon name="layers" />{copy.map}</h2><bdi className="technical" dir="ltr">EPSG:22992</bdi></div>
    <div className="editor-map-options">
      {controls}
      {drawing && <>
        <button type="button" className="ui-button secondary" onClick={() => draw.current?.finishDrawing()}>{labels.finish}</button>
        <button type="button" className="ui-button secondary" onClick={onCancel}>{labels.cancel}</button>
      </>}
    </div>
    <div className="map-surface" dir="ltr" data-extent={bounds?.join(",")}>
      <div className="map-target" ref={target} tabIndex={0} aria-label={copy.mapRegion}
        onPointerDownCapture={event => event.currentTarget.focus({ preventScroll: true })}
        onKeyDown={event => { if (event.key === "Escape" && drawing) onCancel(); }} />
      <div className="map-controls">
        <button type="button" className="icon-button" aria-label={copy.zoomIn} onClick={() => zoom(1)}><Icon name="plus" /></button>
        <button type="button" className="icon-button" aria-label={copy.zoomOut} onClick={() => zoom(-1)}><Icon name="minus" /></button>
        <button type="button" className="icon-button" aria-label={copy.resetView}
          onClick={() => current.current && fit(current.current, catalog.extent ?? home)}><Icon name="fit" /></button>
        <button type="button" className="icon-button" aria-label={labels.fit} title={labels.fit}
          disabled={!selected.length && !preview?.results.length} onClick={zoomSelection}><Icon name="target" /></button>
      </div>
      {(error || catalog.unavailable) && <p className="map-empty" role="status">{copy.unavailable}</p>}
    </div>
    <div className="map-bottom">
      <div className="map-legend" aria-label={copy.layerLegend}>
        <span><span className="swatch approved" aria-hidden="true" />{labels.before}</span>
        {preview && <span><span className="swatch proposed" aria-hidden="true" />{labels.after}</span>}
        {marker && <span><span className="swatch snap" aria-hidden="true" />{labels.vertex}</span>}
      </div>
      <bdi className="technical map-coordinates" dir="ltr" aria-label={copy.coordinates}>{coordinates || "X / Y"}</bdi>
    </div>
    {drawing && <p className="tool-note" role="status">{labels.sketchHint}</p>}
  </section>;
}
