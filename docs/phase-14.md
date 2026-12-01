
# Stage 14 · Engineer workspace

Mustafa authorized Stage 14. The editor starts with a 70% map pane and the same adjustable layout and language controls as the other workspaces. The map reads viewable features in EPSG:22992 from the local catalog. It supports click and box selection, zoom to selection and OpenLayers sketches. The editor can search the scoped catalog beyond the visible extent.

The tool panel covers attributes, precise vertices, reshape, replace, move, rotate, split, merge, draw, archive, multipart geometry and holes. Exact lines can be entered in WKT or generated from a distance in metres and a clockwise bearing from grid north. Rotation uses an explicit pivot and positive counterclockwise angles. Snap settings select vertex or edge mode independently for each reference layer. Exact vertex snapping uses a scoped server query and records the reference version used to calculate the preview.

The comparison shows changed values and measured areas. Geometry and attribute previews can be undone or redone before submission. Saving records a revision of the same review request and restores the comparison after reopening its URL or choosing it from the request list. The workspace warns about unsaved changes on navigation. The approved Office reads remain available while a proposal is edited or awaiting review.

A shared boundary edit uses the same anchored sketch for two neighbors in one scope. The engineer selects the ring path for each neighbor and confirms both features before saving. PostGIS verifies that both boundaries change, that they still meet along an edge and that their combined footprint is conserved within the geometry tolerance. The two changes and their comparison are stored together in a single review request. Existing review publication controls apply when a reviewer acts on that request.

[OpenLayers Draw](https://openlayers.org/en/latest/apidoc/module-ol_interaction_Draw-Draw.html) · [OpenLayers DragBox](https://openlayers.org/en/latest/apidoc/module-ol_interaction_DragBox-DragBox.html) · [PostGIS symmetric difference](https://postgis.net/docs/ST_SymDifference.html)

## Local verification

Run `./scripts/Verify-Stage14.ps1` for the disposable PostGIS and browser suite. The verifier uses the existing development fixtures, the scoped API and the local Edge browser. Browser captures are written to `.local/stage14-review`.

The disposable run passed eight editor browser scenarios and nine role workspace regressions. The editor selected features by rectangle, sketched a cut on the live map, performed Split, Reshape, Replace, Move and Merge, and confirmed split identifiers and merge attribute values. A multipart move was reopened and saved as the next revision of the same request. The vertex scenario passed add, snap, move, delete, undo and redo. The role regression verified Arabic and English text direction, warnings for unsaved edits and restoration of the saved value after reload.

The shared-boundary check rejected the incorrect ring directions. With the corrected directions, MU 20 changed from 2,400 to 2,500 m² and MU 21 changed from 2,400 to 2,300 m². Both shapes appeared on the map and were saved and submitted in one request. An independent reviewer account read the same two comparison items. The clerk's approved feature responses stayed identical through submission.

The authentication browser regression and the HTTP authorization matrix passed for eight disposable accounts and 96 scope and action checks.

The spatial API regression passed the lineage, attachment retention, geometry types, topology, scoped snapping and version-conflict checks. The optimized web and API built successfully and started on the local stack. Five browser smoke checks passed on that stack for live editor selection and sketching, Office map measurement, reference rendering, controller documentation and Chromium PDF output. Stage 14 is ready for owner review.

Mustafa authorized Stage 15.
