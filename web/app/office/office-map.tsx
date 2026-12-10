"use client";

import { useEffect, useRef, useState } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import GeoJSON from "ol/format/GeoJSON";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import Feature from "ol/Feature";
import type Geometry from "ol/geom/Geometry";
import LineString from "ol/geom/LineString";
import Polygon from "ol/geom/Polygon";
import Draw from "ol/interaction/Draw";
import { ScaleLine } from "ol/control";
import { buffer } from "ol/extent";
import { unByKey } from "ol/Observable";
import { Circle, Fill, Stroke, Style } from "ol/style";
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
import { officeCopy } from "./copy";
import { readOffice } from "./data";
import type { Bounds, FeatureDetails, LayerExtent, MapResponse, WorkspaceMapCatalog } from "./types";
import type { overviewLayer } from "./overview-tiles";

const home: Bounds = [685950, 811150, 686700, 811580];
const palette = ["#ef4444", "#94a3b8", "#f59e0b", "#cbd5e1", "#f97316"];
const lightPalette = ["#dc2626", "#334155", "#d97706", "#475569", "#b91c1c"];
const overviewResolution = 2;
type Mode = "LineString" | "Polygon";
type LayerSetting = { visible: boolean; opacity: number };
type ParcelLayer = VectorLayer<VectorSource<Feature<Geometry>>>;
type MapState = {
  map: OlMap;
  tileLayer: ReturnType<typeof createBasemapLayer>;
  layers: Map<string, ParcelLayer>;
  focus: ParcelLayer;
  measurements: ParcelLayer;
};

function mapFeature(geometry: FeatureDetails["geometry"], id?: string) {
  const shape = geometry && new GeoJSON().readGeometry(geometry);
  if (!shape) return [];
  const feature = new Feature(shape);
  if (id) feature.setId(id);
  return [feature];
}

function parcelStyle(dark: boolean, color: string) {
  return new Style({
    fill: new Fill({ color: dark ? "rgba(239, 68, 68, 0.14)" : "rgba(220, 38, 38, 0.10)" }),
    stroke: new Stroke({ color, width: 2 }),
    image: new Circle({ radius: 5, fill: new Fill({ color }) }),
  });
}

