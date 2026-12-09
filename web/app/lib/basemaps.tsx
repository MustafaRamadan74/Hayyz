"use client";

import proj4 from "proj4";
import TileLayer from "ol/layer/Tile";
import XYZ from "ol/source/XYZ";
import { defaults as defaultInteractions } from "ol/interaction/defaults";
import DragPan from "ol/interaction/DragPan";
import MouseWheelZoom from "ol/interaction/MouseWheelZoom";
import { get as getProjection } from "ol/proj";
import { register } from "ol/proj/proj4";
import { useEffect, useState, type MouseEvent as ReactMouseEvent } from "react";
import type { Locale, Theme } from "./workspace";

export function createMapInteractions(
  isDrawing?: () => boolean,
  isBoxSelect?: () => boolean,
) {
  return defaultInteractions({
    dragPan: false,
    mouseWheelZoom: false,
  }).extend([
    new DragPan({
      onFocusOnly: false,
      condition: mapBrowserEvent => {
        const oe = mapBrowserEvent.originalEvent as PointerEvent | MouseEvent | undefined;
        if (!oe) return false;
        if (oe.button === 1 || (oe.buttons & 4) !== 0) return true;
        return oe.button === 0 && !isDrawing?.() && !isBoxSelect?.();
      },
    }),
    new MouseWheelZoom({
      onFocusOnly: false,
      useAnchor: true,
      constrainResolution: false,
      condition: () => true,
    }),
  ]);
}

export const middleMouseMapHandlers = {
  onMouseDown: (e: ReactMouseEvent<HTMLDivElement>) => {
    if (e.button === 1) e.preventDefault();
  },
  onAuxClick: (e: ReactMouseEvent<HTMLDivElement>) => {
    if (e.button === 1) e.preventDefault();
  },
};

export type BasemapId = "satellite" | "streets" | "dark" | "grid";

const BASEMAP_STORAGE_KEY = "acud_basemap";
let registered = false;

export function ensureRedBeltProjection() {
  if (!registered) {
    proj4.defs(
      "EPSG:22992",
      "+proj=tmerc +lat_0=30 +lon_0=31 +k=1 +x_0=615000 +y_0=810000 +ellps=helmert +towgs84=-146.21,112.63,4.05,0,0,0,0 +units=m +no_defs +type=crs",
    );
    register(proj4);
    registered = true;
  }
  return getProjection("EPSG:22992")!;
}

export function createBasemapSource(id: BasemapId): XYZ | null {
  if (id === "satellite") {
    return new XYZ({
      url: "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}",
      maxZoom: 18,
      attributions: "Esri World Imagery",
    });
  }
  if (id === "streets") {
    return new XYZ({
      url: "https://server.arcgisonline.com/ArcGIS/rest/services/World_Street_Map/MapServer/tile/{z}/{y}/{x}",
      maxZoom: 17,
      attributions: "Esri Streets",
    });
  }
  if (id === "dark") {
    return new XYZ({
      url: "https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Base/MapServer/tile/{z}/{y}/{x}",
      maxZoom: 16,
      attributions: "Esri Dark Gray",
    });
  }
  return null;
}

export function createBasemapLayer(initial: BasemapId) {
  const source = createBasemapSource(initial);
  return new TileLayer({
    source: source ?? undefined,
    visible: initial !== "grid",
    zIndex: 0,
  });
}

export function applyBasemapLayer(layer: TileLayer<XYZ>, id: BasemapId) {
  if (id === "grid") {
    layer.setVisible(false);
    return;
  }
  const source = createBasemapSource(id);
  if (source) {
    layer.setSource(source);
    layer.setVisible(true);
  }
}

export function useBasemapPreference(theme: Theme) {
  const [basemap, setBasemapState] = useState<BasemapId>(() => {
    if (typeof window !== "undefined") {
      const saved = window.localStorage.getItem(BASEMAP_STORAGE_KEY);
      if (saved === "satellite" || saved === "streets" || saved === "dark" || saved === "grid") {
        return saved;
      }
    }
    return theme === "dark" ? "dark" : "streets";
  });

  useEffect(() => {
    const saved = typeof window !== "undefined" ? window.localStorage.getItem(BASEMAP_STORAGE_KEY) : null;
    if (!saved) {
      setBasemapState(theme === "dark" ? "dark" : "streets");
    }
  }, [theme]);

  function setBasemap(next: BasemapId) {
    setBasemapState(next);
    if (typeof window !== "undefined") {
      window.localStorage.setItem(BASEMAP_STORAGE_KEY, next);
    }
  }

  return [basemap, setBasemap] as const;
}

const basemapLabels: Record<Locale, Record<BasemapId, string>> = {
  en: {
    satellite: "Satellite",
    streets: "Streets",
    dark: "Dark Minimal",
    grid: "Grid",
  },
  ar: {
    satellite: "قمر صناعي",
    streets: "شوارع",
    dark: "داكن",
    grid: "شبكة فقط",
  },
};

export function BasemapSwitcher({
  value,
  onChange,
  locale,
}: {
  value: BasemapId;
  onChange: (next: BasemapId) => void;
  locale: Locale;
}) {
  const labels = basemapLabels[locale];
  const options: BasemapId[] = ["satellite", "streets", "dark", "grid"];
  return (
    <div className="basemap-switcher" role="group" aria-label={locale === "ar" ? "خريطة الأساس" : "Basemap"}>
      {options.map(id => (
        <button
          key={id}
          type="button"
          aria-pressed={value === id}
          onClick={() => onChange(id)}
        >
          {labels[id]}
        </button>
      ))}
    </div>
  );
}
