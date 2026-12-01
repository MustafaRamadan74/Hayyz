
"use client";

import { useEffect, useRef } from "react";
import OlMap from "ol/Map";
import View from "ol/View";
import Projection from "ol/proj/Projection";
import Feature from "ol/Feature";
import type Geometry from "ol/geom/Geometry";
import WKB from "ol/format/WKB";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import { ScaleLine } from "ol/control";
import { buffer, createEmpty, extend, isEmpty } from "ol/extent";
import { Circle, Fill, Stroke, Style } from "ol/style";
import { Icon } from "../icons";
import { usePreferences } from "../preferences";
import { reviewCopy } from "./copy";
import type { ReviewItem } from "./model";

const projection = new Projection({ code: "EPSG:22992", units: "m" });
const format = new WKB({ hex: true });
const vector = () => new VectorLayer({ source: new VectorSource<Feature<Geometry>>() });
type Scene = { map: OlMap; proposed: ReturnType<typeof vector>; prior: ReturnType<typeof vector> };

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
  const labels = reviewCopy(locale);
  const node = useRef<HTMLDivElement>(null);
  const scene = useRef<Scene | null>(null);
  const hasShapes = items.some(item => item.proposed.geometryEwkbHex || item.base?.geometryEwkbHex || item.current?.geometryEwkbHex);

  useEffect(() => {
    if (!node.current) return;
    const target = node.current;
    const proposed = vector(), prior = vector();
    const map = new OlMap({ target, view: new View({ projection, center: [650030, 750020], resolution: 1,
      minResolution: .025, maxResolution: 100000, enableRotation: false }), layers: [proposed, prior],
      controls: [new ScaleLine({ units: "metric" })] });
    const current = { map, proposed, prior };
    scene.current = current;
    const observer = new ResizeObserver(() => { map.updateSize(); reset(current); });
    observer.observe(target);
    return () => { observer.disconnect(); map.dispose(); scene.current = null; };
  }, []);

  useEffect(() => {
    if (!scene.current) return;
    const { prior, proposed } = scene.current;
    const dark = theme === "dark";
    const previousColor = useCurrent ? (dark ? "#c9b7ff" : "#5c41a9") : (dark ? "#70c0a5" : "#216b54");
    const nextColor = dark ? "#f5c379" : "#963e0e";
    prior.setStyle(new Style({ stroke: new Stroke({ color: previousColor, width: 3,
      lineDash: useCurrent ? [2, 5] : [8, 4] }), image: new Circle({ radius: 6,
      stroke: new Stroke({ color: previousColor, width: 2, lineDash: [3, 2] }) }) }));
    proposed.setStyle(new Style({ stroke: new Stroke({ color: nextColor, width: 3 }),
      fill: new Fill({ color: dark ? "rgba(245,195,121,.19)" : "rgba(180,89,30,.14)" }),
      image: new Circle({ radius: 5, fill: new Fill({ color: nextColor }) }) }));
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
    populate(current.prior, items.map(item => useCurrent ? item.current?.archived ? null : item.current?.geometryEwkbHex
      : item.base?.geometryEwkbHex));
    populate(current.proposed, items.map(item => item.proposed.archived ? null : item.proposed.geometryEwkbHex));
    reset(current);
  }, [items, useCurrent]);

  function zoom(delta: number) {
    const view = scene.current?.map.getView();
    if (view) view.setZoom((view.getZoom() ?? 0) + delta);
  }

  return <section className="workspace-map review-map" aria-label={labels.mapComparison}>
    <div className="map-strip"><h2><Icon name="layers" />{copy.map}</h2><bdi dir="ltr" className="technical">EPSG:22992</bdi></div>
    <div className="map-surface" dir="ltr">
      <div className="map-target" ref={node} tabIndex={0} aria-label={copy.mapRegion}
        onPointerDownCapture={event => event.currentTarget.focus({ preventScroll: true })} />
      <div className="map-controls">
        <button type="button" className="icon-button" aria-label={copy.zoomIn} onClick={() => zoom(1)}><Icon name="plus" /></button>
        <button type="button" className="icon-button" aria-label={copy.zoomOut} onClick={() => zoom(-1)}><Icon name="minus" /></button>
        <button type="button" className="icon-button" aria-label={copy.resetView}
          onClick={() => { if (scene.current) reset(scene.current); }}><Icon name="fit" /></button>
      </div>
      {!hasShapes && <p className="map-empty" dir={locale === "ar" ? "rtl" : "ltr"}>{items.length ? labels.noGeometry : labels.none}</p>}
    </div>
    <div className="review-map-legend map-bottom" aria-label={copy.layerLegend}>
      <span><i aria-hidden="true" className={"swatch " + (useCurrent ? "cad" : "approved")} />{useCurrent ? labels.current : labels.before}</span>
      <span><i aria-hidden="true" className="swatch proposed" />{labels.proposed}</span>
    </div>
  </section>;
}
