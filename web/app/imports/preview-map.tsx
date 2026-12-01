
"use client";

import { useEffect, useRef } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import Projection from "ol/proj/Projection";
import Feature from "ol/Feature";
import type Geometry from "ol/geom/Geometry";
import GeoJSON from "ol/format/GeoJSON";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import { buffer, isEmpty } from "ol/extent";
import { ScaleLine } from "ol/control";
import { Circle, Fill, Stroke, Style } from "ol/style";
import { usePreferences } from "../preferences";
import { Icon } from "../icons";
import { importCopy } from "./copy";
import type { Row } from "./model";

const projection = new Projection({ code: "EPSG:22992", units: "m" });
const format = new GeoJSON();
type Source = VectorSource<Feature<Geometry>>;
type Scene = { map: OlMap; layer: VectorLayer<Source> };

function fit({ layer, map }: Scene) {
  const extent = layer.getSource()?.getExtent();
  if (extent && !isEmpty(extent)) map.getView().fit(buffer(extent, 5), { maxZoom: 20, padding: [20, 20, 20, 20] });
}

export default function PreviewMap({ rows, focused }: { rows: Row[]; focused: number | null }) {
  const { copy, locale, theme } = usePreferences();
  const labels = importCopy(locale);
  const element = useRef<HTMLDivElement>(null);
  const scene = useRef<Scene>(null);

  useEffect(() => {
    if (!element.current) return;
    const layer = new VectorLayer({ source: new VectorSource<Feature<Geometry>>() });
    const map = new OlMap({ target: element.current, layers: [layer], controls: [new ScaleLine({ units: "metric" })],
      view: new View({ projection, center: [650000, 750000], resolution: 10, maxResolution: 100000, minResolution: .025 }) });
    const state = { map, layer };
    scene.current = state;
    const observer = new ResizeObserver(() => { map.updateSize(); fit(state); });
    observer.observe(element.current);
    return () => { observer.disconnect(); map.dispose(); scene.current = null; };
  }, []);

  useEffect(() => {
    const state = scene.current;
    if (!state) return;
    const colors = theme === "dark"
      ? { ready: "#70c0a5", rejected: "#fa9a8a", duplicate: "#f5c379" }
      : { ready: "#216b54", rejected: "#9c2e13", duplicate: "#885521" };
    const styles = Object.fromEntries(Object.entries(colors).map(([status, color]) => [status, new Style({
      stroke: new Stroke({ color, width: 3, lineDash: status === "ready" ? undefined : status === "duplicate" ? [6, 4] : [2, 4] }),
      fill: new Fill({ color: color + "26" }), image: new Circle({ radius: 5, fill: new Fill({ color }) }),
    })]));
    state.layer.setStyle(feature => styles[feature.get("state")]);
    const shown = focused === null ? rows : rows.filter(row => row.sourceRow === focused);
    const source = state.layer.getSource()!;
    source.clear();
    source.addFeatures(shown.flatMap(row => {
      const geometry = row.geometry && format.readGeometry(row.geometry);
      return geometry ? [new Feature({ geometry, state: row.status })] : [];
    }));
    fit(state);
  }, [rows, focused, theme]);

  return <section className="workspace-map import-map" aria-label={labels.previewMap}>
    <div className="map-strip"><h2><Icon name="layers" />{labels.previewMap}</h2><bdi dir="ltr" className="technical">EPSG:22992</bdi></div>
    <div className="map-surface" dir="ltr">
      <div className="map-target" ref={element} tabIndex={0} aria-label={copy.mapRegion}
        onPointerDownCapture={event => event.currentTarget.focus({ preventScroll: true })} />
      <div className="map-controls">
        <button type="button" className="icon-button" aria-label={copy.resetView} onClick={() => {
          if (scene.current) fit(scene.current);
        }}><Icon name="fit" /></button>
      </div>
    </div>
    <div className="map-bottom"><span>{labels.sample}</span></div>
  </section>;
}
