"use client";

import { useEffect, useRef, useState } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import GeoJSON from "ol/format/GeoJSON";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import Feature from "ol/Feature";
import LineString from "ol/geom/LineString";
import Point from "ol/geom/Point";
import { Fill, Stroke, Style, Text, Circle as CircleStyle } from "ol/style";
import { Attribution, ScaleLine } from "ol/control";
import { createEmpty, extend, isEmpty } from "ol/extent";
import type { Extent } from "ol/extent";
import type { Geometry } from "ol/geom";
import type { CadLayer } from "./editor/cad";
import type { ParcelMapFeature, Theme } from "./lib/workspace";
import { Icon } from "./icons";
import { createBasemapLayer, createMapInteractions, ensureRedBeltProjection, middleMouseMapHandlers } from "./lib/basemaps";
import { usePreferences } from "./preferences";

const mapLayers = ["approved", "cad", "proposed", "snap", "highlight"] as const;
type LayerKey = typeof mapLayers[number];
type MapState = { map: OlMap; layers: Record<LayerKey, VectorLayer<VectorSource<Feature<Geometry>>>>; extent: Extent | null };

function styles(theme: Theme) {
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
      fill: new Fill({ color: "rgba(237, 73, 38, 0.46)" }),
      stroke: new Stroke({ color: "#a82010", width: 4 }),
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
  cadLayers,
}: {
  features: ParcelMapFeature[];
  selected?: string;
  sample?: boolean;
  highlightFeatureIds?: string[];
  highlightReason?: string | null;
  onClearHighlight?: () => void;
  cadLayers?: CadLayer[];
}) {
  const { copy, theme, locale } = usePreferences();
  const target = useRef<HTMLDivElement>(null);
  const state = useRef<MapState | null>(null);
  const [visible, setVisible] = useState({ approved: true, cad: true, proposed: true, snap: true, highlight: true });
  const [coordinates, setCoordinates] = useState<string | null>(null);
  const [basemapReady, setBasemapReady] = useState(false);
  const available = sample ? (["approved", "cad", "proposed", "snap"] as const) : cadLayers ? (["approved", "cad"] as const) : (["approved"] as const);

  useEffect(() => {
    if (!target.current) return;
    const projection = ensureRedBeltProjection();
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
    const cadFeatures = cadLayers?.flatMap(layer => [
      ...layer.paths.map(path => new Feature<Geometry>(path.length === 1 ? new Point(path[0]) : new LineString(path))),
      ...(layer.labels ?? []).map(label => new Feature<Geometry>({ geometry: new Point(label.position), cadText: label.text })),
    ]) ?? [];
    const layers: Record<LayerKey, VectorLayer<VectorSource<Feature<Geometry>>>> = {
      approved: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: approved }) }),
      cad: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: sample ? [new Feature(cad), ...cadFeatures] : cadFeatures }) }),
      proposed: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: sample && proposed ? [new Feature(proposed)] : [] }) }),
      snap: new VectorLayer({
        source: new VectorSource<Feature<Geometry>>({
          features: sample && proposedExtent ? [new Feature(new Point([proposedExtent[2], proposedExtent[3]]))] : [],
        }),
      }),
      highlight: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: [] }), zIndex: 25 }),
    };
    const approvedExtent = layers.approved.getSource()!.getExtent() ?? createEmpty();
    const cadExtent = layers.cad.getSource()?.getExtent();
    if (cadFeatures.length && cadExtent) extend(approvedExtent, cadExtent);
    const view = new View({ projection, center: [686300, 811350], zoom: 17, minZoom: 12, maxZoom: 24, enableRotation: false });
    const basemap = createBasemapLayer("satellite");
    basemap.getSource()?.once("tileloadend", () => setBasemapReady(true));
    const map = new OlMap({
      target: container,
      view,
      layers: [basemap, ...Object.values(layers)],
      interactions: createMapInteractions(),
      controls: [new ScaleLine({ units: "metric" }), new Attribution({ collapsible: false })],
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
  }, [features, selected, sample, cadLayers]);

  // Apply the current theme and layer visibility
  useEffect(() => {
    const current = state.current;
    if (!current) return;
    const palette = styles(theme);
    current.layers.approved.setStyle(palette.approved);
    current.layers.cad.setStyle(feature => {
      const text = feature.get("cadText") as string | undefined;
      return text ? new Style({ text: new Text({
        text, font: "600 13px Cairo, sans-serif", overflow: true,
        fill: new Fill({ color: "#351683" }), stroke: new Stroke({ color: "#ffffff", width: 3 }),
      }) }) : palette.cad;
    });
    current.layers.proposed.setStyle(palette.proposed);
    current.layers.snap.setStyle(palette.snap);
    current.layers.highlight.setStyle(palette.highlight);

    for (const key of mapLayers) {
      current.layers[key].setVisible(visible[key]);
    }
  }, [features, selected, sample, theme, visible]);

  useEffect(() => {
    const current = state.current;
    if (!current) return;
    const hlSource = current.layers.highlight.getSource();
    if (!hlSource) return;
    hlSource.clear();

    if (!highlightFeatureIds || highlightFeatureIds.length === 0) return;
    const highlightSet = new Set(highlightFeatureIds.map(id => id.toLowerCase()));
    const allFeatures = current.layers.approved.getSource()?.getFeatures() ?? [];
    const matched = allFeatures.filter(f => highlightSet.has(String(f.getId() ?? "").toLowerCase()));
    if (matched.length === 0) return;

    const clones = matched.map(f => {
      const clone = f.clone();
      clone.setId(f.getId());
      return clone;
    });
    hlSource.addFeatures(clones);

    const ext = createEmpty();
    for (const clone of clones) extend(ext, clone.getGeometry()!.getExtent());
    if (ext && !isEmpty(ext)) {
      current.map.getView().fit(ext, { padding: [52, 52, 52, 52], maxZoom: clones.length === 1 ? 19 : 20, duration: 600 });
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
    <section className="workspace-map" aria-label={copy.mapRegion} data-basemap-ready={basemapReady}>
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
        </div>
        <bdi dir="ltr" className="technical map-coordinates" aria-label={copy.coordinates}>{coordinates ?? "X / Y"}</bdi>
      </div>
    </section>
  );
}
