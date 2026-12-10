"use client";

import { useEffect, useRef, useState } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import Feature from "ol/Feature";
import type Geometry from "ol/geom/Geometry";
import GeoJSON from "ol/format/GeoJSON";
import WKB from "ol/format/WKB";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import { ScaleLine } from "ol/control";
import { buffer, createEmpty, extend, isEmpty } from "ol/extent";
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
import { readOffice } from "../office/data";
import type { Bounds, LayerExtent, MapResponse } from "../office/types";
import type { ParcelGeometry } from "../lib/workspace";
import { usePreferences } from "../preferences";
import { reviewCopy } from "./copy";
import type { ReviewItem } from "./model";

const wkb = new WKB({ hex: true });
const geoJson = new GeoJSON();
const home: Bounds = [685950, 811150, 686700, 811580];
const vector = () => new VectorLayer({ source: new VectorSource<Feature<Geometry>>() });

type PendingFeature = {
  requestId: string;
  layerId: string;
  featureId: string | null;
  label: string;
  geometryEwkbHex: string;
};

type Scene = {
  map: OlMap;
  tileLayer: ReturnType<typeof createBasemapLayer>;
  baseParcels: ReturnType<typeof vector>;
  pendingParcels: ReturnType<typeof vector>;
  proposed: ReturnType<typeof vector>;
  prior: ReturnType<typeof vector>;
};

function reset(scene: Scene, full = false) {
  const extent = createEmpty();
  const focusLayers = full ? [scene.baseParcels, scene.pendingParcels, scene.proposed, scene.prior] : [scene.proposed, scene.prior];
  for (const layer of focusLayers) {
    const bounds = layer.getSource()?.getExtent();
    if (bounds && !isEmpty(bounds)) extend(extent, bounds);
  }
  if (isEmpty(extent)) {
    for (const layer of [scene.pendingParcels, scene.baseParcels]) {
      const bounds = layer.getSource()?.getExtent();
      if (bounds && !isEmpty(bounds)) extend(extent, bounds);
    }
  }
  if (!isEmpty(extent)) {
    scene.map.getView().fit(buffer(extent, 8), { padding: [26, 26, 26, 26], maxZoom: 20 });
  } else {
    scene.map.getView().fit(buffer(home, 8), { padding: [26, 26, 26, 26], maxZoom: 18 });
  }
}

