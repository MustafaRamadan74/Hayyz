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
import { isEmpty } from "ol/extent";
import type { Extent } from "ol/extent";
import type { Geometry } from "ol/geom";
import type { ParcelMapFeature, Theme } from "./lib/workspace";
import { Icon } from "./icons";
import { createMapInteractions, middleMouseMapHandlers } from "./lib/basemaps";
import { usePreferences } from "./preferences";

const projection = new Projection({ code: "EPSG:22992", units: "m" });
const mapLayers = ["approved", "cad", "proposed", "snap"] as const;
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
    snap: new Style({ image: new CircleStyle({ radius: 6,
      fill: new Fill({ color: dark ? "#f5f3e2" : "#fafffa" }),
      stroke: new Stroke({ color: dark ? "#131716" : "#303a29", width: 2.5 }),
    }) }),
  };
}

export default function WorkspaceMap({ features, selected, sample }: {
  features: ParcelMapFeature[]; selected?: string; sample?: boolean;
}) {
  const { copy, theme } = usePreferences();
  const target = useRef<HTMLDivElement>(null);
  const state = useRef<MapState | null>(null);
  const [visible, setVisible] = useState({ approved: true, cad: true, proposed: true, snap: true });
  const [coordinates, setCoordinates] = useState<string | null>(null);
  const available = sample ? mapLayers : (["approved"] as const);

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
    const cad = new LineString([[686000,811200],[686060,811200],[686060,811240],[686000,811240],[686000,811200]]);
    const layers = {
      approved: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: approved }) }),
      cad: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: sample ? [new Feature(cad)] : [] }) }),
      proposed: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: sample && proposed ? [new Feature(proposed)] : [] }) }),
      snap: new VectorLayer({ source: new VectorSource<Feature<Geometry>>({ features: sample && proposedExtent
        ? [new Feature(new Point([proposedExtent[2], proposedExtent[3]]))] : [] }) }),
    };
    const approvedExtent = layers.approved.getSource()!.getExtent();
    const view = new View({ projection, center: [686030,811220], zoom: 19, minZoom: 12, maxZoom: 24, enableRotation: false });
    const map = new OlMap({ target: container, view, layers: Object.values(layers),
      interactions: createMapInteractions(),
      controls: [new ScaleLine({ units: "metric" })] });
    state.current = { map, layers, extent: approvedExtent };
    if (approvedExtent && !isEmpty(approvedExtent)) {
      view.fit(approvedExtent, { padding: [56, 56, 64, 56], maxZoom: 22 });
    }
    map.on("pointermove", event => {
      if (!event.dragging) setCoordinates(event.coordinate.map(number => number.toFixed(2)).join(" / "));
    });
    const observer = new ResizeObserver(() => map.updateSize());
    observer.observe(container);
    return () => { observer.disconnect(); map.dispose(); state.current = null; };
  }, [features, selected, sample]);

  useEffect(() => {
    const map = state.current;
    if (!map) return;
    const palette = styles(theme);
    for (const key of mapLayers) {
      map.layers[key].setStyle(palette[key]);
      map.layers[key].setVisible(visible[key]);
    }
  }, [features, selected, sample, theme, visible]);

  function zoom(delta: number) {
    const view = state.current?.map.getView();
    if (view) view.setZoom((view.getZoom() ?? 19) + delta);
  }

  function fit() {
    const current = state.current;
    if (current?.extent && !isEmpty(current.extent)) {
      current.map.getView().fit(current.extent, { padding: [56, 56, 64, 56], maxZoom: 22 });
    }
  }

  return <section className="workspace-map" aria-label={copy.mapRegion}>
    <div className="map-strip">
      <h2><Icon name="layers" />{sample ? copy.sample : copy.map}</h2>
      <bdi className="technical" dir="ltr">EPSG:22992</bdi>
    </div>
    <div className="map-surface" dir="ltr">
      <div className="map-target" ref={target} tabIndex={0} aria-label={copy.mapRegion} {...middleMouseMapHandlers} />
      <div className="map-controls">
        <button type="button" className="icon-button" aria-label={copy.zoomIn} title={copy.zoomIn} onClick={() => zoom(1)}><Icon name="plus" /></button>
        <button type="button" className="icon-button" aria-label={copy.zoomOut} title={copy.zoomOut} onClick={() => zoom(-1)}><Icon name="minus" /></button>
        <button type="button" className="icon-button" aria-label={copy.resetView} title={copy.resetView} onClick={fit}><Icon name="fit" /></button>
      </div>
      {!features.length && <p className="map-empty" role="status">{copy.noParcel}</p>}
    </div>
    <div className="map-bottom">
      <div className="map-legend" role="group" aria-label={copy.layerLegend}>
        {available.map(key => <button type="button" key={key} aria-pressed={visible[key]} onClick={() => {
          setVisible(current => ({ ...current, [key]: !current[key] }));
        }}><span className={"swatch " + key} aria-hidden="true" />{copy[key]}</button>)}
      </div>
      <bdi dir="ltr" className="technical map-coordinates" aria-label={copy.coordinates}>{coordinates ?? "X / Y"}</bdi>
    </div>
  </section>;
}
