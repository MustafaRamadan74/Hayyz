import MVT from "ol/format/MVT";
import VectorTileLayer from "ol/layer/VectorTile";
import VectorTileSource from "ol/source/VectorTile";
import TileGrid from "ol/tilegrid/TileGrid";
import type Projection from "ol/proj/Projection";
import type Style from "ol/style/Style";

const halfGrid = 2097152;
const tileGrid = new TileGrid({
  extent: [-halfGrid, -halfGrid, halfGrid, halfGrid],
  resolutions: Array.from({ length: 18 }, (_, z) => halfGrid * 2 / (256 * 2 ** z)),
  tileSize: 256,
});

export function overviewLayer(projection: Projection, layerId: string, scope: string | undefined,
  revision: string, style: Style, opacity: number) {
  const query = new URLSearchParams({ revision });
  if (scope) query.set("scope", scope);
  return new VectorTileLayer({
    source: new VectorTileSource({
      projection, tileGrid, wrapX: false, transition: 0,
      format: new MVT({ idProperty: "feature_id" }),
      url: "/api/v1/layers/" + encodeURIComponent(layerId) + "/tiles/{z}/{x}/{y}.pbf?" + query,
    }),
    style, opacity, renderMode: "vector", cacheSize: 48,
  });
}