export default function OfficeMap({ catalog, selected, onSelect, scope, onMapRevision, onArea }: {
  catalog: WorkspaceMapCatalog; selected: FeatureDetails | undefined; onSelect: (id: string) => void; scope?: string;
  onMapRevision?: (revision: string) => void;
  onArea?: (shape: string) => void;
}) {
  const { copy, locale, theme } = usePreferences();
  const [basemap, setBasemap] = useBasemapPreference(theme);
  const labels = officeCopy(locale);
  const scopeQuery = scope ? "&scope=" + encodeURIComponent(scope) : "";
  const [settings, setSettings] = useState<Record<string, LayerSetting>>(() =>
    Object.fromEntries(catalog.layers.map(layer => [layer.layerId, { visible: layer.layerId === catalog.primaryLayer, opacity: 100 }])));
  const [bounds, setBounds] = useState<Bounds | null>(null);
  const [overview, setOverview] = useState(false);
  const [denseLayers, setDenseLayers] = useState<string[]>([]);
  const [revision, setRevision] = useState<string | null>(null);
  const [coordinates, setCoordinates] = useState("");
  const [grid, setGrid] = useState(true);
  const [loadError, setLoadError] = useState(false);
  const [extentError, setExtentError] = useState(false);
  const [mode, setMode] = useState<Mode | null>(null);
  const modeRef = useRef<Mode | null>(null);
  modeRef.current = mode;
  const [measured, setMeasured] = useState<{ mode: Mode; value: number } | null>(null);
  const mapTarget = useRef<HTMLDivElement>(null);
  const state = useRef<MapState | null>(null);
  const fittedFeature = useRef<string | undefined>(undefined);

  useEffect(() => {
    const target = mapTarget.current;
    if (!target) return;
    const projection = ensureRedBeltProjection();
    const tileLayer = createBasemapLayer(basemap);
    const layers = new Map(catalog.layers.map(item =>
      [item.layerId, new VectorLayer({ source: new VectorSource<Feature<Geometry>>() })]));
    const focus = new VectorLayer({ source: new VectorSource<Feature<Geometry>>() });
    const measurements = new VectorLayer({ source: new VectorSource<Feature<Geometry>>() });
    const view = new View({ projection, center: [686330, 811360], resolution: 2,
      minResolution: .025, maxResolution: 100000, enableRotation: false });
    const map = new OlMap({ target, view, layers: [tileLayer, ...layers.values(), focus, measurements],
      interactions: createMapInteractions(() => Boolean(modeRef.current)),
      controls: [new ScaleLine({ units: "metric" })] });
    const updateBounds = () => {
      const size = map.getSize();
      if (size?.[0] && size[1]) {
        setOverview((view.getResolution() ?? 0) >= overviewResolution);
        const updated = view.calculateExtent(size).map(value => Math.round(value * 100) / 100) as Bounds;
        setBounds(previous => previous?.every((value, index) => value === updated[index]) ? previous : updated);
      }
    };
    map.on("moveend", updateBounds);
    let frame = 0;
    const onViewChange = view.on(["change:center", "change:resolution"], () => {
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(updateBounds);
    });
    map.on("pointermove", event => {
      if (!event.dragging) setCoordinates(event.coordinate.map(value => value.toFixed(2)).join(" / "));
    });
    state.current = { map, tileLayer, layers, focus, measurements };
    fittedFeature.current = undefined;
    let initialized = false;
    const observer = new ResizeObserver(() => {
      map.updateSize();
      if (!initialized && map.getSize()?.every(value => value > 0)) {
        initialized = true;
        view.fit(buffer(catalog.extent ?? home, 4), { padding: [26, 26, 26, 26], maxZoom: 20 });
      }
      updateBounds();
    });
    observer.observe(target);
    return () => {
      observer.disconnect();
      cancelAnimationFrame(frame);
      unByKey(onViewChange);
      map.dispose();
      state.current = null;
    };
  }, [catalog]);

  useEffect(() => {
    const current = state.current;
    if (!current) return;
    const onMove = current.map.on("pointermove", event => {
      if (event.dragging || mode) {
        const el = current.map.getTargetElement();
        if (el) el.style.cursor = "";
        return;
      }
      const hit = current.map.forEachFeatureAtPixel(
        event.pixel,
        feature => feature.getId() ?? feature.get("feature_id") ?? feature.get("featureId"),
        { hitTolerance: 6 },
      );
      const el = current.map.getTargetElement();
      if (el) el.style.cursor = hit ? "pointer" : "";
    });
    const onClick = current.map.on("singleclick", event => {
      if (mode) return;
      const directId = current.map.forEachFeatureAtPixel(
        event.pixel,
        feature => feature.getId() ?? feature.get("feature_id") ?? feature.get("featureId"),
        { hitTolerance: 6 },
      );
      if (typeof directId === "string" && directId.length > 0) {
        onSelect(directId);
        return;
      }
      const res = current.map.getView().getResolution() ?? 2;
      const tol = Math.max(2, Math.min(40, res * 6));
      const [x, y] = event.coordinate;
      const layerKey = catalog.primaryLayer ?? "cp_parcel";
      void readOffice<MapResponse>(
        `layers/${encodeURIComponent(layerKey)}/features?limit=1&bbox=${x - tol},${y - tol},${x + tol},${y + tol}${scopeQuery}`,
      )
        .then(resMap => {
          const fallbackId = resMap.items?.[0]?.featureId;
          if (fallbackId) onSelect(fallbackId);
        })
        .catch(() => { /* ignore empty click */ });
    });
    return () => {
      unByKey(onMove);
      unByKey(onClick);
    };
  }, [catalog, mode, onSelect, scopeQuery]);

  useEffect(() => {
    const current = state.current;
    if (!current) return;
    const dark = theme === "dark";
    catalog.layers.forEach(({ layerId, style }, index) => {
      const layer = current.layers.get(layerId);
      const color = (style?.imported ? style.stroke : undefined) ?? (dark ? palette : lightPalette)[index % palette.length];
      const setting = settings[layerId] ?? { visible: false, opacity: 100 };
      layer?.setStyle(parcelStyle(dark, color));
      layer?.setVisible(setting.visible && !overview && !denseLayers.includes(layerId));
      layer?.setOpacity(setting.opacity / 100);
    });
    current.focus.setStyle(new Style({
      fill: new Fill({ color: dark ? "rgba(239, 68, 68, 0.30)" : "rgba(220, 38, 38, 0.22)" }),
      stroke: new Stroke({ color: dark ? "#ef4444" : "#dc2626", width: 3 }),
    }));
    current.measurements.setStyle(new Style({
      fill: new Fill({ color: "rgba(239, 68, 68, 0.14)" }),
      stroke: new Stroke({ color: dark ? "#f87171" : "#b91c1c", width: 2.5, lineDash: [6, 3] }),
    }));
  }, [catalog, settings, theme, overview, denseLayers]);

  useEffect(() => {
    if (state.current?.tileLayer) applyBasemapLayer(state.current.tileLayer, basemap);
  }, [basemap]);

  const viewLayers = catalog.layers.filter(layer => settings[layer.layerId]?.visible).map(layer => layer.layerId).join(",");

  useEffect(() => {
    const abort = new AbortController();
    let pending = false;
    async function load() {
      if (pending || document.visibilityState === "hidden") return;
      pending = true;
      try {
        const next = await readOffice<{ revision: string }>("map-revision", abort.signal);
        if (!abort.signal.aborted) setRevision(next.revision);
      } catch {
        if (!abort.signal.aborted) setRevision(null);
      } finally { pending = false; }
    }
    void load();
    const timer = setInterval(load, 4000);
    document.addEventListener("visibilitychange", load);
    window.addEventListener("acud:map-updated", load);
    return () => {
      abort.abort();
      clearInterval(timer);
      document.removeEventListener("visibilitychange", load);
      window.removeEventListener("acud:map-updated", load);
    };
  }, []);

  useEffect(() => {
    if (revision) onMapRevision?.(revision);
  }, [revision, onMapRevision]);

  useEffect(() => {
    const current = state.current;
    if (!current || (!overview && !denseLayers.length) || !revision) return;
    let active = true;
    const layers: ReturnType<typeof overviewLayer>[] = [];
    setLoadError(false);
    void import("./overview-tiles").then(({ overviewLayer }) => {
      if (!active) return;
      const projection = ensureRedBeltProjection();
      const dark = theme === "dark";
      catalog.layers.forEach(({ layerId, style }, index) => {
        const setting = settings[layerId];
        if (!setting?.visible || (!overview && !denseLayers.includes(layerId))) return;
        const color = (style?.imported ? style.stroke : undefined) ?? (dark ? palette : lightPalette)[index % palette.length];
        const layer = overviewLayer(projection, layerId, scope, revision, parcelStyle(dark, color), setting.opacity / 100);
        layer.getSource()?.on("tileloaderror", () => { if (active) setLoadError(true); });
        current.map.getLayers().insertAt(layers.length + 1, layer);
        layers.push(layer);
      });
    }).catch(() => { if (active) setLoadError(true); });
    return () => { active = false; layers.forEach(layer => current.map.removeLayer(layer)); };
  }, [catalog, overview, denseLayers, revision, scope, settings, theme]);

  useEffect(() => {
    state.current?.layers.forEach(layer => layer.getSource()?.clear());
  }, [catalog, scope, revision]);

  useEffect(() => {
    const current = state.current;
    if (!bounds || !current || overview || !revision) return;
    const controller = new AbortController();
    const layers = viewLayers ? viewLayers.split(",") : [];
    const timer = setTimeout(() => {
      Promise.allSettled(layers.map(id => readOffice<MapResponse>(
        "layers/" + id + "/features?limit=500&bbox=" + bounds.join(",") + scopeQuery, controller.signal)))
        .then(responses => {
          if (controller.signal.aborted) return;
          setLoadError(responses.some(response => response.status === "rejected"));
          const dense = layers.filter((_, index) => {
            const response = responses[index];
            return response.status === "fulfilled" && response.value.items.length === 500;
          });
          setDenseLayers(old => old.length === dense.length && old.every((id, index) => id === dense[index]) ? old : dense);
          responses.forEach((response, index) => {
            const source = current.layers.get(layers[index])?.getSource();
            source?.clear();
            if (response.status === "fulfilled") {
              source?.addFeatures(response.value.items.flatMap(item => mapFeature(item.geometry, item.featureId)));
            }
          });
        });
    }, 120);
    return () => { clearTimeout(timer); controller.abort(); };
  }, [bounds, catalog, viewLayers, scopeQuery, overview, revision]);

  useEffect(() => {
    const current = state.current;
    if (!current) return;
    const features = mapFeature(selected?.geometry ?? null, selected?.featureId);
    current.focus.getSource()!.clear();
    current.focus.getSource()!.addFeatures(features);
    const shape = features[0]?.getGeometry();
    if (shape && fittedFeature.current !== selected?.featureId) {
      fittedFeature.current = selected?.featureId;
      current.map.getView().fit(buffer(shape.getExtent(), 10), { padding: [34, 34, 34, 34], maxZoom: 22 });
    }
  }, [catalog, selected]);

  useEffect(() => {
    const current = state.current;
    if (!mode || !current) return;
    const interaction = new Draw({ source: current.measurements.getSource()!, type: mode, stopClick: true });
    interaction.on("drawstart", () => current.measurements.getSource()!.clear());
    interaction.on("drawend", ({ feature }) => {
      const shape = feature.getGeometry();
      if (shape instanceof LineString) setMeasured({ mode, value: shape.getLength() });
      else if (shape instanceof Polygon) {
        setMeasured({ mode, value: shape.getArea() });
        onArea?.(new GeoJSON().writeGeometry(shape));
      }
      setMode(null);
    });
    current.map.addInteraction(interaction);
    return () => { current.map.removeInteraction(interaction); };
  }, [catalog, mode, onArea]);

  function zoom(delta: number) {
    const view = state.current?.map.getView();
    if (view) view.setZoom((view.getZoom() ?? 16) + delta);
  }

  async function fullExtent() {
    setExtentError(false);
    try {
      const visible = viewLayers ? viewLayers.split(",") : [];
      const results = await Promise.all(visible.map(id => readOffice<LayerExtent>("layers/" + id + "/extent"
        + (scope ? "?scope=" + encodeURIComponent(scope) : ""))));
      const extents = results.flatMap(item => item.bounds ? [item.bounds] : []);
      const extent = extents.reduce<Bounds | null>((a, b) => !a ? b : [
        Math.min(a[0], b[0]), Math.min(a[1], b[1]), Math.max(a[2], b[2]), Math.max(a[3], b[3]),
      ], null);
      state.current?.map.getView().fit(buffer(extent ?? catalog.extent ?? home, 4), {
        padding: [26, 26, 26, 26], maxZoom: 20,
      });
    } catch { setExtentError(true); }
  }

  function focusParcel() {
    const current = state.current;
    const shape = current?.focus.getSource()?.getFeatures()[0]?.getGeometry();
    if (shape) current?.map.getView().fit(buffer(shape.getExtent(), 10), { padding: [34, 34, 34, 34], maxZoom: 22 });
  }

  function clearMeasurement() {
    state.current?.measurements.getSource()?.clear();
    setMode(null);
    setMeasured(null);
    onArea?.("");
  }

  return <section className="workspace-map office-map" aria-label={copy.mapRegion}>
    <div className="map-strip">
      <h2><Icon name="layers" />{copy.map}</h2><bdi className="technical" dir="ltr">EPSG:22992</bdi>
    </div>
    <div className={"map-surface" + (grid ? "" : " plain-map")} dir="ltr" data-extent={bounds?.join(",")}
      data-map-source={overview || denseLayers.length ? "mvt" : "bbox"}>
      <div className="map-target" ref={mapTarget} tabIndex={0} aria-label={copy.mapRegion}
        {...middleMouseMapHandlers}
        onPointerDownCapture={event => event.currentTarget.focus({ preventScroll: true })} />
      <div className="map-controls">
        <button type="button" className="icon-button" aria-label={copy.zoomIn} title={copy.zoomIn} onClick={() => zoom(1)}><Icon name="plus" /></button>
        <button type="button" className="icon-button" aria-label={copy.zoomOut} title={copy.zoomOut} onClick={() => zoom(-1)}><Icon name="minus" /></button>
        <button type="button" className="icon-button" aria-label={labels.fullExtent} title={labels.fullExtent} onClick={fullExtent}><Icon name="fit" /></button>
        {selected?.geometry && <button type="button" className="icon-button"
          aria-label={labels.focusParcel} title={labels.focusParcel} onClick={focusParcel}><Icon name="target" /></button>}
      </div>
      <BasemapSwitcher value={basemap} onChange={setBasemap} locale={locale} />
      {(loadError || extentError || catalog.unavailable) && <p className="map-empty" role="status" dir={locale === "ar" ? "rtl" : "ltr"}>
        {extentError ? labels.extentError : labels.layerLoadError}
      </p>}
    </div>
    <div className="office-map-tools">
      <div className="office-tool-row">
        <button type="button" className="icon-button" aria-label={labels.distance} title={labels.distance}
          aria-pressed={mode === "LineString"} onClick={() => setMode(mode === "LineString" ? null : "LineString")}><Icon name="ruler" /></button>
        <button type="button" className="icon-button"
          aria-label={onArea ? (locale === "ar" ? "رسم منطقة العمل" : "Draw work area") : labels.area}
          title={onArea ? (locale === "ar" ? "رسم منطقة العمل" : "Draw work area") : labels.area}
          aria-pressed={mode === "Polygon"} onClick={() => setMode(mode === "Polygon" ? null : "Polygon")}><Icon name="area" /></button>
        {(measured || mode) && <button type="button" className="icon-button" aria-label={labels.clearMeasure}
          title={labels.clearMeasure} onClick={clearMeasurement}><Icon name="close" /></button>}
        <bdi dir="ltr" className="technical map-coordinates" aria-label={copy.coordinates}>{coordinates || "X / Y"}</bdi>
      </div>
      {mode && <p className="tool-note" role="status">{labels.measurementHint}</p>}
      {measured && <output className="tool-note" aria-label={labels.measurements}>
        <bdi dir="ltr">{new Intl.NumberFormat(locale, { maximumFractionDigits: 2 }).format(measured.value)}</bdi>
        {" "}{measured.mode === "Polygon" ? (locale === "ar" ? "م²" : "m²") : (locale === "ar" ? "م" : "m")}
      </output>}
      <details className="office-layer-menu">
        <summary><Icon name="layers" />{labels.layers}</summary>
        <label className="office-layer-row"><input type="checkbox" checked={grid} onChange={event => setGrid(event.target.checked)} />{labels.showGrid}</label>
        {catalog.layers.map((layer, index) => {
          const setting = settings[layer.layerId] ?? { visible: false, opacity: 100 };
          const label = labels[layer.layerId as keyof typeof labels] ?? layer.label;
          return <div className="office-layer-controls" key={layer.layerId}>
            <label className="office-layer-row"><input type="checkbox" checked={setting.visible} onChange={event => {
              const visible = event.target.checked;
              setSettings(previous => ({ ...previous, [layer.layerId]: { ...setting, visible } }));
            }} />
              <span className="swatch" aria-hidden="true" style={{ color: (layer.style?.imported ? layer.style.stroke : undefined)
                ?? (theme === "dark" ? palette : lightPalette)[index % palette.length] }} />
              {label}
            </label>
            <label className="opacity-control">{labels.opacity}<input aria-label={label + " " + labels.opacity}
              type="range" min="10" max="100" step="5" value={setting.opacity} onChange={event => {
                const opacity = Number(event.target.value);
                setSettings(previous => ({ ...previous, [layer.layerId]: { ...setting, opacity } }));
              }} /><bdi dir="ltr">{setting.opacity}%</bdi></label>
          </div>;
        })}
      </details>
    </div>
  </section>;
}
