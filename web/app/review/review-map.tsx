"use client";

import { useEffect, useRef } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import Feature from "ol/Feature";
import type Geometry from "ol/geom/Geometry";
import WKB from "ol/format/WKB";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import { ScaleLine } from "ol/control";
import { buffer, createEmpty, extend, isEmpty } from "ol/extent";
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
import { reviewCopy } from "./copy";
import type { ReviewItem } from "./model";

const format = new WKB({ hex: true });
const vector = () => new VectorLayer({ source: new VectorSource<Feature<Geometry>>() });
type Scene = {
  map: OlMap;
  tileLayer: ReturnType<typeof createBasemapLayer>;
  proposed: ReturnType<typeof vector>;
  prior: ReturnType<typeof vector>;
};

function reset(scene: Scene) {
  const extent = createEmpty();
  for (const layer of [scene.proposed, scene.prior]) {
    const bounds = layer.getSource()?.getExtent();
    if (bounds) extend(extent, bounds);
  }
  if (!isEmpty(extent)) scene.map.getView().fit(buffer(extent, 3), { padding: [24, 24, 24, 24], maxZoom: 21 });
}

export default function ReviewMap({ items, useCurrent }: { items: ReviewItem[]; useCurrent: boolean }) {
  const { copy, locale, theme } = usePreferences();
  const [basemap, setBasemap] = useBasemapPreference(theme);
  const labels = reviewCopy(locale);
  const node = useRef<HTMLDivElement>(null);
  const scene = useRef<Scene | null>(null);
  const hasShapes = items.some(item => item.proposed.geometryEwkbHex || item.base?.geometryEwkbHex || item.current?.geometryEwkbHex);

  useEffect(() => {
    if (!node.current) return;
    const projection = ensureRedBeltProjection();
    const target = node.current;
    const tileLayer = createBasemapLayer(basemap);
    const proposed = vector(), prior = vector();
    const map = new OlMap({
      target,
      view: new View({
        projection,
        center: [686330, 811360],
        resolution: 1,
        minResolution: 0.025,
        maxResolution: 100000,
        enableRotation: false,
      }),
      layers: [tileLayer, proposed, prior],
      interactions: createMapInteractions(),
      controls: [new ScaleLine({ units: "metric" })],
    });
    const current = { map, tileLayer, proposed, prior };
    scene.current = current;
    const observer = new ResizeObserver(() => {
      map.updateSize();
      reset(current);
    });
    observer.observe(target);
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
    if (!scene.current) return;
    const { prior, proposed } = scene.current;
    const dark = theme === "dark";
    const previousColor = useCurrent ? (dark ? "#a78bfa" : "#6d28d9") : (dark ? "#94a3b8" : "#475569");
    const nextColor = dark ? "#ef4444" : "#dc2626";
    prior.setStyle(new Style({
      stroke: new Stroke({ color: previousColor, width: 2.5, lineDash: useCurrent ? [2, 5] : [8, 5] }),
      image: new Circle({ radius: 5, stroke: new Stroke({ color: previousColor, width: 2, lineDash: [3, 2] }) }),
    }));
    proposed.setStyle(new Style({
      stroke: new Stroke({ color: nextColor, width: 3 }),
      fill: new Fill({ color: dark ? "rgba(239, 68, 68, 0.24)" : "rgba(220, 38, 38, 0.16)" }),
      image: new Circle({ radius: 5, fill: new Fill({ color: nextColor }) }),
    }));
  }, [theme, useCurrent]);

  useEffect(() => {
    const current = scene.current;
    if (!current) return;
    function populate(layer: Scene["prior"], hexes: (string | null | undefined)[]) {
      const source = layer.getSource()!;
      source.clear();
      source.addFeatures(hexes.flatMap(hex => {
        const item = hex && format.readFeature(hex);
        return item ? [item] : [];
      }));
    }
    populate(current.prior, items.map(item => (useCurrent ? item.current?.archived ? null : item.current?.geometryEwkbHex : item.base?.geometryEwkbHex)));
    populate(current.proposed, items.map(item => (item.proposed.archived ? null : item.proposed.geometryEwkbHex)));
    reset(current);
  }, [items, useCurrent]);

  function zoom(delta: number) {
    const view = scene.current?.map.getView();
    if (view) view.setZoom((view.getZoom() ?? 0) + delta);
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
          <button type="button" className="icon-button" aria-label={copy.resetView} onClick={() => scene.current && reset(scene.current)}>
            <Icon name="fit" size={16} />
          </button>
        </div>
        <BasemapSwitcher value={basemap} onChange={setBasemap} locale={locale} />
        {!hasShapes && <p className="map-empty" role="status">{labels.noGeometry}</p>}
      </div>
      <div className="map-bottom">
        <div className="map-legend">
          <span><span className="swatch approved" aria-hidden="true" />{useCurrent ? labels.current : labels.before}</span>
          <span><span className="swatch proposed" aria-hidden="true" />{labels.proposed}</span>
        </div>
      </div>
    </section>
  );
}
