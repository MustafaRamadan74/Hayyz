"use client";

import { useEffect, useRef, useState } from "react";
import Link from "next/link";
import Map from "ol/Map";
import View from "ol/View";
import GeoJSON from "ol/format/GeoJSON";
import VectorLayer from "ol/layer/Vector";
import VectorSource from "ol/source/Vector";
import { Fill, Stroke, Style } from "ol/style";
import { defaults as defaultControls, ScaleLine } from "ol/control";
import { Icon } from "../icons";
import { rolePath, type WorkspaceRole } from "../lib/workspace";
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

export type DashboardParcelItem = {
  featureId: string;
  layerId: string;
  label: string;
  district: string | null;
  project: string | null;
  developer?: string | null;
  statusId?: number | null;
  licenseStatus?: number | null;
  category: string;
  areaSqM: number;
  useLabel: string | null;
  geometry: Record<string, unknown> | null;
};

export default function DashboardMap({
  parcels,
  inspectRole,
  selectedId,
  onSelect,
}: {
  parcels: DashboardParcelItem[];
  inspectRole: WorkspaceRole;
  selectedId: string | null;
  onSelect: (id: string | null) => void;
}) {
  const { copy, locale, theme } = usePreferences();
  const [basemap, setBasemap] = useBasemapPreference(theme);
  const targetRef = useRef<HTMLDivElement>(null);
  const tileRef = useRef<ReturnType<typeof createBasemapLayer> | null>(null);
  const vectorSourceRef = useRef(new VectorSource());
  const mapRef = useRef<Map | null>(null);
  const onSelectRef = useRef(onSelect);
  onSelectRef.current = onSelect;
  const [hovered, setHovered] = useState<DashboardParcelItem | null>(null);

  useEffect(() => {
    if (!targetRef.current) return;
    const projection = ensureRedBeltProjection();
    const tileLayer = createBasemapLayer(basemap);
    tileRef.current = tileLayer;

    const vectorLayer = new VectorLayer({
      source: vectorSourceRef.current,
      zIndex: 3,
      style: feature => {
        const category = String(feature.get("category") ?? "transacted");
        const isSelected = Boolean(feature.get("selected"));
        const color = category === "utility"
          ? "#f59e0b"
          : category === "untransacted"
            ? (theme === "dark" ? "#94a3b8" : "#334155")
            : "#ef4444";
        const fill = category === "utility"
          ? (isSelected ? "rgba(245, 158, 11, 0.45)" : "rgba(245, 158, 11, 0.24)")
          : category === "untransacted"
            ? (isSelected ? "rgba(148, 163, 184, 0.42)" : "rgba(100, 116, 139, 0.20)")
            : (isSelected ? "rgba(239, 68, 68, 0.46)" : "rgba(239, 68, 68, 0.24)");
        return new Style({
          fill: new Fill({ color: fill }),
          stroke: new Stroke({ color, width: isSelected ? 3 : 1.75 }),
        });
      },
    });

    const view = new View({
      projection,
      center: [686330, 811360],
      zoom: 16,
      minZoom: 11,
      maxZoom: 22,
    });

    const map = new Map({
      target: targetRef.current,
      view,
      layers: [tileLayer, vectorLayer],
      interactions: createMapInteractions(),
      controls: defaultControls({ attribution: false, rotate: false, zoom: false }).extend([
        new ScaleLine({ units: "metric" }),
      ]),
    });
    mapRef.current = map;

    map.on("singleclick", evt => {
      const feature = map.forEachFeatureAtPixel(evt.pixel, f => f);
      if (feature) {
        const id = String(feature.get("featureId") ?? "");
        const item = feature.get("parcelItem") as DashboardParcelItem | undefined;
        if (id) onSelectRef.current(id);
        if (item) setHovered(item);
      } else {
        onSelectRef.current(null);
        setHovered(null);
      }
    });

    const observer = new ResizeObserver(() => map.updateSize());
    observer.observe(targetRef.current);

    return () => {
      observer.disconnect();
      map.dispose();
      mapRef.current = null;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [theme]);

  useEffect(() => {
    if (tileRef.current) {
      applyBasemapLayer(tileRef.current, basemap);
    }
  }, [basemap]);

  useEffect(() => {
    const source = vectorSourceRef.current;
    source.clear();
    const format = new GeoJSON();
    const features = parcels
      .filter(item => item.geometry)
      .map(item => {
        const geom = format.readGeometry(item.geometry);
        const f = format.readFeature({ type: "Feature", geometry: item.geometry });
        const olFeature = Array.isArray(f) ? f[0] : f;
        olFeature.setGeometry(geom);
        olFeature.set("featureId", item.featureId);
        olFeature.set("category", item.category);
        olFeature.set("selected", item.featureId === selectedId);
        olFeature.set("parcelItem", item);
        return olFeature;
      });
    source.addFeatures(features);

    const map = mapRef.current;
    if (map && features.length > 0) {
      if (selectedId) {
        const match = features.find(f => f.get("featureId") === selectedId);
        const g = match?.getGeometry();
        if (g) {
          map.getView().fit(g.getExtent(), { padding: [70, 70, 70, 70], maxZoom: 19, duration: 250 });
          setHovered(match?.get("parcelItem") as DashboardParcelItem);
          return;
        }
      }
      const extent = source.getExtent();
      if (extent && extent.every(Number.isFinite)) {
        map.getView().fit(extent, { padding: [45, 45, 45, 45], maxZoom: 18, duration: 200 });
      }
    }
  }, [parcels, selectedId]);

  const activeItem = selectedId ? parcels.find(p => p.featureId === selectedId) ?? hovered : hovered;

  return (
    <div className="dash-map-wrap">
      <div
        className="map-target"
        ref={targetRef}
        dir="ltr"
        role="region"
        aria-label={copy.mapRegion}
        {...middleMouseMapHandlers}
      />
      <div className="map-controls">
        <button
          type="button"
          className="icon-button"
          aria-label={copy.zoomIn}
          title={copy.zoomIn}
          onClick={() => {
            const view = mapRef.current?.getView();
            if (view) view.animate({ zoom: (view.getZoom() ?? 16) + 1, duration: 150 });
          }}
        >
          <Icon name="plus" size={16} />
        </button>
        <button
          type="button"
          className="icon-button"
          aria-label={copy.zoomOut}
          title={copy.zoomOut}
          onClick={() => {
            const view = mapRef.current?.getView();
            if (view) view.animate({ zoom: (view.getZoom() ?? 16) - 1, duration: 150 });
          }}
        >
          <Icon name="minus" size={16} />
        </button>
        <button
          type="button"
          className="icon-button"
          aria-label={copy.resetView}
          title={copy.resetView}
          onClick={() => {
            const extent = vectorSourceRef.current.getExtent();
            if (mapRef.current && extent && extent.every(Number.isFinite)) {
              mapRef.current.getView().fit(extent, { padding: [45, 45, 45, 45], maxZoom: 18, duration: 200 });
            }
          }}
        >
          <Icon name="fit" size={16} />
        </button>
      </div>

      <BasemapSwitcher value={basemap} onChange={setBasemap} locale={locale} />

      <div className="dash-map-legend">
        <div className="dash-legend-item">
          <span className="dash-legend-swatch" style={{ background: "#ef4444" }} />
          <span>{locale === "ar" ? "تم التصرف بها" : "Transacted"}</span>
        </div>
        <div className="dash-legend-item">
          <span className="dash-legend-swatch" style={{ background: theme === "dark" ? "#94a3b8" : "#334155" }} />
          <span>{locale === "ar" ? "غير متصرف بها" : "Untransacted"}</span>
        </div>
        <div className="dash-legend-item">
          <span className="dash-legend-swatch" style={{ background: "#f59e0b" }} />
          <span>{locale === "ar" ? "خدمات ومرافق" : "Utility Lands"}</span>
        </div>
      </div>

      {activeItem && (
        <div className="dash-map-popup">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", gap: "8px" }}>
            <strong dir="ltr">{activeItem.label}</strong>
            <button
              type="button"
              style={{ border: 0, background: "transparent", padding: 2 }}
              onClick={() => {
                setHovered(null);
                onSelect(null);
              }}
              aria-label={copy.close}
            >
              <Icon name="close" size={14} />
            </button>
          </div>
          <span>
            {locale === "ar" ? "الحالة: " : "Category: "}
            <strong>{activeItem.category}</strong>
          </span>
          <span>
            {locale === "ar" ? "المساحة: " : "Area: "}
            <bdi dir="ltr">{activeItem.areaSqM.toLocaleString(locale)} m²</bdi>
          </span>
          {activeItem.district && <span>{activeItem.district}</span>}
          {activeItem.developer && <span>{activeItem.developer}</span>}
          {activeItem.licenseStatus != null && (
            <span style={{ color: "var(--muted)" }}>
              {locale === "ar"
                ? (activeItem.licenseStatus === 1 ? "مرخصة" : activeItem.licenseStatus === 2 ? "قيد الترخيص" : "بدون ترخيص")
                : (activeItem.licenseStatus === 1 ? "Licensed" : activeItem.licenseStatus === 2 ? "In Licensing" : "Unlicensed")}
            </span>
          )}
          <Link
            href={rolePath(inspectRole) + "?feature=" + activeItem.featureId}
            className="ui-button primary"
            style={{ minBlockSize: "32px", fontSize: "0.76rem", marginTop: "4px" }}
          >
            <Icon name="eye" size={14} />
            {locale === "ar" ? "فتح ملف القطعة" : "Inspect Parcel"}
          </Link>
        </div>
      )}
    </div>
  );
}
