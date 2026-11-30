"use client";

import { useEffect, useRef } from "react";
import Map from "ol/Map";
import View from "ol/View";
import Projection from "ol/proj/Projection";
import WKT from "ol/format/WKT";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import { Fill, Stroke, Style, Circle as CircleStyle } from "ol/style";
import MultiPolygon from "ol/geom/MultiPolygon";
import MultiPoint from "ol/geom/MultiPoint";
import { defaults as defaultControls, ScaleLine } from "ol/control";
import type { ReferenceGeometry } from "./lib/api";
import { usePreferences } from "./preferences";

export default function ReferenceMap({ reference }: { reference: ReferenceGeometry }) {
  const target = useRef<HTMLDivElement>(null);
  const { copy, theme } = usePreferences();
  useEffect(() => {
    if (!target.current) return;
    const feature = new WKT().readFeature(reference.wkt);
    if (!feature) return;
    const shape = feature.getGeometry();
    if (!(shape instanceof MultiPolygon)) return;
    const stroke = new Stroke({ color: theme === "dark" ? "#70c0a5" : "#246850", width: 2 });
    const styles = [
      new Style({ fill: new Fill({ color: theme === "dark" ? "rgba(76, 157, 121, 0.39)" : "rgba(42, 122, 98, 0.2)" }), stroke }),
      new Style({
        geometry: new MultiPoint(shape.getCoordinates().flat(2)),
        image: new CircleStyle({ radius: 4, fill: new Fill({ color: "#f5f7e9" }), stroke })
      })
    ];
    const view = new View({
      projection: new Projection({ code: "EPSG:" + reference.srid, units: "m" }),
      minZoom: 14, maxZoom: 23
    });
    const map = new Map({
      target: target.current, view,
      layers: [new VectorLayer({ source: new VectorSource({ features: [feature] }), style: styles })],
      controls: defaultControls({ attribution: false, rotate: false,
        zoomOptions: { zoomInTipLabel: copy.zoomIn, zoomOutTipLabel: copy.zoomOut },
      }).extend([new ScaleLine({ units: "metric" })])
    });
    const fit = () => view.fit(shape, { padding: [60, 65, 60, 65], maxZoom: 21 });
    fit();
    const observer = new ResizeObserver(() => { map.updateSize(); fit(); });
    observer.observe(target.current);
    return () => { observer.disconnect(); map.dispose(); };
  }, [reference, theme, copy.zoomIn, copy.zoomOut]);
  return <div className="map" dir="ltr" role="region" aria-label={copy.referenceMap} tabIndex={0} ref={target} />;
}
