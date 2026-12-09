"use client";

import { useEffect, useRef } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import Feature from "ol/Feature";
import type Geometry from "ol/geom/Geometry";
import GeoJSON from "ol/format/GeoJSON";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import { buffer, isEmpty } from "ol/extent";
import { ScaleLine } from "ol/control";
import { Circle, Fill, Stroke, Style } from "ol/style";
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
import { Icon } from "../icons";
import { importCopy } from "./copy";
import type { Row } from "./model";

const format = new GeoJSON();
type Source = VectorSource<Feature<Geometry>>;
type Scene = {
  map: OlMap;
  tileLayer: ReturnType<typeof createBasemapLayer>;
  layer: VectorLayer<Source>;
};

function fit({ layer, map }: Scene) {
  const extent = layer.getSource()?.getExtent();
  if (extent && !isEmpty(extent)) map.getView().fit(buffer(extent, 5), { maxZoom: 20, padding: [20, 20, 20, 20] });
}

export default function PreviewMap({ rows, focused }: { rows: Row[]; focused: number | null }) {
  const { copy, locale, theme } = usePreferences();
  const [basemap, setBasemap] = useBasemapPreference(theme);
  const labels = importCopy(locale);
  const element = useRef<HTMLDivElement>(null);
  const scene = useRef<Scene>(null);

  useEffect(() => {
    if (!element.current) return;
    const projection = ensureRedBeltProjection();
    const tileLayer = createBasemapLayer(basemap);
    const layer = new VectorLayer({ source: new VectorSource<Feature<Geometry>>() });
    const map = new OlMap({
      target: element.current,
      layers: [tileLayer, layer],
      interactions: createMapInteractions(),
      controls: [new ScaleLine({ units: "metric" })],
      view: new View({
        projection,
        center: [686330, 811360],
        resolution: 10,
        maxResolution: 100000,
        minResolution: 0.025,
      }),
    });
    const state = { map, tileLayer, layer };
    scene.current = state;
    const observer = new ResizeObserver(() => {
      map.updateSize();
      fit(state);
    });
    observer.observe(element.current);
    return () => {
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
    const state = scene.current;
    if (!state) return;
    const colors = theme === "dark"
      ? { ready: "#10b981", rejected: "#ef4444", duplicate: "#f59e0b" }
      : { ready: "#16a34a", rejected: "#dc2626", duplicate: "#d97706" };
    const styles = Object.fromEntries(Object.entries(colors).map(([status, color]) => [status, new Style({
      stroke: new Stroke({ color, width: 3, lineDash: status === "ready" ? undefined : status === "duplicate" ? [6, 4] : [2, 4] }),
      fill: new Fill({ color: color + "26" }),
      image: new Circle({ radius: 5, fill: new Fill({ color }) }),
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

  return (
    <section className="workspace-map import-map" aria-label={labels.previewMap}>
      <div className="map-strip">
        <h2><Icon name="layers" size={17} />{labels.previewMap}</h2>
        <bdi dir="ltr" className="technical">EPSG:22992</bdi>
      </div>
      <div className="map-surface" dir="ltr">
        <div
          className="map-target"
          ref={element}
          tabIndex={0}
          aria-label={copy.mapRegion}
          {...middleMouseMapHandlers}
          onPointerDownCapture={event => event.currentTarget.focus({ preventScroll: true })}
        />
        <div className="map-controls">
          <button type="button" className="icon-button" aria-label={copy.resetView} onClick={() => {
            if (scene.current) fit(scene.current);
          }}>
            <Icon name="fit" size={16} />
          </button>
        </div>
        <BasemapSwitcher value={basemap} onChange={setBasemap} locale={locale} />
      </div>
      <div className="map-bottom"><span>{labels.sample}</span></div>
    </section>
  );
}
