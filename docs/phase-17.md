# Stage 17 · CAD reference and boundary tracing

Mustafa authorized Stage 17. Open the CAD reference in the Editor workspace for an editable layer and scope. Read the drawing, select its named model-space layers, and align it with a known EPSG code and drawing units or with two matched control points. The raw drawing preview has its own coordinate display. The local alignment uses translation, rotation and a uniform scale. It asks for a unit choice for unitless drawings and checks the distances between both control pairs before accepting the alignment.

The overlay uses OpenLayers. Engineers can hide it, reduce opacity or snap to a CAD vertex or edge while sketching. When CAD and PostGIS snaps are enabled, the closest configured candidate within tolerance wins. Reshape traces the vertices of a single continuous visible CAD path between two anchors. Either route can be selected on a closed path. Replace or Draw can copy a closed CAD perimeter. The resulting sketch runs through the existing PostGIS preview, geometry checks, draft revision and approval API. The editor displays before and after areas, added and removed area, and measured overlap when present. The reference itself lives in the editor session. Saved proposals retain their geometry and review history.

The internal GDAL decoder reads ASCII DXF and DWG R2000 (AC1015) in a short-lived local process. It handles supported model-space points, lines, polygon boundaries and tessellated curves with limits of 8 MiB, 64 layers, 4,000 vectors and 100,000 vertices. Text, paper-space items and unsupported entities are omitted. A complete trace requires a continuous polyline or ring. Export a joined polyline when a perimeter is stored as separate line entities. Binary DXF and newer DWG versions require exporting to ASCII DXF upstream. [GDAL DXF](https://gdal.org/en/stable/drivers/vector/dxf.html) · [GDAL CAD driver](https://gdal.org/en/stable/drivers/vector/cad.html) · [libopencad format support](https://github.com/nextgis-borsch/lib_opencad)

## Local verification

Build the API and GDAL reader images, then run `./scripts/Verify-Stage17.ps1 -WithEditorRegressions` against disposable PostGIS data. To reproduce the DWG checks, put the pinned public GDAL fixtures in `.local/stage17-fixtures` or pass `-DwgFixtureDirectory`. The verifier checks fixture hashes. The AC1018 fixture is a signature-only rejection sample. [R2000 line fixture](https://github.com/OSGeo/gdal/blob/v3.10.3/autotest/ogr/data/cad/line_r2000.dwg) · [AC1018 signature fixture](https://github.com/OSGeo/gdal/blob/v3.10.3/autotest/ogr/data/cad/AC1018_signature.dwg)

The disposable run passed two CAD browser tests and the sign-in smoke test. Eight editor regressions passed separately on disposable data, including existing sketching, area previews, undo, redo and shared-boundary review. The baseline authorization run passed 96 scope and action checks.

The CAD scenario read three named DXF layers, picked a point in the raw drawing and rejected metres for the millimetre control pairs. Two-point calibration applied the drawing's rotation and translation. The CAD-only, PostGIS-only and combined snap modes produced the expected sketch coordinates. Reshape traced the intermediate CAD vertex between the two anchors and increased MU 20 from 2,400 to 2,500 m². The overlap check measured 100 m² against one neighbor. The separate closed-perimeter replacement used the known EPSG path and changed the area to 2,480 m². Office read the prior geometry while each request was pending and the corresponding approved geometry after approval. The feature ID, document links and downloadable bytes were preserved. Both themes were inspected using the local captures at `.local/stage17-review/cad-reshape-dark.png` and `.local/stage17-review/cad-reshape-light.png`.

The real R2000 file produced a line from (50, 50) to (100, 100). The AC1018 signature returned an unsupported-version message. A clerk with no ProposeEdit grant received HTTP 403 when posting the CAD file.

The optimized browser build and API started on the local Compose stack. The API health and browser sign-in endpoints returned HTTP 200. Six checks passed there for real DWG reading and permissions, the Shapefile workspace, Office layer and measurement controls, the PostGIS reference, Swagger and Chromium PDF output.

The read-only Review and Administration check passed on disposable data. The local demo credentials file has no entry for `sysadmin01`, so the verification used a freshly provisioned disposable account.

Mustafa authorized Stage 18.