export default function ReviewMap({
  items,
  useCurrent,
  focusGeometry,
  onSelectRequest,
  onSelectParcel,
  refreshSignal = 0,
}: {
  items: ReviewItem[];
  useCurrent: boolean;
  focusGeometry?: ParcelGeometry | null;
  onSelectRequest?: (requestId: string) => void;
  onSelectParcel?: (featureId: string) => void;
  refreshSignal?: number;
}) {
  const { copy, locale, theme } = usePreferences();
  const [basemap, setBasemap] = useBasemapPreference(theme);
  const labels = reviewCopy(locale);
  const node = useRef<HTMLDivElement>(null);
  const scene = useRef<Scene | null>(null);
  const onSelectRef = useRef(onSelectRequest);
  onSelectRef.current = onSelectRequest;
  const onSelectParcelRef = useRef(onSelectParcel);
  onSelectParcelRef.current = onSelectParcel;
  const [pendingCount, setPendingCount] = useState(0);
  const hasShapes = items.some(item => item.proposed.geometryEwkbHex || item.base?.geometryEwkbHex || item.current?.geometryEwkbHex);

  useEffect(() => {
    if (!node.current) return;
    const projection = ensureRedBeltProjection();
    const target = node.current;
    const tileLayer = createBasemapLayer(basemap);
    const baseParcels = vector();
    const pendingParcels = vector();
    const proposed = vector();
    const prior = vector();
    const map = new OlMap({
      target,
      view: new View({
        projection,
        center: [686330, 811360],
        resolution: 2,
        minResolution: 0.025,
        maxResolution: 100000,
        enableRotation: false,
      }),
      layers: [tileLayer, baseParcels, pendingParcels, proposed, prior],
      interactions: createMapInteractions(),
      controls: [new ScaleLine({ units: "metric" })],
    });
    const current = { map, tileLayer, baseParcels, pendingParcels, proposed, prior };
    scene.current = current;

    const onClick = map.on("singleclick", event => {
      const requestId = map.forEachFeatureAtPixel(
        event.pixel,
        feature => feature.get("requestId") as string | undefined,
        { layerFilter: layer => layer === pendingParcels, hitTolerance: 6 },
      );
      if (requestId) {
        onSelectRef.current?.(requestId);
        return;
      }
      const featureId = map.forEachFeatureAtPixel(
        event.pixel,
        feature => feature.getId() ?? feature.get("featureId"),
        { layerFilter: layer => layer === baseParcels, hitTolerance: 6 },
      );
      if (typeof featureId === "string" && featureId) {
        onSelectParcelRef.current?.(featureId);
      }
    });
    const onMove = map.on("pointermove", event => {
      if (event.dragging) return;
      const hit = map.forEachFeatureAtPixel(
        event.pixel,
        feature => (feature.get("requestId") as string | undefined) ?? feature.getId(),
        { layerFilter: layer => layer === pendingParcels || layer === baseParcels, hitTolerance: 6 },
      );
      target.style.cursor = hit ? "pointer" : "";
    });

    const observer = new ResizeObserver(() => {
      map.updateSize();
      reset(current);
    });
    observer.observe(target);
    return () => {
      unByKey(onClick);
      unByKey(onMove);
      observer.disconnect();
      map.dispose();
      scene.current = null;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (scene.current?.tileLayer) applyBasemapLayer(scene.current.tileLayer, basemap);
  }, [basemap]);

  useEffect(() => {
    if (!scene.current) return;
    const { baseParcels, pendingParcels, prior, proposed } = scene.current;
    const dark = theme === "dark";
    const previousColor = useCurrent ? (dark ? "#a78bfa" : "#6d28d9") : (dark ? "#94a3b8" : "#475569");
    const nextColor = dark ? "#ef4444" : "#dc1f26";

    baseParcels.setStyle(new Style({
      stroke: new Stroke({ color: dark ? "rgba(148, 163, 184, 0.58)" : "rgba(51, 65, 85, 0.62)", width: 1.5 }),
      fill: new Fill({ color: dark ? "rgba(148, 163, 184, 0.08)" : "rgba(51, 65, 85, 0.06)" }),
      image: new Circle({ radius: 3, fill: new Fill({ color: dark ? "#94a3b8" : "#475569" }) }),
    }));
    pendingParcels.setStyle(new Style({
      stroke: new Stroke({ color: "#F59E0B", width: 3 }),
      fill: new Fill({ color: "rgba(245, 158, 11, 0.28)" }),
      image: new Circle({ radius: 5, fill: new Fill({ color: "#F59E0B" }) }),
    }));
    prior.setStyle(new Style({
      stroke: new Stroke({ color: previousColor, width: 2.5, lineDash: useCurrent ? [2, 5] : [8, 5] }),
      fill: new Fill({ color: dark ? "rgba(148, 163, 184, 0.14)" : "rgba(71, 85, 105, 0.09)" }),
      image: new Circle({ radius: 5, stroke: new Stroke({ color: previousColor, width: 2, lineDash: [3, 2] }) }),
    }));
    proposed.setStyle(new Style({
      stroke: new Stroke({ color: nextColor, width: 3 }),
      fill: new Fill({ color: dark ? "rgba(239, 68, 68, 0.24)" : "rgba(220, 31, 38, 0.18)" }),
      image: new Circle({ radius: 5, fill: new Fill({ color: nextColor }) }),
    }));
  }, [theme, useCurrent]);

  // Immediately load all approved NAC cp_parcel vectors + overlay pending-review Amber parcels.
  useEffect(() => {
    const current = scene.current;
    if (!current) return;
    const abort = new AbortController();

    async function loadAll() {
      try {
        const ext = await readOffice<LayerExtent>("layers/cp_parcel/extent", abort.signal).catch(() => null);
        const bounds = ext?.bounds ?? home;
        const expanded = [bounds[0] - 250, bounds[1] - 250, bounds[2] + 250, bounds[3] + 250];
        const [allFeatures, pending] = await Promise.all([
          readOffice<MapResponse>(`layers/cp_parcel/features?limit=500&bbox=${expanded.join(",")}`, abort.signal).catch(() => null),
          readOffice<PendingFeature[]>("review/requests/pending-features", abort.signal).catch(() => []),
        ]);
        if (abort.signal.aborted || !scene.current) return;

        const baseSource = scene.current.baseParcels.getSource();
        if (baseSource && allFeatures?.items) {
          baseSource.clear();
          baseSource.addFeatures(allFeatures.items.flatMap(item => {
            const geom = item.geometry ? geoJson.readGeometry(item.geometry) : null;
            if (!geom) return [];
            const f = new Feature(geom);
            f.setId(item.featureId);
            return [f];
          }));
        }

        const pendingSource = scene.current.pendingParcels.getSource();
        if (pendingSource) {
          pendingSource.clear();
          const overlay = (pending ?? []).flatMap(row => {
            try {
              const geom = row.geometryEwkbHex ? wkb.readGeometry(row.geometryEwkbHex) : null;
              if (!geom) return [];
              const f = new Feature(geom);
              f.set("requestId", row.requestId);
              f.set("parcelLabel", row.label);
              return [f];
            } catch {
              return [];
            }
          });
          pendingSource.addFeatures(overlay);
          const distinctRequests = new Set(overlay.map(f => String(f.get("requestId") ?? "")).filter(Boolean));
          setPendingCount(distinctRequests.size);
        }

        if (!hasShapes) {
          reset(scene.current, true);
        }
      } catch { /* keep resilient map intact */ }
    }

    void loadAll();
    const onRefresh = () => { void loadAll(); };
    window.addEventListener("acud:map-updated", onRefresh);
    window.addEventListener("acud:work-updated", onRefresh);
    return () => {
      abort.abort();
      window.removeEventListener("acud:map-updated", onRefresh);
      window.removeEventListener("acud:work-updated", onRefresh);
    };
  }, [refreshSignal, hasShapes]);

  useEffect(() => {
    const current = scene.current;
    if (!current) return;
    function populate(layer: Scene["prior"], hexes: (string | null | undefined)[]) {
      const source = layer.getSource()!;
      source.clear();
      source.addFeatures(hexes.flatMap(hex => {
        const item = hex && wkb.readFeature(hex);
        return item ? [item] : [];
      }));
    }
    populate(current.prior, items.map(item => (useCurrent ? item.current?.archived ? null : item.current?.geometryEwkbHex : item.base?.geometryEwkbHex)));
    const proposedSrc = current.proposed.getSource()!;
    proposedSrc.clear();
    if (items.length > 0) {
      proposedSrc.addFeatures(items.flatMap(item => {
        const hex = item.proposed.archived ? null : item.proposed.geometryEwkbHex;
        const f = hex && wkb.readFeature(hex);
        return f ? [f] : [];
      }));
    } else if (focusGeometry) {
      try {
        const g = geoJson.readGeometry(focusGeometry);
        if (g) proposedSrc.addFeature(new Feature(g));
      } catch { /* ignore invalid focus geometry */ }
    }
    reset(current);
  }, [items, useCurrent, focusGeometry]);

  function zoom(delta: number) {
    const view = scene.current?.map.getView();
    if (view) view.setZoom((view.getZoom() ?? 16) + delta);
  }

  return (
    <section className="workspace-map review-map" aria-label={labels.mapComparison}>
      <div className="map-strip">
        <h2><Icon name="layers" size={17} />{copy.map}</h2>
        <bdi dir="ltr" className="technical">EPSG:22992</bdi>
      </div>
      <div className="map-surface" dir="ltr">
        <div
          className="map-target"
          ref={node}
          tabIndex={0}
          aria-label={copy.mapRegion}
          {...middleMouseMapHandlers}
          onPointerDownCapture={event => event.currentTarget.focus({ preventScroll: true })}
        />
        <div className="map-controls">
          <button type="button" className="icon-button" aria-label={copy.zoomIn} onClick={() => zoom(1)}>
            <Icon name="plus" size={16} />
          </button>
          <button type="button" className="icon-button" aria-label={copy.zoomOut} onClick={() => zoom(-1)}>
            <Icon name="minus" size={16} />
          </button>
          <button type="button" className="icon-button" aria-label={copy.resetView} onClick={() => scene.current && reset(scene.current, true)}>
            <Icon name="fit" size={16} />
          </button>
        </div>
        <BasemapSwitcher value={basemap} onChange={setBasemap} locale={locale} />
        {!hasShapes && items.length > 0 && <p className="map-empty" role="status">{labels.noGeometry}</p>}
      </div>
      <div className="map-bottom">
        <div className="map-legend">
          <span>
            <span className="swatch pending" style={{ color: "#f59e0b", borderBlockStartWidth: "3px" }} aria-hidden="true" />
            {locale === "ar" ? "بانتظار المراجعة" : "Pending Review"}
            {pendingCount > 0 && ` (${pendingCount})`}
          </span>
          <span><span className="swatch approved" aria-hidden="true" />{useCurrent ? labels.current : labels.before}</span>
          <span><span className="swatch proposed" aria-hidden="true" />{labels.proposed}</span>
        </div>
      </div>
    </section>
  );
}
