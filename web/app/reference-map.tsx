"use client";

import { useEffect, useRef } from "react";
import Map from "ol/Map";
import View from "ol/View";
import WKT from "ol/format/WKT";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import { Fill, Stroke, Style, Circle as CircleStyle } from "ol/style";
import MultiPolygon from "ol/geom/MultiPolygon";
import MultiPoint from "ol/geom/MultiPoint";
import { defaults as defaultControls, ScaleLine } from "ol/control";
import type { ReferenceGeometry } from "./lib/api";
import { applyBasemapLayer, createBasemapLayer, ensureRedBeltProjection } from "./lib/basemaps";
import { usePreferences } from "./preferences";

export default function ReferenceMap({ reference }: { reference: ReferenceGeometry }) {
  const target = useRef<HTMLDivElement>(null);
  const { copy, theme } = usePreferences();

  useEffect(() => {
    if (!target.current) return;
    const projection = ensureRedBeltProjection();
    const feature = new WKT().readFeature(reference.wkt);
    if (!feature) return;
    const shape = feature.getGeometry();
    if (!(shape instanceof MultiPolygon)) return;

    const accent = theme === "dark" ? "#ef4444" : "#dc2626";
    const fillRgba = theme === "dark" ? "rgba(239, 68, 68, 0.24)" : "rgba(220, 38, 38, 0.18)";
    const stroke = new Stroke({ color: accent, width: 2.5 });
    const styles = [
      new Style({ fill: new Fill({ color: fillRgba }), stroke }),
      new Style({
        geometry: new MultiPoint(shape.getCoordinates().flat(2)),
        image: new CircleStyle({ radius: 4, fill: new Fill({ color: "#ffffff" }), stroke }),
      }),
    ];

    const tileLayer = createBasemapLayer(theme === "dark" ? "dark" : "streets");
    applyBasemapLayer(tileLayer, theme === "dark" ? "dark" : "streets");

    const view = new View({
      projection,
      minZoom: 12,
      maxZoom: 22,
    });
    const map = new Map({
      target: target.current,
      view,
      layers: [
        tileLayer,
        new VectorLayer({ source: new VectorSource({ features: [feature] }), style: styles, zIndex: 2 }),
      ],
      controls: defaultControls({
        attribution: false,
        rotate: false,
        zoomOptions: { zoomInTipLabel: copy.zoomIn, zoomOutTipLabel: copy.zoomOut },
      }).extend([new ScaleLine({ units: "metric" })]),
    });

    const fit = () => view.fit(shape, { padding: [60, 65, 60, 65], maxZoom: 19 });
    fit();
    const observer = new ResizeObserver(() => {
      map.updateSize();
      fit();
    });
    observer.observe(target.current);
    return () => {
      observer.disconnect();
      map.dispose();
    };
  }, [reference, theme, copy.zoomIn, copy.zoomOut]);

  return <div className="map" dir="ltr" role="region" aria-label={copy.referenceMap} tabIndex={0} ref={target} />;
}
