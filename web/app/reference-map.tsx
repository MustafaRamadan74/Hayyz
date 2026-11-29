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

export default function ReferenceMap({ reference }: { reference: ReferenceGeometry }) {
  const target = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!target.current) return;
    const feature = new WKT().readFeature(reference.wkt);
    if (!feature) return;
    const shape = feature.getGeometry();
    if (!(shape instanceof MultiPolygon)) return;
    const stroke = new Stroke({ color: "#246850", width: 2 });
    const styles = [
      new Style({ fill: new Fill({ color: "rgba(42, 122, 98, 0.2)" }), stroke }),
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
      controls: defaultControls({ attribution: false, rotate: false }).extend([new ScaleLine({ units: "metric" })])
    });
    const fit = () => view.fit(shape, { padding: [60, 65, 60, 65], maxZoom: 21 });
    fit();
    const observer = new ResizeObserver(() => { map.updateSize(); fit(); });
    observer.observe(target.current);
    return () => { observer.disconnect(); map.dispose(); };
  }, [reference]);
  return <div className="map" role="region" aria-label="Reference polygon map" tabIndex={0} ref={target} />;
}
