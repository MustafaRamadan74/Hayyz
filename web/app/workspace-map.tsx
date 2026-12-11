"use client";

import { useEffect, useRef, useState } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import Projection from "ol/proj/Projection";
import GeoJSON from "ol/format/GeoJSON";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import Feature from "ol/Feature";
import LineString from "ol/geom/LineString";
import Point from "ol/geom/Point";
import { Fill, Stroke, Style, Circle as CircleStyle } from "ol/style";
import { ScaleLine } from "ol/control";
import { boundingExtent, isEmpty } from "ol/extent";
import type { Extent } from "ol/extent";
import type { Geometry } from "ol/geom";
import type { ParcelMapFeature, Theme } from "./lib/workspace";
import { Icon } from "./icons";
import { createMapInteractions, middleMouseMapHandlers } from "./lib/basemaps";
import { usePreferences } from "./preferences";

const projection = new Projection({ code: "EPSG:22992", units: "m" });
const mapLayers = ["approved", "cad", "proposed", "snap", "highlight"] as const;
type LayerKey = typeof mapLayers[number];
type MapState = { map: OlMap; layers: Record<LayerKey, VectorLayer<VectorSource<Feature<Geometry>>>>; extent: Extent | null };

export type MapHealthBand = {
  featureId: string;
  colorBand: string;
  action?: string;
  score?: number;
};

function healthBandFill(band: string, dark: boolean): string {
  switch (band.toLowerCase()) {
    case "green":
      return dark ? "rgba(16, 185, 129, 0.42)" : "rgba(22, 163, 74, 0.28)";
    case "blue":
      return dark ? "rgba(59, 130, 246, 0.42)" : "rgba(37, 99, 235, 0.28)";
    case "yellow":
      return dark ? "rgba(245, 158, 11, 0.45)" : "rgba(217, 119, 6, 0.30)";
    case "red":
      return dark ? "rgba(239, 68, 68, 0.50)" : "rgba(220, 38, 38, 0.34)";
    default:
      return dark ? "rgba(148, 163, 184, 0.3)" : "rgba(100, 116, 139, 0.22)";
  }
}

function healthBandStroke(band: string): string {
  switch (band.toLowerCase()) {
    case "green": return "#10b981";
    case "blue": return "#3b82f6";
    case "yellow": return "#f59e0b";
    case "red": return "#ef4444";
    default: return "#94a3b8";
  }
}

function styles(theme: Theme, highlightPulse: boolean) {
  const dark = theme === "dark";
  return {
    approved: new Style({
      fill: new Fill({ color: dark ? "rgba(56, 112, 102, .45)" : "rgba(63, 129, 104, .18)" }),
      stroke: new Stroke({ color: dark ? "#70c0a5" : "#216b54", width: 2 }),
    }),
    cad: new Style({ stroke: new Stroke({ color: dark ? "#b4aeff" : "#5c41a9", width: 2.6, lineDash: [3, 6] }) }),
    proposed: new Style({ stroke: new Stroke({ color: dark ? "#f5c379" : "#963e0e", width: 2.5, lineDash: [9, 4] }) }),
    snap: new Style({
      image: new CircleStyle({
        radius: 6,
        fill: new Fill({ color: dark ? "#f5f3e2" : "#fafffa" }),
        stroke: new Stroke({ color: dark ? "#131716" : "#303a29", width: 2.5 }),
      }),
    }),
    highlight: new Style({
      fill: new Fill({ color: highlightPulse ? "rgba(220, 31, 38, 0.36)" : "rgba(245, 158, 11, 0.28)" }),
      stroke: new Stroke({ color: highlightPulse ? "#dc1f26" : "#f59e0b", width: highlightPulse ? 3.8 : 2.8 }),
    }),
  };
}

