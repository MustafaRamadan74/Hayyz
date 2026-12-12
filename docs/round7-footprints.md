# NAC demo footprint provenance

The 50 seed geometries come from [Microsoft Global ML Building Footprints](https://github.com/microsoft/GlobalMLBuildingFootprints), Egypt quadkey 122121123, release 2026-02-03, under [CDLA-Permissive-2.0](https://cdla.dev/permissive-2-0/). The sample is inside the specified NAC bounding rectangle and covers five approximate district centers. District labels are indicative, business attributes are demonstration values, and the shapes depict buildings rather than legal cadastral boundaries.

Both the initializer and forward migration consume the same WGS84 source geometries and validate them after conversion to EPSG:22992. Existing feature identifiers and document links are preserved.