export default function WorkspaceMap({
  features,
  selected,
  sample,
  highlightFeatureIds,
  highlightReason,
  onClearHighlight,
  healthOverlay,
  showHealthOverlay = false,
}: {
  features: ParcelMapFeature[];
  selected?: string;
  sample?: boolean;
  highlightFeatureIds?: string[];
  highlightReason?: string | null;
  onClearHighlight?: () => void;
  healthOverlay?: MapHealthBand[];
  showHealthOverlay?: boolean;
}) {
  const { copy, theme, locale } = usePreferences();
  const target = useRef<HTMLDivElement>(null);
  const state = useRef<MapState | null>(null);
  const [visible, setVisible] = useState({ approved: true, cad: true, proposed: true, snap: true, highlight: true });
  const [coordinates, setCoordinates] = useState<string | null>(null);
  const [pulsePhase, setPulsePhase] = useState(true);
  const available = sample ? (["approved", "cad", "proposed", "snap"] as const) : (["approved"] as const);
  const highlightSet = new Set((highlightFeatureIds ?? []).map(x => x.toLowerCase()));

  useEffect(() => {
    if (!highlightFeatureIds || highlightFeatureIds.length === 0) return;
    const timer = window.setInterval(() => setPulsePhase(v => !v), 750);
    return () => window.clearInterval(timer);
  }, [highlightFeatureIds]);

  useEffect(() => {
    if (!target.current) return;
    const container = target.current;
    const formatter = new GeoJSON();
    const approved = features.flatMap(item => {
      const geometry = formatter.readGeometry(item.geometry);
      if (!geometry) return [];
      const feature = new Feature(geometry);
      feature.setId(item.featureId);
      return [feature];
    });
    const active = approved.find(feature => feature.getId() === selected)?.getGeometry();
    const proposed = active?.clone();
    if (proposed) {
      proposed.scale(.85, .84);
      proposed.translate(4, -2);
    }
    const proposedExtent = proposed?.getExtent();
    const cad = new LineString([[686000, 811200], [686060, 811200], [686060, 811240], [686000, 811240], [686000, 811200]]);
    const layers: Record<LayerKey, VectorLayer<VectorSource<Feature<Geometry>>>> = {
      approved: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: approved }) }),
      cad: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: sample ? [new Feature(cad)] : [] }) }),
      proposed: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: sample && proposed ? [new Feature(proposed)] : [] }) }),
      snap: new VectorLayer({
        source: new VectorSource<Feature<Geometry>>({
          features: sample && proposedExtent ? [new Feature(new Point([proposedExtent[2], proposedExtent[3]]))] : [],
        }),
      }),
      highlight: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: [] }), zIndex: 25 }),
    };
    const approvedExtent = layers.approved.getSource()!.getExtent();
    const view = new View({ projection, center: [686300, 811350], zoom: 17, minZoom: 12, maxZoom: 24, enableRotation: false });
    const map = new OlMap({
      target: container,
      view,
      layers: Object.values(layers),
      interactions: createMapInteractions(),
      controls: [new ScaleLine({ units: "metric" })],
    });
    state.current = { map, layers, extent: approvedExtent };
    if (approvedExtent && !isEmpty(approvedExtent)) {
      view.fit(approvedExtent, { padding: [48, 48, 56, 48], maxZoom: 22 });
    }
    map.on("pointermove", event => {
      if (!event.dragging) setCoordinates(event.coordinate.map(number => number.toFixed(2)).join(" / "));
    });
    const observer = new ResizeObserver(() => map.updateSize());
    observer.observe(container);
    return () => { observer.disconnect(); map.dispose(); state.current = null; };
  }, [features, selected, sample]);

  // Apply theme, health band coloring, and highlight pulse + fly-to
  useEffect(() => {
    const current = state.current;
    if (!current) return;
    const palette = styles(theme, pulsePhase);
    const dark = theme === "dark";
    const healthMap = new Map<string, MapHealthBand>(
      (healthOverlay ?? []).map(h => [h.featureId.toLowerCase(), h]),
    );

    if (showHealthOverlay && healthMap.size > 0) {
      current.layers.approved.setStyle(feature => {
        const fid = String(feature.getId() ?? "").toLowerCase();
        const item = healthMap.get(fid);
        if (!item) return palette.approved;
        return new Style({
          fill: new Fill({ color: healthBandFill(item.colorBand, dark) }),
          stroke: new Stroke({ color: healthBandStroke(item.colorBand), width: 2.2 }),
        });
      });
    } else {
      current.layers.approved.setStyle(palette.approved);
    }

    current.layers.cad.setStyle(palette.cad);
    current.layers.proposed.setStyle(palette.proposed);
    current.layers.snap.setStyle(palette.snap);
    current.layers.highlight.setStyle(palette.highlight);

    for (const key of mapLayers) {
      current.layers[key].setVisible(visible[key]);
    }
  }, [features, selected, sample, theme, visible, pulsePhase, showHealthOverlay, healthOverlay]);

  useEffect(() => {
    const current = state.current;
    if (!current) return;
    const hlSource = current.layers.highlight.getSource();
    if (!hlSource) return;
    hlSource.clear();

    if (!highlightFeatureIds || highlightFeatureIds.length === 0) return;
    const allFeatures = current.layers.approved.getSource()?.getFeatures() ?? [];
    const matched = allFeatures.filter(f => highlightSet.has(String(f.getId() ?? "").toLowerCase()));
    if (matched.length === 0) return;

    const clones = matched.map(f => {
      const clone = f.clone();
      clone.setId(f.getId());
      return clone;
    });
    hlSource.addFeatures(clones);

    const ext = boundingExtent(clones.map(c => c.getGeometry()!.getExtent()));
    if (ext && !isEmpty(ext)) {
      current.map.getView().fit(ext, { padding: [52, 52, 52, 52], maxZoom: 21, duration: 600 });
    }
  }, [highlightFeatureIds, features]);

  function zoom(delta: number) {
    const view = state.current?.map.getView();
    if (view) view.setZoom((view.getZoom() ?? 18) + delta);
  }

  function fit() {
    const current = state.current;
    if (current?.extent && !isEmpty(current.extent)) {
      current.map.getView().fit(current.extent, { padding: [48, 48, 56, 48], maxZoom: 22, duration: 400 });
    }
  }

  return (
    <section className="workspace-map" aria-label={copy.mapRegion}>
      <div className="map-strip">
        <h2><Icon name="layers" />{sample ? copy.sample : copy.map}</h2>
        <bdi className="technical" dir="ltr">EPSG:22992</bdi>
      </div>
      <div className="map-surface" dir="ltr">
        <div className="map-target" ref={target} tabIndex={0} aria-label={copy.mapRegion} {...middleMouseMapHandlers} />
        {highlightFeatureIds && highlightFeatureIds.length > 0 && (
          <div className="map-highlight-banner" dir={locale === "ar" ? "rtl" : "ltr"} role="status">
            <span className="map-highlight-dot" aria-hidden="true" />
            <span className="map-highlight-text">
              {highlightReason || (locale === "ar" ? `تحديد ${highlightFeatureIds.length} قطعة على الخريطة` : `${highlightFeatureIds.length} parcel(s) highlighted`)}
            </span>
            {onClearHighlight && (
              <button
                type="button"
                className="map-highlight-clear"
                onClick={() => {
                  onClearHighlight();
                  fit();
                }}
                aria-label={locale === "ar" ? "إلغاء التحديد" : "Clear highlight"}
              >
                <Icon name="close" size={14} />
              </button>
            )}
          </div>
        )}
        <div className="map-controls">
          <button type="button" className="icon-button" aria-label={copy.zoomIn} title={copy.zoomIn} onClick={() => zoom(1)}><Icon name="plus" /></button>
          <button type="button" className="icon-button" aria-label={copy.zoomOut} title={copy.zoomOut} onClick={() => zoom(-1)}><Icon name="minus" /></button>
          <button type="button" className="icon-button" aria-label={copy.resetView} title={copy.resetView} onClick={fit}><Icon name="fit" /></button>
        </div>
        {!features.length && <p className="map-empty" role="status">{copy.noParcel}</p>}
      </div>
      <div className="map-bottom">
        <div className="map-legend" role="group" aria-label={copy.layerLegend}>
          {available.map(key => (
            <button
              type="button"
              key={key}
              aria-pressed={visible[key]}
              onClick={() => setVisible(current => ({ ...current, [key]: !current[key] }))}
            >
              <span className={"swatch " + key} aria-hidden="true" />{copy[key]}
            </button>
          ))}
          {showHealthOverlay && (
            <span className="map-health-pills" aria-label={locale === "ar" ? "أشرطة الحالة الصحية" : "Health bands"}>
              <span className="health-dot green" title="Green" />
              <span className="health-dot blue" title="Blue" />
              <span className="health-dot yellow" title="Yellow" />
              <span className="health-dot red" title="Red" />
            </span>
          )}
        </div>
        <bdi dir="ltr" className="technical map-coordinates" aria-label={copy.coordinates}>{coordinates ?? "X / Y"}</bdi>
      </div>
    </section>
  );
}
